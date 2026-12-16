# -*- coding: utf-8 -*-
"""Каталог скинов: assets/skins.json ↔ tools/gen_skin_catalog.py ↔ SkinCatalog.cs.

Контракт (§4 п.2): ID 1..350 строго возрастающие; тиры по ролям:
ID 1 — creator/exclusive; 2-10 — admin/SWAT; 11-25 — moder/gov;
26-80 — vip/gang; 81-350 — player (нечётные — мужчины, чётные — женщины).
"""
import json
import re
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parent.parent
SKINS_JSON = ROOT / "assets" / "skins.json"
GENERATOR = ROOT / "tools" / "gen_skin_catalog.py"
CATALOG_CS = ROOT / "src" / "LeonidaNet.Core" / "Skins" / "SkinCatalog.cs"

# Пары (имя пула в генераторе, имя константы в SkinCatalog.cs).
POOL_NAMES = {
    "CREATOR_MODEL": "CreatorModel",
    "SWAT_MODELS": "SwatModels",
    "GOV_MODELS": "GovModels",
    "GANG_MODELS": "GangModels",
    "PLAYER_MALE": "PlayerMaleModels",
    "PLAYER_FEMALE": "PlayerFemaleModels",
}


@pytest.fixture(scope="module")
def skins():
    data = json.loads(SKINS_JSON.read_text(encoding="utf-8"))
    assert data["catalog_version"] == 2
    return data["skins"]


def _py_pool(name):
    src = GENERATOR.read_text(encoding="utf-8")
    m = re.search(name + r"\s*=\s*\[(.*?)\]", src, re.S)
    if m:
        return re.findall(r'"([^"]+)"', m.group(1))
    m = re.search(name + r'\s*=\s*"([^"]+)"', src)  # одиночная модель (CREATOR_MODEL)
    assert m, f"пул {name} не найден в генераторе"
    return m.group(1).split()


def _cs_pool(name):
    src = CATALOG_CS.read_text(encoding="utf-8")
    m = re.search(r'private const string ' + name + r' = "([^"]+)";', src)
    assert m, f"константа {name} не найдена в SkinCatalog.cs"
    return m.group(1).split()


def test_ids_strictly_increasing(skins):
    assert [int(s["id"]) for s in skins] == list(range(1, 351))


def test_tier_min_roles(skins):
    by_id = {int(s["id"]): s for s in skins}
    assert by_id[1]["min_role"] == "creator"
    assert by_id[1]["category"] == "exclusive"
    for sid in (2, 10):
        assert by_id[sid]["min_role"] == "admin"
    for sid in (11, 25):
        assert by_id[sid]["min_role"] == "moder"
    for sid in (26, 80):
        assert by_id[sid]["min_role"] == "vip"
    for sid in (81, 350):
        assert by_id[sid]["min_role"] == "player"


def test_player_gender_parity(skins):
    by_id = {int(s["id"]): s for s in skins}
    for sid in range(81, 351):
        s = by_id[sid]
        if sid % 2 == 1:
            assert s["gender"] == "male" and s["category"] == "male", sid
        else:
            assert s["gender"] == "female" and s["category"] == "female", sid


def test_models_tags_names_non_empty(skins):
    for s in skins:
        assert s["model"], s["id"]
        assert s["tags"], s["id"]
        assert s["name_ru"] and s["name_en"], s["id"]


def test_upper_tier_models_unique(skins):
    # Верхние тиры (пул ≥ размера тиера) — модели без повторов.
    for lo, hi in ((1, 1), (2, 10), (11, 25), (26, 80)):
        models = [s["model"] for s in skins if lo <= int(s["id"]) <= hi]
        assert len(models) == len(set(models)), (lo, hi)


def test_cs_pools_match_generator():
    # C#-пулы байт-в-байт как в генераторе — иначе DefaultCatalog и skins.json расходятся.
    for py_name, cs_name in POOL_NAMES.items():
        assert _py_pool(py_name) == _cs_pool(cs_name), py_name