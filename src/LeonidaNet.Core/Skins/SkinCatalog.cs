namespace LeonidaNet.Core.Skins;

using System.Text.Json;
using System.Text.Json.Serialization;

/// <summary>Категория скина в каталоге (чипы-фильтры в профиле).</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SkinCategory
{
    Male,
    Female,
    Gang,
    Gov,
    Swat,
    Exclusive,
}

/// <summary>Элемент каталога скинов из assets/skins.json.</summary>
public sealed class SkinCatalogEntry
{
    /// <summary>Стабильный id скина (строка — для prefs/сервера).</summary>
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("name_ru")]
    public string NameRu { get; set; } = "";

    [JsonPropertyName("name_en")]
    public string NameEn { get; set; } = "";

    /// <summary>Категория для фильтра: male/female/gang/gov/exclusive.</summary>
    [JsonPropertyName("category")]
    public SkinCategory Category { get; set; }

    /// <summary>Минимальная роль для выбора скина (player/vip/moder/admin/creator).</summary>
    [JsonPropertyName("min_role")]
    public string MinRole { get; set; } = SkinRoles.Player;

    /// <summary>Имя ped-модели (joaat считается аддоном LeonidaNet_Addon.dll при синхронизации §4).</summary>
    [JsonPropertyName("model")]
    public string Model { get; set; } = "";

    /// <summary>Пол пед-модели (male/female) — для фильтров галереи скинов.</summary>
    [JsonPropertyName("gender")]
    public string Gender { get; set; } = "";

    /// <summary>Теги скина для поиска/фильтров галереи (группа, пол, роль-тир + VLM-теги).</summary>
    [JsonPropertyName("tags")]
    public List<string> Tags { get; set; } = new();

    /// <summary>
    /// Путь к фото-превью персонажа относительно папки лаунчера (например
    /// "assets/skins_img/10.png"). Файл может отсутствовать на диске — UI покажет
    /// стилизованный силуэт; см. также <see cref="PreviewPath"/>.
    /// </summary>
    [JsonPropertyName("preview")]
    public string Preview { get; set; } = "";

    /// <summary>Итоговый путь к превью: явное поле preview из JSON или дефолт assets/skins_img/&lt;id&gt;.png.</summary>
    [JsonIgnore]
    public string PreviewPath =>
        !string.IsNullOrWhiteSpace(Preview) ? Preview.Trim() : $"assets/skins_img/{Id}.png";

    /// <summary>Локализованное имя под язык интерфейса.</summary>
    public string NameFor(Core.Localization.UiLanguage lang) =>
        lang == Core.Localization.UiLanguage.En && !string.IsNullOrWhiteSpace(NameEn) ? NameEn : NameRu;
}

/// <summary>Приоритет ролей: чем меньше число — тем доступнее роль.</summary>
public static class SkinCatalog
{
    private static readonly Dictionary<string, int> RoleOrder = new()
    {
        [SkinRoles.Player] = 0,
        [SkinRoles.Vip] = 1,
        [SkinRoles.Moder] = 2,
        [SkinRoles.Admin] = 3,
        [SkinRoles.Creator] = 4,
    };

    /// <summary>Загрузить каталог из skins.json; битый/отсутствующий файл → встроенный дефолт (лаунчер не падает).</summary>
    public static IReadOnlyList<SkinCatalogEntry> LoadFromFile(string path)
    {
        try
        {
            if (!File.Exists(path))
                return DefaultCatalog;
            return Parse(File.ReadAllText(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return DefaultCatalog;
        }
    }

    /// <summary>Разобрать JSON каталога (чистая функция — тестируется без диска).
    /// Принимает как обёртку {"skins":[...]}, так и голый массив.</summary>
    public static IReadOnlyList<SkinCatalogEntry> Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        List<SkinCatalogEntry>? list;
        string trimmed = json.TrimStart();
        if (trimmed.StartsWith('{'))
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("skins", out var arr)
                && arr.ValueKind == JsonValueKind.Array)
            {
                list = arr.Deserialize<List<SkinCatalogEntry>>(options);
            }
            else
            {
                list = null;
            }
        }
        else
        {
            list = JsonSerializer.Deserialize<List<SkinCatalogEntry>>(json, options);
        }
        return list is { Count: > 0 } ? list : DefaultCatalog;
    }

    /// <summary>Доступен ли скин роли (минимальная роль роли ≥ min_role скина).</summary>
    public static bool IsAvailableForRole(SkinCatalogEntry entry, string role)
    {
        ArgumentNullException.ThrowIfNull(entry);
        int roleRank = RoleOrder.TryGetValue(role, out int r) ? r : 0;
        int minRank = RoleOrder.TryGetValue(entry.MinRole, out int m) ? m : 0;
        return roleRank >= minRank;
    }

    /// <summary>Встроенный каталог (350 скинов) — зеркало assets/skins.json
    /// (генератор: tools/gen_skin_catalog.py). ID 1 — creator; 2-10 — admin; 11-25 — moder;
    /// 26-80 — vip; 81-350 — player (нечётные ID — мужчины, чётные — женщины).</summary>
    public static IReadOnlyList<SkinCatalogEntry> DefaultCatalog { get; } = BuildDefaultCatalog();

    private static List<string> Pool(string models) =>
        models.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    private static SkinCatalogEntry Make(int sid, string nameRu, string nameEn, SkinCategory category,
        string gender, string minRole, string model, string groupRu, string groupEn) => new()
    {
        Id = sid.ToString(),
        NameRu = nameRu,
        NameEn = nameEn,
        Category = category,
        Gender = gender,
        MinRole = minRole,
        Model = model,
        Tags = { groupRu, groupEn, gender == "female" ? "Female" : "Male", minRole },
    };

    private static List<SkinCatalogEntry> BuildDefaultCatalog()
    {
        var skins = new List<SkinCatalogEntry>(350);
        List<string> swat = Pool(SwatModels), gov = Pool(GovModels), gang = Pool(GangModels);
        List<string> males = Pool(PlayerMaleModels), females = Pool(PlayerFemaleModels);
        int maleIdx = 0, femaleIdx = 0;
        for (int sid = 1; sid <= 350; sid++)
        {
            if (sid == 1)
                skins.Add(Make(1, "Создатель", "Creator", SkinCategory.Exclusive, "male",
                    SkinRoles.Creator, CreatorModel, "Эксклюзив", "Exclusive"));
            else if (sid <= 10)
                skins.Add(Make(sid, $"Оперативник-{sid}", $"Officer {sid}", SkinCategory.Swat, "male",
                    SkinRoles.Admin, swat[(sid - 2) % swat.Count], "Спецназ", "SWAT"));
            else if (sid <= 25)
                skins.Add(Make(sid, $"Чиновник-{sid}", $"Civil Servant {sid}", SkinCategory.Gov, "male",
                    SkinRoles.Moder, gov[(sid - 11) % gov.Count], "Гос. структура", "Government"));
            else if (sid <= 80)
                skins.Add(Make(sid, $"Бандит-{sid}", $"Gangster {sid}", SkinCategory.Gang, "male",
                    SkinRoles.Vip, gang[(sid - 26) % gang.Count], "Банды", "Gangs"));
            else if (sid % 2 == 1)
                skins.Add(Make(sid, $"Гражданин-{sid}", $"Citizen {sid}", SkinCategory.Male, "male",
                    SkinRoles.Player, males[maleIdx++ % males.Count], "Гражданские", "Civilian"));
            else
                skins.Add(Make(sid, $"Гражданка-{sid}", $"Citizen {sid}", SkinCategory.Female, "female",
                    SkinRoles.Player, females[femaleIdx++ % females.Count], "Гражданки", "Civilians"));
        }
        return skins;
    }

    // ── Пулы ped-моделей: байт-в-байт как в tools/gen_skin_catalog.py ──
    private const string CreatorModel = "a_m_m_agent_02";
    private const string SwatModels = "s_m_m_highsec_02 s_m_y_xmech_01 s_m_y_cop_01 s_m_y_swb_01 s_m_y_sheriff_01 s_m_y_state_01 s_m_y_ranger_01 s_m_y_prisoner_01 s_m_y_fibm_01";
    private const string GovModels = "s_m_m_security_01 s_m_m_doc_01 s_m_m_armoured_01 s_m_m_cop_01 s_m_m_prison_01 s_m_m_strprof_01 s_m_m_transit_01 s_m_m_finance_01 s_m_m_pilot_01 s_m_m_strserv_01 s_m_m_highsec_01 s_m_m_lowsec_01 s_m_m_sweatshop_01 s_m_m_migrant_01 s_m_m_mariachi_01";
    private const string GangModels = "s_m_m_strdeal_01 a_m_m_vagos_01 a_m_m_dealer_01 a_m_m_armenian_01 a_b_m_man_01 a_b_m_man_02 a_m_y_blackops_01 a_m_y_blackops_02 s_m_y_blackops_01 s_m_y_blackops_02 s_m_y_ballas01 s_m_y_gang_01 a_m_y_famca_01 a_m_y_famdnf_01 a_m_y_ho_01 a_m_y_juggalo_01 a_m_y_lane_01 a_m_y_latino_01 a_m_y_ls_01 a_m_y_methhead_01 a_m_y_odjak_01 a_m_y_stbla_01 a_m_y_strvard_01 a_m_y_prisblb_01 a_m_k_boy_01 a_m_y_copless_01 s_m_m_strdeal_02 a_m_m_poppy_01 a_m_y_chip_01 a_m_y_ktown_01 a_m_y_korean_01 a_m_y_jetset_01 s_m_y_hipster_01 a_m_y_hippy_01 a_m_y_soucent_01 a_m_y_vinewood_01 a_m_y_beach_01 a_m_y_beachtats_01 a_m_y_basketball_01 a_m_y_brifcase_01 s_m_y_pilot_01 s_m_y_security_01 a_m_y_ballas_01 a_m_y_problack_01 a_m_y_prisblu_01 a_m_y_genstreet_01 a_m_y_grill_01 a_m_y_gumbo_01 s_m_m_southpark_01 a_m_y_skater_01 a_m_y_stbla_02 a_m_y_tattoo_01 a_m_y_hick_01 a_m_y_motobike_01 a_m_y_strcome_01";
    private const string PlayerMaleModels = "a_m_m_business_01 a_m_m_fieldworker_01 a_m_m_prolhost_01 a_m_m_trucker_01 a_m_m_hasjew_01 a_m_m_socl_desert01 a_m_m_strpreach_01 a_m_m_soucent_01 a_m_m_genfat_01 a_m_m_strpreach_02 a_m_m_citysociety_01 a_m_m_behaviour_01 a_m_m_blwdress_01 a_m_m_dockworker_01 a_m_m_prisguard_01 a_m_m_mov_01 a_m_m_farmer_01 a_m_m_chicold_01 a_m_m_eatsssa_01 a_m_m_strperf_01 a_m_m_jewelsec_01 a_m_m_stewi_01 a_m_m_skidrow_01 a_m_m_trampbeac_01 a_m_m_bouncer_01 a_m_m_hillbilly_01 a_m_m_videoeditor_01 a_m_m_rurmeth_01 a_m_m_agent_01 a_m_m_copless_01 a_m_m_gardener_01 a_m_m_strvendor_01 a_m_m_transit_01 a_m_m_barman_01 a_m_m_chef_01 a_m_m_mma_01 a_m_m_golfer_01 a_m_m_glenstank_01 a_m_m_hippie_01 a_m_m_janitor_01 a_m_m_photographe_01 a_m_m_politics_01 a_m_m_houseoffice_01 a_m_m_software_01 a_m_m_topless_01 a_m_m_ciaagent_01 a_m_m_fiboffice_01 a_m_m_highsecurity_01 a_m_m_armoured_01 a_m_m_migrant_01 a_m_m_convcctv_01 a_m_m_ktown_01 a_m_m_lathandy_01 a_m_m_odjson_01 a_m_m_cbus_01 a_m_m_bikehire_01 a_m_m_commutex_01 a_m_m_wifes_01 s_m_m_linecook s_m_m_pilot_01 s_m_m_security_01 s_m_m_strserv_01 s_m_m_sweatshop_01 s_m_m_finance_01 s_m_m_highsec_01 s_m_m_lowsec_01 s_m_m_mariachi_01 s_m_m_migrant_01 s_m_m_southpark_01 s_m_m_stockman_01 s_m_m_bankman_01 s_m_m_strout_01 s_m_m_doc_01 s_m_m_strdeal_01 s_m_m_studio_01 s_m_m_dock_01 s_m_m_transit_01 s_m_m_autoshop_01 a_m_y_beachvesp_01 a_m_y_beach_02 a_m_y_beachtats_01 a_m_y_basketball_02 a_m_y_beach_03 a_m_y_brifcase_02 a_m_y_business_01 a_m_y_business_02 a_m_y_chin_01 a_m_y_construction_01 a_m_y_deniscool_01 a_m_y_devin_01 a_m_y_fixer_01 a_m_y_hockey_01 a_m_y_juggalo_02 a_m_y_ktown_02 a_m_y_military_01 a_m_y_mma_01 a_m_y_moor_01 a_m_y_mountainer_01 a_m_y_pillbox_01 a_m_y_prisoner_01 a_m_y_skidrow_01 a_m_y_stwhi_01 a_m_y_thread_01 a_m_y_trevor_01 a_m_y_trucker_02 a_m_y_westy_01";
    private const string PlayerFemaleModels = "a_f_y_beach_01 a_f_y_business_01 a_f_y_vinos_01 a_f_y_tourist_01 a_f_y_runner_01 a_f_y_sweatshop_01 a_f_y_top_01 a_f_y_skater_01 a_f_y_thief_01 a_f_y_hooker_01 a_f_y_prostit_01 a_f_y_juggalo_01 a_f_y_american_01 a_f_y_hippie_01 a_f_y_stripper_01 a_f_y_shop_01 a_f_y_fitness_01 a_f_y_beachtats_01 a_f_y_cityskater_01 a_f_y_hiker_01 a_f_y_basketball_01 a_f_y_tramp_01 a_f_y_tennis_01 a_f_y_yoga_01 a_f_y_movprem_01 a_f_y_ranger_01 a_f_y_messy_01 a_f_y_elementary_01 a_f_y_deaf_01 a_f_y_lamales_01 a_f_y_agent_01 a_f_y_prolhost_01 a_f_y_military_01 a_f_y_police_01 a_f_y_fiboffice_01 a_f_y_ciaagent_01 a_f_y_golfer_01 a_f_y_highsecurity_01 a_f_y_strperf_01 a_f_y_beach_02 a_f_y_business_02 a_f_y_tourist_02 a_f_y_sofia_01 a_f_y_ktown_01 a_f_y_chin_goon_01 a_f_y_hipster_01 a_f_y_grill_01 a_f_y_strvend_01 a_f_y_vinewood_01 a_f_y_sexschool_01 a_f_y_terrortourist_01 s_f_y_runner_01 s_f_y_mounter_01 s_f_y_scaffold_01 s_f_y_stripperlite_01 s_f_y_stockings_01 s_f_y_airhostess_01 s_f_y_bar_01 s_f_y_bartender_01 s_f_y_beach_01 s_f_y_beachvesp_01 s_f_y_bodybuild_01 s_f_y_coastguard_01 s_f_y_cop_01 s_f_y_factory_01 s_f_y_fat_01 s_f_y_hooker_02 s_f_y_hooker_03 s_f_y_juggler_01 s_f_y_metalfarm_01 s_f_y_movprem_01 s_f_y_spy_01 s_f_y_stewardess_01 s_f_y_stripper_01 s_f_y_stripper_pro s_f_y_sweatshop_01 s_f_y_tools_01 s_f_y_tramp_01 s_f_y_maintenance_01 s_f_y_shop_01 s_f_y_security_01 a_f_m_beachst_01 a_f_m_business_01 a_f_m_prolhost_01 a_f_m_sweatsh_01 a_f_m_trampbeac_01";
}