"""Юнит-тесты авто-распаковщика релизов (deploy_vps/sync_mirror.py).

Проверяют чистую логику (парсинг версии >= 0.70 как BuildVersionFilter/TagVersion,
маршрутизация 'корень игры / _LeonidaNet/', flatten, Zip-Slip guard, генерация
SHA256SUMS.txt / manifest.json, очистка старых версий) и IO-оркестрацию (распаковка
реального .zip, sync_release, run_once) на tmp_path с инъецированными download/fetch.
Сеть не трогается: fetch_fn/download_fn подменяются фейками.
"""
from __future__ import annotations

import importlib.util
import json
import zipfile
from pathlib import Path

import pytest

REPO_ROOT = Path(__file__).resolve().parents[1]
SYNC_PATH = REPO_ROOT / "deploy_vps" / "sync_mirror.py"


def _load_sync():
    """Загрузить sync_mirror.py как модуль (stdlib-only, без побочных эффектов при импорте).

    Модуль регистрируется в sys.modules ДО exec_module — иначе @dataclass не найдёт
    свой модуль через cls.__module__ (sys.modules.get(...) -> None) и упадёт.
    """
    spec = importlib.util.spec_from_file_location("sync_mirror_mod", SYNC_PATH)
    mod = importlib.util.module_from_spec(spec)
    import sys
    sys.modules["sync_mirror_mod"] = mod
    spec.loader.exec_module(mod)
    return mod


@pytest.fixture(scope="module")
def sm():
    return _load_sync()


def _make_zip(path, members):
    """Собрать .zip: members — список (arcname, bytes|None); None -> запись-каталог."""
    with zipfile.ZipFile(path, "w", zipfile.ZIP_DEFLATED) as zf:
        for name, data in members:
            if data is None:
                zf.writestr(name, b"")  # arcname с '/' => directory-запись
            else:
                zf.writestr(name, data)


# ============================ Версии ============================


def test_parse_tag_version_basic(sm):
    assert sm.parse_tag_version("v0.7.0") == (0, 7, 0)
    assert sm.parse_tag_version("0.70") == (0, 70, 0)      # '0.70' == '0.7.0' по компонентам
    assert sm.parse_tag_version("v0.7.1-beta") == (0, 7, 1)  # суффикс игнорируется
    assert sm.parse_tag_version("v2.5") == (2, 5, 0)        # недостающие компоненты = 0
    assert sm.parse_tag_version("V1.2.3.4") == (1, 2, 3)    # только 3 компонента
    assert sm.parse_tag_version("nightly-build") is None    # нечисловой тег
    assert sm.parse_tag_version("") is None
    assert sm.parse_tag_version(None) is None
    assert sm.parse_tag_version("   ") is None


def test_parse_tag_version_overflow_guard(sm):
    # Число вне int32 не парсится (как C# int.TryParse) -> тег не распознан.
    assert sm.parse_tag_version("v99999999999.1.0") is None


def test_is_supported_version_threshold(sm):
    # Реплика VersionFilterTests.IsSupported_Threshold070.
    assert sm.is_supported_version("v0.7.0") is True
    assert sm.is_supported_version("0.70") is True
    assert sm.is_supported_version("v0.7.1") is True
    assert sm.is_supported_version("v0.7.4") is True
    assert sm.is_supported_version("v1.0.0") is True
    assert sm.is_supported_version("v2.5") is True
    assert sm.is_supported_version("v0.7.1-beta") is True   # prerelease >= 0.70
    assert sm.is_supported_version("nightly-build") is True  # нераспознанный формат — сохраняем
    assert sm.is_supported_version("v0.6.9") is False
    assert sm.is_supported_version("v0.5.5") is False
    assert sm.is_supported_version("v0.1.0") is False
    assert sm.is_supported_version("") is False
    assert sm.is_supported_version(None) is False


def test_should_sync(sm):
    assert sm.should_sync(None, "v0.7.4") is True            # текущей версии нет -> синк
    assert sm.should_sync("v0.7.3", "v0.7.4") is True        # новее -> синк
    assert sm.should_sync("v0.7.4", "v0.7.4") is False       # та же -> без синка
    assert sm.should_sync("v0.7.4", "v0.7.3") is False       # старее -> без синка
    assert sm.should_sync("v0.7.0", "v0.6.9") is False       # < 0.70 игнорируется
    assert sm.should_sync("v0.7.0", "nightly-build") is False  # нераспознанный latest -> без действия


# ============================ Пути в архиве ============================


def test_normalize_relpath(sm):
    assert sm.normalize_relpath("a\\b\\c.dll") == "a/b/c.dll"
    assert sm.normalize_relpath("./safe.dll") == "safe.dll"
    assert sm.normalize_relpath("/leading.dll") == "leading.dll"
    assert sm.normalize_relpath("a//b") == "a/b"


def test_is_unsafe_relpath(sm):
    assert sm.is_unsafe_relpath("../evil.dll") is True
    assert sm.is_unsafe_relpath("a/../../evil.dll") is True
    assert sm.is_unsafe_relpath("/absolute.dll") is True
    assert sm.is_unsafe_relpath("C:/Windows/evil2.dll") is True
    assert sm.is_unsafe_relpath("safe.dll") is False
    assert sm.is_unsafe_relpath("_LeonidaNet/Vodka/vodka.exe") is False


def test_compute_top_strip(sm):
    # Единственный каталог-обёртка, файлов в корне нет -> срезаем его.
    assert sm.compute_top_strip([
        "Menyoo-DX12-v0.7.4/dxgi.dll",
        "Menyoo-DX12-v0.7.4/_LeonidaNet/Vodka/vodka.exe",
    ]) == "Menyoo-DX12-v0.7.4"
    # Есть файл в корне -> плоская распаковка (не срезаем).
    assert sm.compute_top_strip(["dxgi.dll", "wrap/x.dll"]) is None
    # Несколько верхних каталогов -> не срезаем.
    assert sm.compute_top_strip(["a/x.dll", "b/y.dll"]) is None
    # Запись-каталог обёртки (с '/' ) всё ещё определяется как обёртка.
    assert sm.compute_top_strip(["wrap/", "wrap/x.dll"]) == "wrap"


def test_classify_member(sm):
    assert sm.classify_member("_LeonidaNet/Vodka/vodka.exe") == "leonidanet"
    assert sm.classify_member("_leonidanet/x.dll") == "leonidanet"   # регистронезависимо
    assert sm.classify_member("dxgi.dll") == "root"
    assert sm.classify_member("SDL3.dll") == "root"


def test_is_junk(sm):
    assert sm.is_junk(".DS_Store") is True
    assert sm.is_junk("Thumbs.db") is True
    assert sm.is_junk("__MACOSX/._dxgi.dll") is True
    assert sm.is_junk("dxgi.dll") is False
    assert sm.is_junk("_LeonidaNet/Vodka/vodka.exe") is False


# ============================ Файловые утилиты / sums / manifest ============================


def test_sha256_file(sm, tmp_path):
    f = tmp_path / "x.bin"
    f.write_bytes(b"abc")
    # Известный SHA-256 от b"abc".
    assert sm.sha256_file(f) == (
        "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")


def test_build_sums_text_format_and_order(sm, tmp_path):
    fdir = tmp_path / "files"
    (fdir / "_LeonidaNet" / "Vodka").mkdir(parents=True)
    (fdir / "SDL3.dll").write_bytes(b"sdl")
    (fdir / "_LeonidaNet" / "Vodka" / "vodka.exe").write_bytes(b"vodka")
    # Сам sums-файл не должен попадать в список.
    (fdir / "SHA256SUMS.txt").write_text("stale", encoding="utf-8")

    text = sm.build_sums_text(fdir)
    lines = text.strip().split("\n")
    assert len(lines) == 2
    # Сортировка по пути: 'SDL3.dll' раньше '_LeonidaNet/...' (ASCII 'S'(83) < '_'(95)).
    assert lines[0].endswith("  SDL3.dll")
    assert lines[1].endswith("  _LeonidaNet/Vodka/vodka.exe")
    # Формат: 64 hex + два пробела + путь (как VpsMirrorClient.ParseSums).
    import re
    assert re.match(r"^[0-9a-f]{64}  \S", lines[0])
    assert "SHA256SUMS.txt" not in text


def test_build_sums_text_empty(sm, tmp_path):
    fdir = tmp_path / "files"
    fdir.mkdir()
    assert sm.build_sums_text(fdir) == ""


def test_manifest_roundtrip(sm):
    m = sm.build_manifest("v0.7.4", "v0.7.4", 42, generated="2026-12-19T00:00:00Z")
    assert m == {"version": "v0.7.4", "build_tag": "v0.7.4",
                 "file_count": 42, "generated": "2026-12-19T00:00:00Z"}
    js = sm.manifest_json(m)
    assert js.endswith("\n")
    assert json.loads(js) == m
    assert sm.manifest_effective_version(m) == "v0.7.4"


def test_manifest_effective_version_fallback(sm):
    # Пустой 'version' -> берём 'build_tag'.
    assert sm.manifest_effective_version({"version": "", "build_tag": "v0.7.1"}) == "v0.7.1"
    # Оба пусты -> None.
    assert sm.manifest_effective_version({"version": "  ", "build_tag": ""}) is None
    assert sm.manifest_effective_version(None) is None


def test_read_manifest_version(sm, tmp_path):
    p = tmp_path / "manifest.json"
    p.write_text(json.dumps({"version": "v0.7.4"}), encoding="utf-8")
    assert sm.read_manifest_version(p) == "v0.7.4"
    # Битый JSON -> None (не падаем).
    p.write_text("{ broken", encoding="utf-8")
    assert sm.read_manifest_version(p) is None
    # Нет файла -> None.
    assert sm.read_manifest_version(tmp_path / "missing.json") is None


# ============================ Распаковка .zip ============================


def test_extract_wrapper_flatten_and_routing(sm, tmp_path):
    """Обёртка срезается; _LeonidaNet/ и корень игры разводятся по местам."""
    zpath = tmp_path / "rel.zip"
    _make_zip(zpath, [
        ("Menyoo-DX12-v0.7.4/dxgi.dll", b"dxgi"),
        ("Menyoo-DX12-v0.7.4/SDL3.dll", b"sdl"),
        ("Menyoo-DX12-v0.7.4/_LeonidaNet/Vodka/vodka.exe", b"vodka"),
    ])
    fdir = tmp_path / "files"
    res = sm.extract_release_zip(zpath, fdir)

    assert res.top_strip == "Menyoo-DX12-v0.7.4"
    assert set(res.written) == {"SDL3.dll", "dxgi.dll", "_LeonidaNet/Vodka/vodka.exe"}
    assert (fdir / "dxgi.dll").read_bytes() == b"dxgi"
    assert (fdir / "SDL3.dll").read_bytes() == b"sdl"
    assert (fdir / "_LeonidaNet" / "Vodka" / "vodka.exe").read_bytes() == b"vodka"
    # Обёртка НЕ создана как папка в files/.
    assert not (fdir / "Menyoo-DX12-v0.7.4").exists()


def test_extract_flat_no_wrapper(sm, tmp_path):
    zpath = tmp_path / "rel.zip"
    _make_zip(zpath, [
        ("dxgi.dll", b"dxgi"),
        ("_LeonidaNet/vodka.exe", b"vodka"),
    ])
    fdir = tmp_path / "files"
    res = sm.extract_release_zip(zpath, fdir)
    assert res.top_strip is None
    assert set(res.written) == {"dxgi.dll", "_LeonidaNet/vodka.exe"}
    assert (fdir / "_LeonidaNet" / "vodka.exe").read_bytes() == b"vodka"


def test_extract_skips_unsafe_paths(sm, tmp_path):
    """Zip Slip: '..' и абсолютные пути отсеиваются, безопасный файл пишется."""
    zpath = tmp_path / "evil.zip"
    _make_zip(zpath, [
        ("safe.dll", b"safe"),
        ("../evil.dll", b"evil"),
        ("C:/Windows/evil2.dll", b"evil2"),
    ])
    fdir = tmp_path / "files"
    res = sm.extract_release_zip(zpath, fdir)
    assert res.written == ["safe.dll"]
    assert (fdir / "safe.dll").read_bytes() == b"safe"
    assert len(res.skipped_unsafe) == 2
    # Ничего не ушло за корень files/.
    assert not (tmp_path / "evil.dll").exists()


def test_extract_prunes_junk(sm, tmp_path):
    zpath = tmp_path / "rel.zip"
    _make_zip(zpath, [
        ("dxgi.dll", b"dxgi"),
        (".DS_Store", b"junk"),
        ("__MACOSX/._dxgi.dll", b"junk"),
    ])
    fdir = tmp_path / "files"
    res = sm.extract_release_zip(zpath, fdir)
    assert res.written == ["dxgi.dll"]
    assert (fdir / "dxgi.dll").read_bytes() == b"dxgi"
    assert not (fdir / ".DS_Store").exists()
    assert not (fdir / "__MACOSX").exists()
    assert len(res.skipped_junk) == 2


def test_extract_no_prune_keeps_junk(sm, tmp_path):
    zpath = tmp_path / "rel.zip"
    _make_zip(zpath, [("dxgi.dll", b"dxgi"), (".DS_Store", b"junk")])
    fdir = tmp_path / "files"
    res = sm.extract_release_zip(zpath, fdir, prune_junk=False)
    assert (fdir / ".DS_Store").read_bytes() == b"junk"
    assert ".DS_Store" in res.written


# ============================ Очистка старых версий / временных .zip ============================


def test_cleanup_stale_versions(sm, tmp_path):
    cache = tmp_path / "cache"
    for tag in ("v0.6.9", "v0.5.5", "v0.7.0", "v0.7.4", "nightly-build"):
        (cache / tag).mkdir(parents=True)
        (cache / tag / "f.bin").write_bytes(b"x")
    removed = sm.cleanup_stale_versions(cache)
    assert sorted(removed) == ["v0.5.5", "v0.6.9"]   # только < 0.70
    # Старьё удалено, актуальные и нераспознанные — на месте.
    assert not (cache / "v0.6.9").exists()
    assert not (cache / "v0.5.5").exists()
    assert (cache / "v0.7.0").is_dir()
    assert (cache / "v0.7.4").is_dir()
    assert (cache / "nightly-build").is_dir()        # нераспознанный формат не трогаем


def test_cleanup_stale_versions_missing_dir(sm, tmp_path):
    assert sm.cleanup_stale_versions(tmp_path / "nope") == []


def test_prune_temp_zips(sm, tmp_path):
    tmp = tmp_path / "dl"
    tmp.mkdir()
    (tmp / "a.zip").write_bytes(b"x")
    (tmp / "b.ZIP").write_bytes(b"x")
    (tmp / "keep.txt").write_bytes(b"x")
    removed = sm.prune_temp_zips(tmp)
    assert sorted(removed) == ["a.zip", "b.ZIP"]
    assert not (tmp / "a.zip").exists()
    assert (tmp / "keep.txt").exists()


# ============================ Сетевой слой (fetch_releases) ============================


def test_fetch_releases_normalizes_and_drops_drafts(sm):
    payload = [
        {"tag_name": "v0.7.4", "name": "0.7.4", "draft": False, "prerelease": False,
         "assets": [{"name": "Menyoo-DX12-v0.7.4.zip",
                     "browser_download_url": "https://x/z.zip", "size": 10}]},
        {"tag_name": "v0.9.9", "name": "draft", "draft": True, "assets": []},
    ]
    rels = sm.fetch_releases("danik546783/LeonidaNet",
                             fetch_fn=lambda url: payload)
    assert len(rels) == 1                       # draft отброшен
    assert rels[0]["tag_name"] == "v0.7.4"
    assert rels[0]["assets"][0]["url"] == "https://x/z.zip"
    assert rels[0]["assets"][0]["name"] == "Menyoo-DX12-v0.7.4.zip"


def test_fetch_releases_bad_repo(sm):
    with pytest.raises(ValueError):
        sm.fetch_releases("not-a-repo", fetch_fn=lambda url: [])


def test_fetch_releases_non_list(sm):
    assert sm.fetch_releases("o/r", fetch_fn=lambda url: {"error": "bad"}) == []


# ============================ Оркестрация: sync_release / run_once ============================


def _zip_bytes(members):
    import io
    buf = io.BytesIO()
    with zipfile.ZipFile(buf, "w", zipfile.ZIP_DEFLATED) as zf:
        for name, data in members:
            zf.writestr(name, data)
    return buf.getvalue()


def test_sync_release_end_to_end(sm, tmp_path):
    mirror = tmp_path / "mirror"
    zip_bytes = _zip_bytes([
        ("Menyoo-DX12-v0.7.4/dxgi.dll", b"dxgi"),
        ("Menyoo-DX12-v0.7.4/_LeonidaNet/Vodka/vodka.exe", b"vodka"),
    ])
    url_map = {
        "https://x/v0.7.4.zip": zip_bytes,
        "https://x/launcher.exe": b"LAUNCHER-BYTES",
    }

    def fake_dl(url, dest):
        Path(dest).write_bytes(url_map[url])

    release = {
        "tag_name": "v0.7.4", "name": "v0.7.4", "prerelease": False,
        "assets": [
            {"name": "v0.7.4.zip", "url": "https://x/v0.7.4.zip", "size": len(zip_bytes)},
            {"name": "LeonidaNet.Launcher.exe", "url": "https://x/launcher.exe", "size": 14},
        ],
    }
    report = sm.sync_release(release, str(mirror), download_fn=fake_dl,
                             generated="2026-12-19T00:00:00Z")

    assert report.tag == "v0.7.4"
    assert report.launcher_saved is True
    assert report.zips == 1
    # Дерево files/ разложено верно.
    fdir = mirror / "files"
    assert (fdir / "dxgi.dll").read_bytes() == b"dxgi"
    assert (fdir / "_LeonidaNet" / "Vodka" / "vodka.exe").read_bytes() == b"vodka"
    # Лаунчер положен РЯДОМ (в корень web-раздачи).
    assert (mirror / "LeonidaNet.Launcher.exe").read_bytes() == b"LAUNCHER-BYTES"
    # manifest.json + SHA256SUMS.txt сгенерированы.
    manifest = json.loads((mirror / "manifest.json").read_text(encoding="utf-8"))
    assert manifest["version"] == "v0.7.4"
    assert manifest["file_count"] == 2
    sums = (fdir / "SHA256SUMS.txt").read_text(encoding="utf-8")
    assert "dxgi.dll" in sums and "_LeonidaNet/Vodka/vodka.exe" in sums
    # Временные .zip удалены (в отчёте записаны удалённые имена).
    assert len(report.removed_zips) == 1


def test_sync_release_launcher_named_leonidanet_exe(sm, tmp_path):
    """Asset 'LeonidaNet.exe' тоже сохраняется как LeonidaNet.Launcher.exe."""
    mirror = tmp_path / "mirror"
    zip_bytes = _zip_bytes([("dxgi.dll", b"dxgi")])

    def fake_dl(url, dest):
        Path(dest).write_bytes(zip_bytes if url.endswith(".zip") else b"LAUNCHER")

    release = {
        "tag_name": "v0.7.4", "name": "v0.7.4", "prerelease": False,
        "assets": [
            {"name": "v0.7.4.zip", "url": "https://x/v0.7.4.zip", "size": 1},
            {"name": "LeonidaNet.exe", "url": "https://x/leonida.exe", "size": 7},
        ],
    }
    report = sm.sync_release(release, str(mirror), download_fn=fake_dl)
    assert report.launcher_saved is True
    assert (mirror / "LeonidaNet.Launcher.exe").read_bytes() == b"LAUNCHER"


def test_run_once_syncs_when_stale(sm, tmp_path):
    mirror = tmp_path / "mirror"
    cache = tmp_path / "cache"
    zip_bytes = _zip_bytes([("dxgi.dll", b"dxgi")])

    def fake_dl(url, dest):
        Path(dest).write_bytes(zip_bytes)

    releases = [
        {"tag_name": "v0.7.4", "name": "x", "prerelease": False,
         "assets": [{"name": "v0.7.4.zip", "url": "https://x/v0.7.4.zip", "size": 1}]},
        {"tag_name": "v0.6.9", "name": "old", "prerelease": False, "assets": []},
    ]
    report = sm.run_once(mirror_root=str(mirror), cache_dir=str(cache),
                         fetch_fn=lambda url: releases, download_fn=fake_dl)
    assert report is not None
    assert report.tag == "v0.7.4"          # версия < 0.70 пропущена, взят самый свежий
    assert (mirror / "files" / "dxgi.dll").exists()
    # Повторный прогон без новых релизов -> без изменений (manifest уже свежий).
    again = sm.run_once(mirror_root=str(mirror), cache_dir=str(cache),
                        fetch_fn=lambda url: releases, download_fn=fake_dl)
    assert again is None


def test_run_once_only_old_versions_no_sync(sm, tmp_path):
    mirror = tmp_path / "mirror"
    releases = [
        {"tag_name": "v0.6.9", "name": "old", "prerelease": False, "assets": []},
        {"tag_name": "v0.5.0", "name": "older", "prerelease": False, "assets": []},
    ]
    report = sm.run_once(mirror_root=str(mirror), cache_dir=str(tmp_path / "cache"),
                         fetch_fn=lambda url: releases,
                         download_fn=lambda u, d: Path(d).write_bytes(b""))
    assert report is None
    assert not (mirror / "files").exists() or not list((mirror / "files").iterdir())


def test_run_once_cleans_stale_cache(sm, tmp_path):
    mirror = tmp_path / "mirror"
    cache = tmp_path / "cache"
    (cache / "v0.6.9").mkdir(parents=True)
    (cache / "v0.7.4").mkdir(parents=True)
    sm.run_once(mirror_root=str(mirror), cache_dir=str(cache),
                fetch_fn=lambda url: [],
                download_fn=lambda u, d: Path(d).write_bytes(b""))
    assert not (cache / "v0.6.9").exists()   # старьё < 0.70 вычищено
    assert (cache / "v0.7.4").is_dir()        # актуальное на месте


# ============================ Runtime-компоненты (SDL3 / D3D12 / DLSS) ============================


def _sha_bytes(b: bytes) -> str:
    import hashlib
    return hashlib.sha256(b).hexdigest()


def test_sync_runtime_components_writes_full_set(sm, tmp_path):
    """Полный комплект: SDL3.dll + D3D12 (2 dll из nupkg) + DLSS ложатся в files/."""
    mirror = tmp_path / "mirror"
    sdl, core, layers, dlss = b"sdl-bytes", b"core-bytes", b"layers-bytes", b"dlss-bytes"
    sdl_zip = _zip_bytes([(sm.RUNTIME_SDL3_ENTRY, sdl)])
    nupkg = _zip_bytes([
        ("build/native/bin/x64/D3D12Core.dll", core),
        ("build/native/bin/x64/d3d12SDKLayers.dll", layers),
    ])
    url_map = {
        sm.RUNTIME_SDL3_ZIP_URL: sdl_zip,
        sm.RUNTIME_D3D12_NUPKG_URL: nupkg,
        sm.RUNTIME_DLSS_URL: dlss,
    }
    calls = []

    def fake_dl(url, dest):
        calls.append(url)
        Path(dest).write_bytes(url_map[url])

    report = sm.sync_runtime_components(
        str(mirror), download_fn=fake_dl,
        sha256map={"SDL3.dll": _sha_bytes(sdl),
                   "D3D12/D3D12Core.dll": _sha_bytes(core),
                   "D3D12/d3d12SDKLayers.dll": _sha_bytes(layers),
                   "dlss/nvngx_dlss.dll": _sha_bytes(dlss)},
        archive_sha256={"sdl3_zip": _sha_bytes(sdl_zip),
                        "d3d12_nupkg": _sha_bytes(nupkg)})

    assert report.errors == []
    assert sorted(report.written) == ["D3D12/D3D12Core.dll", "D3D12/d3d12SDKLayers.dll",
                                      "SDL3.dll", "dlss/nvngx_dlss.dll"]
    fdir = mirror / "files"
    assert (fdir / "SDL3.dll").read_bytes() == sdl
    assert (fdir / "D3D12" / "D3D12Core.dll").read_bytes() == core
    assert (fdir / "D3D12" / "d3d12SDKLayers.dll").read_bytes() == layers
    assert (fdir / "dlss" / "nvngx_dlss.dll").read_bytes() == dlss
    assert len(calls) == 3  # zip SDL3 + nupkg D3D12 + прямой файл DLSS


def test_sync_runtime_components_skips_existing(sm, tmp_path):
    """Файлы, уже лежащие в files/ с верным SHA-256, НЕ перекачиваются."""
    mirror = tmp_path / "mirror"
    fdir = mirror / "files"
    payload = {"SDL3.dll": b"sdl", "D3D12/D3D12Core.dll": b"core",
               "D3D12/d3d12SDKLayers.dll": b"layers", "dlss/nvngx_dlss.dll": b"dlss"}
    sha_map = {}
    for rel, data in payload.items():
        dest = fdir / rel
        dest.parent.mkdir(parents=True, exist_ok=True)
        dest.write_bytes(data)
        sha_map[rel] = _sha_bytes(data)

    def no_dl(url, dest):
        raise AssertionError("скачиваний не должно происходить")

    report = sm.sync_runtime_components(str(mirror), download_fn=no_dl, sha256map=sha_map)
    assert report.written == []
    assert report.errors == []


def test_sync_runtime_components_hash_mismatch_reports_error(sm, tmp_path):
    """Битые байты «сети» (реальные эталонные хэши) -> ошибки, файлы НЕ записываются."""
    mirror = tmp_path / "mirror"
    sdl_zip = _zip_bytes([(sm.RUNTIME_SDL3_ENTRY, b"fake-sdl")])
    nupkg = _zip_bytes([
        ("build/native/bin/x64/D3D12Core.dll", b"fake-core"),
        ("build/native/bin/x64/d3d12SDKLayers.dll", b"fake-layers"),
    ])
    url_map = {sm.RUNTIME_SDL3_ZIP_URL: sdl_zip, sm.RUNTIME_D3D12_NUPKG_URL: nupkg,
               sm.RUNTIME_DLSS_URL: b"fake-dlss"}

    def fake_dl(url, dest):
        Path(dest).write_bytes(url_map[url])

    errors = []
    report = sm.sync_runtime_components(str(mirror), download_fn=fake_dl,
                                        on_error=errors.append)
    assert report.written == []
    assert errors  # по каждой компоненте собрана ошибка
    assert not (mirror / "files" / "SDL3.dll").exists()
    assert not (mirror / "files" / "D3D12").exists()
    assert not (mirror / "files" / "dlss").exists()


def test_run_once_syncs_runtime_components_and_refresh_sums(sm, tmp_path):
    """run_once БЕЗ релизов всё равно наполняет files/ runtime-компонентами и
    перегенерирует SHA256SUMS.txt + manifest.json."""
    mirror = tmp_path / "mirror"
    sdl, core, layers, dlss = b"sdl", b"core", b"layers", b"dlss"
    sdl_zip = _zip_bytes([(sm.RUNTIME_SDL3_ENTRY, sdl)])
    nupkg = _zip_bytes([
        ("build/native/bin/x64/D3D12Core.dll", core),
        ("build/native/bin/x64/d3d12SDKLayers.dll", layers),
    ])
    url_map = {sm.RUNTIME_SDL3_ZIP_URL: sdl_zip, sm.RUNTIME_D3D12_NUPKG_URL: nupkg,
               sm.RUNTIME_DLSS_URL: dlss}

    def fake_dl(url, dest):
        Path(dest).write_bytes(url_map[url])

    report = sm.run_once(
        mirror_root=str(mirror), cache_dir=str(tmp_path / "cache"),
        fetch_fn=lambda url: [],  # релизов нет вообще
        download_fn=fake_dl,
        runtime_sha256={"SDL3.dll": _sha_bytes(sdl),
                        "D3D12/D3D12Core.dll": _sha_bytes(core),
                        "D3D12/d3d12SDKLayers.dll": _sha_bytes(layers),
                        "dlss/nvngx_dlss.dll": _sha_bytes(dlss)},
        runtime_archive_sha256={"sdl3_zip": _sha_bytes(sdl_zip),
                                "d3d12_nupkg": _sha_bytes(nupkg)})

    assert report is None  # синхронизации релиза не было
    fdir = mirror / "files"
    assert (fdir / "SDL3.dll").read_bytes() == sdl
    assert (fdir / "D3D12" / "d3d12SDKLayers.dll").read_bytes() == layers
    # SHA256SUMS.txt + manifest.json перегенерированы и включают новые файлы.
    sums = (fdir / "SHA256SUMS.txt").read_text(encoding="utf-8")
    assert "SDL3.dll" in sums and "D3D12/d3d12SDKLayers.dll" in sums
    manifest = json.loads((mirror / "manifest.json").read_text(encoding="utf-8"))
    assert manifest["file_count"] == 4