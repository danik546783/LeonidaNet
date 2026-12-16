"""Генератор каталога скинов LeonidaNet: assets/skins.json на 350 записей.

Строгая возрастающая нумерация ID (тиры по ролям, §4 п.2):

    ID 1        — creator  (category=exclusive,  min_role=creator)
    ID 2-10     — admin    (category=swat,       min_role=admin)
    ID 11-25    — moder    (category=gov,        min_role=moder)
    ID 26-80    — vip      (category=gang,       min_role=vip)
    ID 81-350   — player   (category=male/female,min_role=player)

Модель педов — каноничные игровые hashes (a_m_m_* / a_f_* / s_m_m_* / s_m_y_*),
детерминированно закреплённые за ID (повторный запуск = тот же файл).
Теги (`tags`) дописываются VLM-скриптом tools/tag_skins_vlm.py в этот же файл;
без VLM генерируются базовые теги группы.

Использование (из корня репозитория):
    python tools/gen_skin_catalog.py            # → assets/skins.json
    python tools/gen_skin_catalog.py --check    # не писать, проверить текущий файл
"""
from __future__ import annotations

import argparse
import json
import sys
from pathlib import Path

# Консоль Windows не кодирует «→»/«·»: переводим вывод в UTF-8.
for _stream in (sys.stdout, sys.stderr):
    try:
        _stream.reconfigure(encoding="utf-8", errors="replace")
    except (AttributeError, OSError):
        pass

ROOT = Path(__file__).resolve().parent.parent
OUT_PATH = ROOT / "assets" / "skins.json"

# ── Тирование по ролям (строгий порядок ID): (от, до, category, min_role) ────
TIERS: list[tuple[int, int, str, str]] = [
    (1, 1, "exclusive", "creator"),
    (2, 10, "swat", "admin"),
    (11, 25, "gov", "moder"),
    (26, 80, "gang", "vip"),
    (81, 350, "player", "player"),
]

CREATOR_MODEL = "a_m_m_agent_02"
SWAT_MODELS = [  # ID 2-10 (admin)
    "s_m_m_highsec_02", "s_m_y_xmech_01", "s_m_y_cop_01", "s_m_y_swb_01", "s_m_y_sheriff_01",
    "s_m_y_state_01", "s_m_y_ranger_01", "s_m_y_prisoner_01", "s_m_y_fibm_01",
]
GOV_MODELS = [  # ID 11-25 (moder)
    "s_m_m_security_01", "s_m_m_doc_01", "s_m_m_armoured_01", "s_m_m_cop_01",
    "s_m_m_prison_01", "s_m_m_strprof_01", "s_m_m_transit_01", "s_m_m_finance_01",
    "s_m_m_pilot_01", "s_m_m_strserv_01", "s_m_m_highsec_01", "s_m_m_lowsec_01",
    "s_m_m_sweatshop_01", "s_m_m_migrant_01", "s_m_m_mariachi_01",
]

GANG_MODELS = [  # ID 26-80 (vip) — 55 моделей
    "s_m_m_strdeal_01", "a_m_m_vagos_01", "a_m_m_dealer_01", "a_m_m_armenian_01",
    "a_b_m_man_01", "a_b_m_man_02", "a_m_y_blackops_01", "a_m_y_blackops_02",
    "s_m_y_blackops_01", "s_m_y_blackops_02", "s_m_y_ballas01", "s_m_y_gang_01",
    "a_m_y_famca_01", "a_m_y_famdnf_01", "a_m_y_ho_01", "a_m_y_juggalo_01",
    "a_m_y_lane_01", "a_m_y_latino_01", "a_m_y_ls_01", "a_m_y_methhead_01",
    "a_m_y_odjak_01", "a_m_y_stbla_01", "a_m_y_strvard_01", "a_m_y_prisblb_01",
    "a_m_k_boy_01", "a_m_y_copless_01", "s_m_m_strdeal_02", "a_m_m_poppy_01",
    "a_m_y_chip_01", "a_m_y_ktown_01", "a_m_y_korean_01", "a_m_y_jetset_01",
    "s_m_y_hipster_01", "a_m_y_hippy_01", "a_m_y_soucent_01", "a_m_y_vinewood_01",
    "a_m_y_beach_01", "a_m_y_beachtats_01", "a_m_y_basketball_01", "a_m_y_brifcase_01",
    "s_m_y_pilot_01", "s_m_y_security_01", "a_m_y_ballas_01", "a_m_y_problack_01",
    "a_m_y_prisblu_01", "a_m_y_genstreet_01", "a_m_y_grill_01", "a_m_y_gumbo_01",
    "s_m_m_southpark_01", "a_m_y_skater_01", "a_m_y_stbla_02", "a_m_y_tattoo_01",
    "a_m_y_hick_01", "a_m_y_motobike_01", "a_m_y_strcome_01",
]
PLAYER_MALE = [  # ID 81-350, нечётные — гражданские мужики
    "a_m_m_business_01", "a_m_m_fieldworker_01", "a_m_m_prolhost_01", "a_m_m_trucker_01",
    "a_m_m_hasjew_01", "a_m_m_socl_desert01", "a_m_m_strpreach_01", "a_m_m_soucent_01",
    "a_m_m_genfat_01", "a_m_m_strpreach_02", "a_m_m_citysociety_01", "a_m_m_behaviour_01",
    "a_m_m_blwdress_01", "a_m_m_dockworker_01", "a_m_m_prisguard_01", "a_m_m_mov_01",
    "a_m_m_farmer_01", "a_m_m_chicold_01", "a_m_m_eatsssa_01", "a_m_m_strperf_01",
    "a_m_m_jewelsec_01", "a_m_m_stewi_01", "a_m_m_skidrow_01", "a_m_m_trampbeac_01",
    "a_m_m_bouncer_01", "a_m_m_hillbilly_01", "a_m_m_videoeditor_01", "a_m_m_rurmeth_01",
    "a_m_m_agent_01", "a_m_m_copless_01", "a_m_m_gardener_01", "a_m_m_strvendor_01",
    "a_m_m_transit_01", "a_m_m_barman_01", "a_m_m_chef_01", "a_m_m_mma_01",
    "a_m_m_golfer_01", "a_m_m_glenstank_01", "a_m_m_hippie_01", "a_m_m_janitor_01",
    "a_m_m_photographe_01", "a_m_m_politics_01", "a_m_m_houseoffice_01", "a_m_m_software_01",
    "a_m_m_topless_01", "a_m_m_ciaagent_01", "a_m_m_fiboffice_01", "a_m_m_highsecurity_01",
    "a_m_m_armoured_01", "a_m_m_migrant_01", "a_m_m_convcctv_01", "a_m_m_ktown_01",
    "a_m_m_lathandy_01", "a_m_m_odjson_01", "a_m_m_cbus_01",
    "a_m_m_bikehire_01", "a_m_m_commutex_01", "a_m_m_wifes_01",
    "s_m_m_linecook", "s_m_m_pilot_01", "s_m_m_security_01", "s_m_m_strserv_01",
    "s_m_m_sweatshop_01", "s_m_m_finance_01", "s_m_m_highsec_01", "s_m_m_lowsec_01",
    "s_m_m_mariachi_01", "s_m_m_migrant_01", "s_m_m_southpark_01", "s_m_m_stockman_01",
    "s_m_m_bankman_01", "s_m_m_strout_01", "s_m_m_doc_01", "s_m_m_strdeal_01",
    "s_m_m_studio_01", "s_m_m_dock_01", "s_m_m_transit_01", "s_m_m_autoshop_01",
    "a_m_y_beachvesp_01", "a_m_y_beach_02", "a_m_y_beachtats_01", "a_m_y_basketball_02",
    "a_m_y_beach_03", "a_m_y_brifcase_02", "a_m_y_business_01", "a_m_y_business_02",
    "a_m_y_chin_01", "a_m_y_construction_01", "a_m_y_deniscool_01", "a_m_y_devin_01",
    "a_m_y_fixer_01", "a_m_y_hockey_01", "a_m_y_juggalo_02", "a_m_y_ktown_02",
    "a_m_y_military_01", "a_m_y_mma_01", "a_m_y_moor_01", "a_m_y_mountainer_01",
    "a_m_y_pillbox_01", "a_m_y_prisoner_01", "a_m_y_skidrow_01", "a_m_y_stwhi_01",
    "a_m_y_thread_01", "a_m_y_trevor_01", "a_m_y_trucker_02", "a_m_y_westy_01",
]
PLAYER_FEMALE = [  # ID 81-350, чётные — гражданки
    "a_f_y_beach_01", "a_f_y_business_01", "a_f_y_vinos_01", "a_f_y_tourist_01",
    "a_f_y_runner_01", "a_f_y_sweatshop_01", "a_f_y_top_01", "a_f_y_skater_01",
    "a_f_y_thief_01", "a_f_y_hooker_01", "a_f_y_prostit_01", "a_f_y_juggalo_01",
    "a_f_y_american_01", "a_f_y_hippie_01", "a_f_y_stripper_01", "a_f_y_shop_01",
    "a_f_y_fitness_01", "a_f_y_beachtats_01", "a_f_y_cityskater_01", "a_f_y_hiker_01",
    "a_f_y_basketball_01", "a_f_y_tramp_01", "a_f_y_tennis_01", "a_f_y_yoga_01",
    "a_f_y_movprem_01", "a_f_y_ranger_01", "a_f_y_messy_01", "a_f_y_elementary_01",
    "a_f_y_deaf_01", "a_f_y_lamales_01", "a_f_y_agent_01", "a_f_y_prolhost_01",
    "a_f_y_military_01", "a_f_y_police_01", "a_f_y_fiboffice_01", "a_f_y_ciaagent_01",
    "a_f_y_golfer_01", "a_f_y_highsecurity_01", "a_f_y_strperf_01",
    "a_f_y_beach_02", "a_f_y_business_02", "a_f_y_tourist_02", "a_f_y_sofia_01",
    "a_f_y_ktown_01", "a_f_y_chin_goon_01", "a_f_y_hipster_01", "a_f_y_grill_01",
    "a_f_y_strvend_01", "a_f_y_vinewood_01", "a_f_y_sexschool_01", "a_f_y_terrortourist_01",
    "s_f_y_runner_01", "s_f_y_mounter_01", "s_f_y_scaffold_01", "s_f_y_stripperlite_01",
    "s_f_y_stockings_01", "s_f_y_airhostess_01", "s_f_y_bar_01", "s_f_y_bartender_01",
    "s_f_y_beach_01", "s_f_y_beachvesp_01", "s_f_y_bodybuild_01", "s_f_y_coastguard_01",
    "s_f_y_cop_01", "s_f_y_factory_01", "s_f_y_fat_01", "s_f_y_hooker_02",
    "s_f_y_hooker_03", "s_f_y_juggler_01", "s_f_y_metalfarm_01", "s_f_y_movprem_01",
    "s_f_y_spy_01", "s_f_y_stewardess_01", "s_f_y_stripper_01", "s_f_y_stripper_pro",
    "s_f_y_sweatshop_01", "s_f_y_tools_01", "s_f_y_tramp_01", "s_f_y_maintenance_01",
    "s_f_y_shop_01", "s_f_y_security_01", "a_f_m_beachst_01", "a_f_m_business_01",
    "a_f_m_prolhost_01", "a_f_m_sweatsh_01", "a_f_m_trampbeac_01",
]

GROUP_TAGS_RU = {
    "exclusive": "Эксклюзив",
    "swat": "Спецназ",
    "gov": "Гос. структура",
    "gang": "Банды",
    "male": "Гражданские",
    "female": "Гражданки",
}
GROUP_TAGS_EN = {
    "exclusive": "Exclusive",
    "swat": "SWAT",
    "gov": "Government",
    "gang": "Gangs",
    "male": "Civilian",
    "female": "Civilians",
}


def build_catalog() -> list[dict]:
    """Собрать каталог 350 скинов: ID 1 / 2-10 / 11-25 / 26-80 / 81-350."""
    skins: list[dict] = []
    male_idx = female_idx = 0
    for lo, hi, category, min_role in TIERS:
        for sid in range(lo, hi + 1):
            pos = sid - lo + 1  # позиция внутри тира (1-based)
            group_tag_key = category  # для player переопределяется по полу
            if category == "exclusive":
                model, gender = CREATOR_MODEL, "male"
                name_ru, name_en = "Создатель", "Creator"
            elif category == "swat":
                model = SWAT_MODELS[(pos - 1) % len(SWAT_MODELS)]
                gender = "male"
                name_ru, name_en = f"Оперативник-{sid}", f"Officer {sid}"
            elif category == "gov":
                model = GOV_MODELS[(pos - 1) % len(GOV_MODELS)]
                gender = "male"
                name_ru, name_en = f"Чиновник-{sid}", f"Civil Servant {sid}"
            elif category == "gang":
                model = GANG_MODELS[(pos - 1) % len(GANG_MODELS)]
                gender = "male"
                name_ru, name_en = f"Бандит-{sid}", f"Gangster {sid}"
            else:  # player 81-350: нечётные ID — мужчины, чётные — женщины
                if sid % 2 == 1:
                    model = PLAYER_MALE[male_idx % len(PLAYER_MALE)]
                    male_idx += 1
                    gender = "male"
                    group_tag_key = "male"
                    name_ru, name_en = f"Гражданин-{sid}", f"Citizen {sid}"
                else:
                    model = PLAYER_FEMALE[female_idx % len(PLAYER_FEMALE)]
                    female_idx += 1
                    gender = "female"
                    group_tag_key = "female"
                    name_ru, name_en = f"Гражданка-{sid}", f"Citizen {sid}"
            skins.append({
                "id": str(sid),
                "name_ru": name_ru,
                "name_en": name_en,
                "model": model,
                # player-тир: category = gender (male/female) — значением SkinCategory
                # в C# (enum SkinCategory не содержит "player").
                "category": gender if category == "player" else category,
                "gender": gender,
                "min_role": min_role,
                "tags": [GROUP_TAGS_RU[group_tag_key], GROUP_TAGS_EN[group_tag_key],
                         gender.capitalize(), min_role],
            })
    return skins


def _check(catalog: list[dict]) -> None:
    """Инварианты нумерации/ролей (AssertionError → каталог невалиден)."""
    assert len(catalog) == 350, f"ожидалось 350 скинов, получено {len(catalog)}"
    ids = [int(s["id"]) for s in catalog]
    assert ids == list(range(1, 351)), "ID должны строго возрастать 1..350 без пропусков"
    by_id = {s["id"]: s for s in catalog}
    assert by_id["1"]["min_role"] == "creator" and by_id["1"]["category"] == "exclusive"
    for s in catalog:
        sid = int(s["id"])
        expected_role = ("creator" if sid == 1 else "admin" if sid <= 10 else
                         "moder" if sid <= 25 else "vip" if sid <= 80 else "player")
        assert s["min_role"] == expected_role, f"ID {sid}: min_role={s['min_role']}"
        assert s["model"], f"ID {sid}: пустая модель"
        assert s["tags"], f"ID {sid}: пустые теги"
    # Уникальность моделей внутри тира (пулы ровно по размеру тира).
    for cat in ("swat", "gov", "gang"):
        pool = {"swat": SWAT_MODELS, "gov": GOV_MODELS, "gang": GANG_MODELS}[cat]
        models = [s["model"] for s in catalog if s["category"] == cat]
        assert len(set(models)) == len(models), f"{cat}: дубли моделей"
        assert len(models) == len(pool), f"{cat}: {len(models)} != пул {len(pool)}"


def main() -> int:
    ap = argparse.ArgumentParser(description="Генератор assets/skins.json (350 скинов).")
    ap.add_argument("--check", action="store_true",
                    help="не писать файл; проверить существующий assets/skins.json")
    ap.add_argument("--out", type=Path, default=OUT_PATH)
    args = ap.parse_args()

    expected = build_catalog()
    _check(expected)

    if args.check:
        data = json.loads(args.out.read_text(encoding="utf-8"))
        catalog = data["skins"] if isinstance(data, dict) else data
        # Сверяем состав/порядок ID и модели; теги мог обновить VLM-скрипт.
        assert len(catalog) == len(expected) == 350
        for got, exp in zip(catalog, expected):
            assert got["id"] == exp["id"] and got["model"] == exp["model"], \
                f"расхождение на ID {got['id']}"
        print("[check] assets/skins.json соответствует схеме 1/2-10/11-25/26-80/81-350 (350 скинов)")
        return 0

    args.out.parent.mkdir(parents=True, exist_ok=True)
    args.out.write_text(
        json.dumps({"catalog_version": 2, "skins": expected}, ensure_ascii=False, indent=1) + "\n",
        encoding="utf-8",
    )
    print(f"[gen] {args.out.relative_to(ROOT)}: {len(expected)} скинов "
          f"(1=creator, 2-10=admin, 11-25=moder, 26-80=vip, 81-350=player)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
