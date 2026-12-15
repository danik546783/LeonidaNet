"""Обрезчик скриншотов фотосессии скинов → assets/skins_img/<id>.png (256×256).

Берёт папку со скриншотами (PNG/JPEG), вырезает центральный портрет и сохраняет
как <id>.png в assets/skins_img/ (каталог создаётся автоматически). пути из
каталога (поле "preview" в assets/skins.json) начинают показывать реальные фото
в карточке «Профиль игрока» лаунчера.

Сопоставление файлов и ID:
  * если имя файла начинается с ID как отдельное число ("10.png", "21_screen.png",
    "40 - копия.png") — используется этот ID;
  * остальные файлы раскладываются по оставшимся ID из каталога в порядке
    сортировки по времени съёмки (mtime) — т.е. порядок скриншотов = порядок ID.

Использование:
    python tools/crop_skins.py <папка_со_скриншотами>
    [--out assets/skins_img] [--size 256] [--ids assets/skins.json]
"""
from __future__ import annotations

import argparse
import re
import sys
from pathlib import Path

from PIL import Image

# Консоль Windows (cp1251/cp866) не кодирует «→»/«×»: переводим вывод в UTF-8
# с заменой невозможных символов, иначе print падает UnicodeEncodeError.
for _stream in (sys.stdout, sys.stderr):
    try:
        _stream.reconfigure(encoding="utf-8", errors="replace")
    except (AttributeError, OSError):  # noqa: BLE001 — не-поток/закрытый поток
        pass

IMAGE_EXTS = {".png", ".jpg", ".jpeg", ".bmp", ".webp"}
ID_RE = re.compile(r'"id"\s*:\s*"(\d+)"')
# ID в начале имени файла (отдельное числовое значение до разделителя/конца).
LEADING_ID_RE = re.compile(r"^(\d+)(?=[^\d]|$)")
RESAMPLE = getattr(getattr(Image, "Resampling", Image), "LANCZOS")


def load_ids(ids_path: Path) -> list[str]:
    if not ids_path.exists():
        sys.exit(f"ошибка: каталог ID не найден: {ids_path}")
    ids = ID_RE.findall(ids_path.read_text(encoding="utf-8"))
    if not ids:
        sys.exit(f"ошибка: в {ids_path} не найдено ни одного \"id\"")
    return ids


def collect_shots(folder: Path) -> list[Path]:
    shots = [
        p for p in folder.iterdir()
        if p.is_file() and p.suffix.lower() in IMAGE_EXTS
    ]
    if not shots:
        sys.exit(f"ошибка: в {folder} нет изображений (png/jpg/bmp/webp)")
    # Порядок съёмки: по времени изменения файла (имена скриншотов игры не гарантированы).
    shots.sort(key=lambda p: (p.stat().st_mtime, p.name))
    return shots


def explicit_id(shot: Path, ids: list[str]) -> str | None:
    m = LEADING_ID_RE.match(shot.stem)
    if m and m.group(1) in ids:
        return m.group(1)
    return None


def assign(shots: list[Path], ids: list[str]) -> dict[str, Path]:
    """Явные имена (10.png и т.п.) → свои ID; остальные — по порядку в каталоге."""
    mapping: dict[str, Path] = {}
    rest: list[Path] = []
    for shot in shots:
        shot_id = explicit_id(shot, ids)
        if shot_id is not None and shot_id not in mapping:
            mapping[shot_id] = shot
        else:
            rest.append(shot)
    remaining_ids = [i for i in ids if i not in mapping]
    for shot_id, shot in zip(remaining_ids, rest):
        mapping[shot_id] = shot
    if len(rest) > len(remaining_ids):
        print(f"предупреждение: {len(rest) - len(remaining_ids)} лишний(их) скриншот(ов) пропущено")
    return mapping


def crop_center(src: Path, dst: Path, size: int) -> None:
    with Image.open(src) as im:
        w, h = im.size
        side = min(w, h)
        left, top = (w - side) // 2, (h - side) // 2
        im = im.crop((left, top, left + side, top + side))
        im = im.resize((size, size), RESAMPLE)
        dst.parent.mkdir(parents=True, exist_ok=True)
        im.save(dst, "PNG")


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(
        description="Вырезать центральные 256×256 портреты из скриншотов фотосессии скинов.")
    ap.add_argument("shots", type=Path, help="папка со скриншотами")
    ap.add_argument("--out", type=Path, default=Path("assets/skins_img"),
                    help="куда сохранять <id>.png (по умолчанию assets/skins_img)")
    ap.add_argument("--size", type=int, default=256, help="сторона портрета в px (по умолчанию 256)")
    ap.add_argument("--ids", type=Path, default=Path("assets/skins.json"),
                    help="каталог ID (по умолчанию assets/skins.json)")
    args = ap.parse_args(argv)

    if not args.shots.is_dir():
        sys.exit(f"ошибка: папка со скриншотами не найдена: {args.shots}")
    if args.size <= 0:
        sys.exit("ошибка: --size должен быть больше 0")

    ids = load_ids(args.ids)
    shots = collect_shots(args.shots)
    mapping = assign(shots, ids)

    saved = 0
    for shot_id in ids:
        shot = mapping.get(shot_id)
        if shot is None:
            continue
        dst = args.out / f"{shot_id}.png"
        try:
            crop_center(shot, dst, args.size)
        except Exception as exc:  # noqa: BLE001 — битый файл не должен ронять пакетную обработку
            print(f"пропуск {shot.name}: {exc}")
            continue
        saved += 1
        print(f"OK {shot.name} → {dst} ({args.size}×{args.size})")

    if saved == 0:
        sys.exit("ошибка: не удалось сохранить ни одного портрета")
    print(f"Готово: {saved} портрет(ов) в {args.out}. Перезапусти лаунчер — фото появятся в профиле.")
    return 0


if __name__ == "__main__":
    sys.exit(main())