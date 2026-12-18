#!/usr/bin/env python3
"""sync_mirror.py — авто-распаковщик GitHub Releases в VPS-зеркало LeonidaNet (Часть 3 из 3).

Назначение (заполняет зеркало, из которого лаунчер синхронизируется пофайлово —
см. src/LeonidaNet.Core/Downloading/VpsMirrorClient.cs):

  1. Опрашивает релизы репозитория `danik546783/LeonidaNet` через GitHub API
     (игнорируя draft и версии НИЖЕ `0.70` — тот же порог, что BuildVersionFilter
     в C#: минимальная поддерживаемая `v0.7.0 == 0.70`).
  2. При выходе новой версии (сравнение с текущим manifest.json зеркала) скачивает
     все `.zip`-архивы релиза и РАСПАКОВЫВАЕТ их в `/opt/leonidanet/public_files/files/`,
     аккуратно разделяя файлы:
        * всё, что в архиве лежит под `_LeonidaNet/`  -> files/_LeonidaNet/...
        * остальное (корень игры: dxgi.dll, SDL3.dll, menyooConfig.ini, ...) -> files/...
     перед распаковкой срезается единственный верхний каталог-обёртка (типичная
     раскладка `Menyoo-DX12-vX/...`), проверяется защита от Zip Slip и отсеивается
     системный мусор (.DS_Store / Thumbs.db / __MACOSX / ...).
  3. Кладёт РЯДОМ (в корень web-раздачи) свежий `LeonidaNet.Launcher.exe`
     (asset `LeonidaNet.Launcher.exe` либо `LeonidaNet.exe`) и `manifest.json`.
  4. Генерирует ЕДИНЫЙ `files/SHA256SUMS.txt` формата `HASH  путь/относительно/корня`
     (пути через '/', отсортированы) — ровно тот, что читает VpsMirrorClient.
  5. Удаляет временные `.zip` и чистит старые версии `< 0.70` из каталога-кэша
     версий (экономия места на диске VPS).

Схема зеркала (http://82.24.145.109:8088/):
    <root>/manifest.json                 — версия раздачи (version/build_tag/file_count/generated)
    <root>/LeonidaNet.Launcher.exe       — свежий лаунчер (рядом с manifest.json)
    <root>/files/SHA256SUMS.txt          — 'HASH  путь' для всего дерева files/
    <root>/files/<путь>                  — сам файл (корень игры ИЛИ _LeonidaNet/...)

Только stdlib (urllib/zipfile/hashlib). Python 3.8+. Сеть инъецируется (download_fn /
fetch_fn) — юнит-тесты гоняют чистую логику и IO без реальных запросов к GitHub.

Запуск на VPS (одноразово или демоном):
    python3 sync_mirror.py --once                 # одна проверка и, при новой версии, sync
    python3 sync_mirror.py --interval 3600        # фоновый опрос каждый час
Переопределение путей/репозитория — через аргументы или переменные окружения
(LEONIDA_MIRROR_ROOT / LEONIDA_MIRROR_REPO / LEONIDA_GITHUB_API / GITHUB_TOKEN).
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
import shutil
import sys
import tempfile
import time
import urllib.error
import urllib.request
import zipfile
from dataclasses import dataclass, field
from datetime import datetime, timezone
from pathlib import Path, PurePosixPath
from typing import Callable, Dict, List, Optional, Sequence, Tuple

# --- Конфигурация (переопределяется аргументами CLI или переменными окружения) ---
GITHUB_API = os.environ.get("LEONIDA_GITHUB_API", "https://api.github.com")
LAUNCHER_REPO = os.environ.get("LEONIDA_MIRROR_REPO", "danik546783/LeonidaNet")
MIRROR_ROOT = os.environ.get("LEONIDA_MIRROR_ROOT", "/opt/leonidanet/public_files")
# Кэш версий (по тегу) — здесь же чистим старьё < 0.70 для экономии места.
CACHE_DIR = os.environ.get("LEONIDA_MIRROR_CACHE", "/opt/leonidanet/public_files/.cache-versions")

# Имена файлов раздачи зеркала.
FILES_DIRNAME = "files"
MANIFEST_NAME = "manifest.json"
SUMS_NAME = "SHA256SUMS.txt"
LAUNCHER_EXE_NAME = "LeonidaNet.Launcher.exe"
# Допустимые имена asset'а лаунчера в релизе (сохраняем ВСЕГДА как LeonidaNet.Launcher.exe).
LAUNCHER_ASSET_NAMES = ("leonidanet.launcher.exe", "leonidanet.exe")

# Минимальная поддерживаемая версия сборки: '0.70' == '0.7.0' (как BuildVersionFilter.MinimumTag).
MIN_VERSION: Tuple[int, int, int] = (0, 7, 0)

# Префикс папки сборки/компонентов внутри корня игры (регистронезависим).
LEONIDA_PREFIX = "_LeonidaNet"

# Системный мусор, который никогда не раздаём игрокам из зеркала.
JUNK_NAMES = frozenset({".ds_store", "thumbs.db", "desktop.ini"})
JUNK_DIRS = frozenset({"__macosx", "__pycache__"})

# HTTP-заголовки для GitHub API (User-Agent обязателен; Accept — для releases API).
_HTTP_UA = "LeonidaNet-SyncMirror/1.0"
_HTTP_ACCEPT = "application/vnd.github+json"


# ============================ Версии (чистая логика) ============================

_INT_RE = re.compile(r"^\d+$")
_INT_MAX = 2 ** 31 - 1  # диапазон int32, как у C# int.TryParse
# Разделители в теге: точка, дефис, плюс, подчёркивание, пробел (как TagVersion.TryParse).
_TAG_SEP_RE = re.compile(r"[.\-+_ ]")


def parse_tag_version(tag: Optional[str]) -> Optional[Tuple[int, int, int]]:
    """Разобрать тег GitHub-релиза в (major, minor, patch) — реплика TagVersion.TryParse.

    'v0.7.0'/'0.70'/'v0.7.1-beta' -> кортеж; суффикс после нечисловой части игнорируется;
    нераспознанный/пустой тег -> None. Ведущие 'v'/'V' срезаются; недостающие компоненты = 0.
    """
    if tag is None:
        return None
    s = str(tag).strip()
    if not s:
        return None
    s = s.lstrip("vV")
    nums: List[int] = []
    for part in _TAG_SEP_RE.split(s):
        if len(nums) == 3:
            break
        if not part:
            continue
        if not _INT_RE.match(part):
            break  # нечисловая часть — дальше идёт суффикс ('v2.5-beta' -> 2.5.0)
        n = int(part)
        if n > _INT_MAX:
            break
        nums.append(n)
    if not nums:
        return None
    while len(nums) < 3:
        nums.append(0)
    return (nums[0], nums[1], nums[2])


def is_supported_version(tag: Optional[str]) -> bool:
    """True, если тег поддерживается: >= 0.70 ЛИБО формат не распознан (не ломаем).

    Пустые/пробельные теги -> False. Реплика BuildVersionFilter.IsSupported.
    """
    if tag is None or not str(tag).strip():
        return False
    version = parse_tag_version(tag)
    if version is None:
        return True  # неизвестный формат — сохраняем (не отбрасываем валидную нестандартную версию)
    return version >= MIN_VERSION


def should_sync(current_version: Optional[str], latest_tag: Optional[str]) -> bool:
    """Нужно ли синхронизировать зеркало под релиз `latest_tag` поверх `current_version`.

    False, если latest не поддерживается (< 0.70) или не распознан; True, если текущей
    версии нет/нераспознана; иначе — только если latest СТРОГО новее текущей.
    """
    if not is_supported_version(latest_tag):
        return False
    latest = parse_tag_version(latest_tag)
    if latest is None:
        return False
    current = parse_tag_version(current_version)
    if current is None:
        return True
    return latest > current


# ============================ Пути в архиве (чистая логика) ============================


def normalize_relpath(name: str) -> str:
    """Нормализовать путь участника архива: '\\' -> '/', отбросить ''/ '.'-сегменты и ведущий '/'."""
    n = str(name).replace("\\", "/")
    parts = [p for p in n.split("/") if p not in ("", ".")]
    return "/".join(parts)


def is_unsafe_relpath(name: str) -> bool:
    """True для небезопасного пути (Zip Slip): выход за корень ('..') или абсолютный/rooted."""
    n = str(name).replace("\\", "/")
    if PurePosixPath(n).is_absolute():
        return True
    # windows-rooted ('C:/...' или '\\...'): второй символ ':' после диска.
    if len(n) >= 2 and n[1] == ":":
        return True
    if n.startswith("/"):
        return True
    for seg in n.split("/"):
        if seg == "..":
            return True
    return False


def compute_top_strip(names: Sequence[str]) -> Optional[str]:
    """Имя единственного верхнего каталога-обёртки, который нужно срезать (иначе None).

    Реплика ModFileFilter.FlattenTopLevel: срезаем ТОЛЬКО если в корне распаковки ровно
    один каталог и НЕТ файлов (типичная раскладка 'Menyoo-DX12-vX/...').
    """
    top_dirs = set()
    has_root_file = False
    for nm in names:
        raw = str(nm)
        is_dir_entry = raw.endswith("/") or raw.endswith("\\")
        rp = normalize_relpath(raw)
        if not rp:
            continue
        segs = rp.split("/")
        if len(segs) == 1 and not is_dir_entry:
            has_root_file = True  # файл в корне распаковки
        else:
            top_dirs.add(segs[0])
    if not has_root_file and len(top_dirs) == 1:
        return next(iter(top_dirs))
    return None


def classify_member(relpath: str) -> str:
    """Куда ложится участник (после нормализации/flatten): 'leonidanet' или 'root'.

    Всё под '_LeonidaNet/' (регистронезависимо) — в папку сборки '_LeonidaNet';
    остальное — файлы корня игры.
    """
    segs = normalize_relpath(relpath).split("/")
    if segs and segs[0].lower() == LEONIDA_PREFIX.lower():
        return "leonidanet"
    return "root"


def is_junk(relpath: str) -> bool:
    """True для системного мусора (.DS_Store / Thumbs.db / desktop.ini / __MACOSX / __pycache__)."""
    segs = normalize_relpath(relpath).split("/")
    if not segs:
        return True
    for seg in segs[:-1]:
        if seg.lower() in JUNK_DIRS:
            return True
    return segs[-1].lower() in JUNK_NAMES


# ============================ Файловые утилиты (IO) ============================


def files_dir(mirror_root: str) -> Path:
    return Path(mirror_root) / FILES_DIRNAME


def manifest_path(mirror_root: str) -> Path:
    return Path(mirror_root) / MANIFEST_NAME


def sums_path(mirror_root: str) -> Path:
    return files_dir(mirror_root) / SUMS_NAME


def launcher_path(mirror_root: str) -> Path:
    return Path(mirror_root) / LAUNCHER_EXE_NAME


def sha256_file(path) -> str:
    """SHA-256 файла шестнадцатеричными строчными буквами (64 hex)."""
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(65536), b""):
            h.update(chunk)
    return h.hexdigest()


def write_text_atomic(path, text: str) -> None:
    """Атомарная запись текста (LF-переводы строк) через temp-файл + os.replace."""
    p = Path(path)
    p.parent.mkdir(parents=True, exist_ok=True)
    tmp = p.with_name(p.name + ".tmp")
    with open(tmp, "w", encoding="utf-8", newline="\n") as f:
        f.write(text)
    os.replace(tmp, p)


def count_distribution_files(files_root) -> int:
    """Число файлов раздачи в files/ (без самого SHA256SUMS.txt)."""
    base = Path(files_root)
    if not base.is_dir():
        return 0
    return sum(1 for p in base.rglob("*") if p.is_file() and p.name != SUMS_NAME)


def build_sums_text(files_root) -> str:
    """Сгенерировать содержимое files/SHA256SUMS.txt: 'HASH  путь/относительно/корня'.

    Пути через '/', отсортированы по пути (детерминизм). Сам SHA256SUMS.txt исключается.
    Формат совпадает с VpsMirrorClient.ParseSums: 64 hex + пробелы + путь.
    """
    base = Path(files_root)
    lines: List[str] = []
    if base.is_dir():
        for p in sorted(base.rglob("*"), key=lambda x: x.as_posix()):
            if not p.is_file():
                continue
            rel = p.relative_to(base).as_posix()
            if rel == SUMS_NAME:
                continue  # сам sums-файл в список не включаем
            lines.append(f"{sha256_file(p)}  {rel}")
    return "\n".join(lines) + ("\n" if lines else "")


# ============================ manifest.json (чистая логика) ============================


def build_manifest(version: str, build_tag: str, file_count: int,
                   generated: Optional[str] = None) -> Dict[str, object]:
    """Словарь manifest.json зеркала (поля как в C# MirrorManifest)."""
    if generated is None:
        generated = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
    return {
        "version": version,
        "build_tag": build_tag,
        "file_count": int(file_count),
        "generated": generated,
    }


def manifest_json(manifest: Dict[str, object]) -> str:
    """Детерминированный JSON manifest.json (2 пробела + финальный перевод строки)."""
    return json.dumps(manifest, ensure_ascii=False, indent=2, sort_keys=True) + "\n"


def manifest_effective_version(manifest: Optional[Dict[str, object]]) -> Optional[str]:
    """Эффективная версия: 'version', иначе 'build_tag', иначе None (как MirrorManifest.EffectiveVersion)."""
    if not isinstance(manifest, dict):
        return None
    v = str(manifest.get("version") or "").strip()
    if v:
        return v
    bt = str(manifest.get("build_tag") or "").strip()
    if bt:
        return bt
    return None


def read_manifest_version(path) -> Optional[str]:
    """Прочитать эффективную версию из manifest.json; None если файла нет / он битый."""
    try:
        with open(path, encoding="utf-8") as f:
            data = json.load(f)
    except (OSError, ValueError):
        return None
    return manifest_effective_version(data)


# ============================ Распаковка релизного .zip (IO) ============================


@dataclass
class ExtractResult:
    """Итог распаковки одного .zip в files/ (для отчётов и тестов)."""
    written: List[str] = field(default_factory=list)          # относительные пути, записанные в files/
    skipped_unsafe: List[str] = field(default_factory=list)   # небезопасные (Zip Slip) записи
    skipped_junk: List[str] = field(default_factory=list)     # системный мусор
    top_strip: Optional[str] = None                           # срезанный каталог-обёртка


def extract_release_zip(zip_path, files_root, prune_junk: bool = True) -> ExtractResult:
    """Распаковать релизный .zip в files/, разделив корень игры и '_LeonidaNet/'.

    - Срезается единственный каталог-обёртка (compute_top_strip), если он есть.
    - Небезопасные пути (Zip Slip) и системный мусор отсеиваются.
    - '_LeonidaNet/...' ложится в files/_LeonidaNet/..., остальное — в files/<путь>.
    """
    files_root = Path(files_root)
    files_root.mkdir(parents=True, exist_ok=True)
    result = ExtractResult()

    with zipfile.ZipFile(zip_path) as zf:
        names = zf.namelist()
        result.top_strip = compute_top_strip(names)
        for info in zf.infolist():
            raw = info.filename
            rp = normalize_relpath(raw)
            if not rp:
                continue
            # Срез верхнего каталога-обёртки (если определён).
            if result.top_strip:
                prefix = result.top_strip + "/"
                if rp == result.top_strip:
                    continue  # сама запись-каталог обёртки
                if not rp.startswith(prefix):
                    continue  # не относится к обёртке (не должно случаться) — пропускаем
                rp = rp[len(prefix):]
                if not rp:
                    continue
            if is_unsafe_relpath(rp):
                result.skipped_unsafe.append(raw)
                continue
            if prune_junk and is_junk(rp):
                result.skipped_junk.append(rp)
                continue
            dest = files_root / rp
            if info.is_dir():
                dest.mkdir(parents=True, exist_ok=True)
                continue
            dest.parent.mkdir(parents=True, exist_ok=True)
            with zf.open(info) as src, open(dest, "wb") as out:
                shutil.copyfileobj(src, out)
            result.written.append(rp)
    return result


# ============================ Очистка старых версий / временных .zip (IO) ============================


def cleanup_stale_versions(cache_dir, min_version: Tuple[int, int, int] = MIN_VERSION) -> List[str]:
    """Удалить из кэша версий подкаталоги с версией < min_version (экономия места на VPS).

    Нераспознанные имена (parse_tag_version -> None) НЕ трогаем (не ломаем нестандартные теги).
    Возвращает список удалённых имён.
    """
    cache = Path(cache_dir)
    removed: List[str] = []
    if not cache.is_dir():
        return removed
    for entry in sorted(cache.iterdir()):
        if not entry.is_dir():
            continue
        version = parse_tag_version(entry.name)
        if version is not None and version < min_version:
            shutil.rmtree(entry, ignore_errors=True)
            removed.append(entry.name)
    return removed


def prune_temp_zips(tmp_dir) -> List[str]:
    """Удалить временные '*.zip' из каталога (после распаковки). Возвращает удалённые имена."""
    tmp = Path(tmp_dir)
    removed: List[str] = []
    if not tmp.is_dir():
        return removed
    for entry in tmp.iterdir():
        if entry.is_file() and entry.name.lower().endswith(".zip"):
            try:
                entry.unlink()
                removed.append(entry.name)
            except OSError:
                pass
    return removed


# ============================ Сетевой слой (инъецируется) ============================


def _github_token() -> Optional[str]:
    tok = os.environ.get("GITHUB_TOKEN", "").strip()
    return tok or None


def _http_get_json(url: str, timeout: float = 30.0):
    headers = {"User-Agent": _HTTP_UA, "Accept": _HTTP_ACCEPT}
    tok = _github_token()
    if tok:
        headers["Authorization"] = f"Bearer {tok}"
    req = urllib.request.Request(url, headers=headers)
    with urllib.request.urlopen(req, timeout=timeout) as resp:
        return json.loads(resp.read().decode("utf-8"))


def download_to_file(url: str, dest, timeout: float = 120.0) -> None:
    """Скачать URL в dest (temp '.part' -> атомарный replace). Только для доверенных ссылок релиза."""
    dest = Path(dest)
    dest.parent.mkdir(parents=True, exist_ok=True)
    req = urllib.request.Request(url, headers={"User-Agent": _HTTP_UA})
    tmp = dest.with_name(dest.name + ".part")
    with urllib.request.urlopen(req, timeout=timeout) as resp:
        with open(tmp, "wb") as f:
            shutil.copyfileobj(resp, f)
    os.replace(tmp, dest)


def fetch_releases(repo: str, api: str = GITHUB_API, per_page: int = 30,
                   fetch_fn: Optional[Callable[[str], object]] = None) -> List[Dict]:
    """Список релизов репозитория (normalized); draft-релизы пропускаются.

    Версии < 0.70 НЕ отсеиваются здесь (это делает вызывающий код через is_supported_version).
    `fetch_fn(url) -> parsed JSON` инъецируется в тестах.
    """
    if not repo or "/" not in repo:
        raise ValueError(f"repo должен быть в формате 'owner/name', получено '{repo}'")
    url = f"{api.rstrip('/')}/repos/{repo}/releases?per_page={per_page}"
    getter = fetch_fn if fetch_fn is not None else _http_get_json
    data = getter(url)
    if not isinstance(data, list):
        return []
    releases: List[Dict] = []
    for r in data:
        if not isinstance(r, dict) or r.get("draft"):
            continue
        assets = []
        for a in r.get("assets", []) or []:
            if not isinstance(a, dict):
                continue
            assets.append({
                "name": str(a.get("name", "")),
                "url": str(a.get("browser_download_url", "")),
                "size": int(a.get("size", 0) or 0),
            })
        releases.append({
            "tag_name": str(r.get("tag_name", "")),
            "name": str(r.get("name", "")),
            "prerelease": bool(r.get("prerelease", False)),
            "assets": assets,
        })
    return releases


# ============================ Оркестрация: синхронизация одного релиза ============================


@dataclass
class SyncReport:
    """Итог синхронизации зеркала под один релиз."""
    tag: str
    version: str
    file_count: int
    zips: int
    launcher_saved: bool
    written: List[str] = field(default_factory=list)
    removed_zips: List[str] = field(default_factory=list)


def _is_zip_asset(name: str) -> bool:
    return name.lower().endswith(".zip")


def _is_launcher_asset(name: str) -> bool:
    return name.lower() in LAUNCHER_ASSET_NAMES


def sync_release(release: Dict, mirror_root: str,
                 download_fn: Callable[[str, str], None] = download_to_file,
                 prune_junk: bool = True,
                 generated: Optional[str] = None) -> SyncReport:
    """Синхронизировать зеркало под один релиз: распаковать .zip в files/, положить лаунчер +
    manifest.json, сгенерировать единый SHA256SUMS.txt, удалить временные .zip.

    `download_fn(url, dest_path)` инъецируется (в тестах — запись заранее подготовленных байт).
    """
    tag = str(release.get("tag_name", ""))
    assets: List[Dict] = list(release.get("assets", []) or [])
    zips = [a for a in assets if _is_zip_asset(a.get("name", ""))]
    launcher = next((a for a in assets if _is_launcher_asset(a.get("name", ""))), None)

    mirror_root = Path(mirror_root)
    mirror_root.mkdir(parents=True, exist_ok=True)
    fdir = files_dir(mirror_root)
    fdir.mkdir(parents=True, exist_ok=True)

    written: List[str] = []
    removed_zips: List[str] = []
    # Временные .zip скачиваем в отдельный temp-каталог и удаляем после распаковки.
    with tempfile.TemporaryDirectory(prefix="leonida-sync-") as td:
        for i, a in enumerate(zips):
            zpath = Path(td) / f"{i:03d}_{Path(a.get('name', 'asset.zip')).name}"
            download_fn(a.get("url", ""), str(zpath))
            res = extract_release_zip(zpath, fdir, prune_junk=prune_junk)
            written.extend(res.written)
        removed_zips = prune_temp_zips(td)

        launcher_saved = False
        if launcher is not None:
            download_fn(launcher.get("url", ""), str(launcher_path(mirror_root)))
            launcher_saved = True

    # Единый SHA256SUMS.txt по всему дереву files/ (после записи всех файлов).
    write_text_atomic(sums_path(mirror_root), build_sums_text(fdir))
    file_count = count_distribution_files(fdir)
    manifest = build_manifest(tag, tag, file_count, generated)
    write_text_atomic(manifest_path(mirror_root), manifest_json(manifest))

    return SyncReport(
        tag=tag,
        version=tag,
        file_count=file_count,
        zips=len(zips),
        launcher_saved=launcher_saved,
        written=written,
        removed_zips=removed_zips,
    )


def run_once(mirror_root: str = MIRROR_ROOT, repo: str = LAUNCHER_REPO,
             api: str = GITHUB_API, cache_dir: str = CACHE_DIR,
             fetch_fn: Optional[Callable[[str], object]] = None,
             download_fn: Callable[[str, str], None] = download_to_file,
             prune_junk: bool = True) -> Optional[SyncReport]:
    """Одна проверка: найти самый свежий поддерживаемый релиз; если он новее текущего
    manifest.json — синхронизировать. Всегда чистим кэш старых версий < 0.70.

    Возвращает SyncReport при фактической синхронизации, иначе None.
    """
    releases = fetch_releases(repo, api=api, fetch_fn=fetch_fn)
    current = read_manifest_version(manifest_path(mirror_root))

    synced: Optional[SyncReport] = None
    # API отдаёт релизы от новых к старым — берём первый поддерживаемый и более свежий.
    for rel in releases:
        tag = rel.get("tag_name", "")
        if not is_supported_version(tag):
            continue  # версия < 0.70 (или пустая) — игнорируем
        if should_sync(current, tag):
            synced = sync_release(rel, mirror_root, download_fn=download_fn,
                                  prune_junk=prune_junk)
            break

    # Хозяйственная очистка: старые версии < 0.70 из кэша (экономия места на диске).
    cleanup_stale_versions(cache_dir)
    return synced


# ============================ CLI ============================


def _build_arg_parser() -> argparse.ArgumentParser:
    ap = argparse.ArgumentParser(
        description="Авто-распаковщик GitHub Releases в VPS-зеркало LeonidaNet.")
    ap.add_argument("--once", action="store_true",
                    help="выполнить одну проверку и выйти (по умолчанию — демон)")
    ap.add_argument("--interval", type=int, default=3600,
                    help="интервал опроса в секундах для режима демона (по умолчанию 3600)")
    ap.add_argument("--mirror-root", default=MIRROR_ROOT, help="корень зеркала (web-раздачи)")
    ap.add_argument("--repo", default=LAUNCHER_REPO, help="репозиторий 'owner/name'")
    ap.add_argument("--api", default=GITHUB_API, help="базовый URL GitHub API")
    ap.add_argument("--cache-dir", default=CACHE_DIR, help="каталог-кэш версий (чистка < 0.70)")
    ap.add_argument("--no-prune-junk", action="store_true",
                    help="не отсеивать системный мусор при распаковке")
    return ap


def main(argv: Optional[Sequence[str]] = None) -> int:
    args = _build_arg_parser().parse_args(argv)
    prune_junk = not args.no_prune_junk

    def _tick() -> Optional[SyncReport]:
        try:
            return run_once(
                mirror_root=args.mirror_root, repo=args.repo, api=args.api,
                cache_dir=args.cache_dir, prune_junk=prune_junk)
        except (urllib.error.URLError, OSError, ValueError, zipfile.BadZipFile) as exc:
            print(f"[sync-mirror] ОШИБКА проверки: {exc}", file=sys.stderr)
            return None

    if args.once:
        report = _tick()
        if report is not None:
            print(f"[sync-mirror] синхронизировано {report.tag}: "
                  f"{report.file_count} файлов, лаунчер={'да' if report.launcher_saved else 'нет'}")
        else:
            print("[sync-mirror] новой поддерживаемой версии нет — без изменений")
        return 0

    print(f"[sync-mirror] демон: опрос каждые {args.interval}с (repo={args.repo})")
    while True:
        _tick()
        time.sleep(max(1, args.interval))


if __name__ == "__main__":
    raise SystemExit(main())