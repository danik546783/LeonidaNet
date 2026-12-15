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

    /// <summary>Встроенный каталог — совпадает со skins.json в assets (fallback при битом файле).</summary>
    public static IReadOnlyList<SkinCatalogEntry> DefaultCatalog { get; } = new List<SkinCatalogEntry>
    {
        // Гражданские скины (1–16): доступны всем игрокам
        new() { Id = "1",  NameRu = "Гражданка-1", NameEn = "Citizen 1", Category = SkinCategory.Female, MinRole = SkinRoles.Player, Model = "a_f_y_beach_01" },
        new() { Id = "2",  NameRu = "Гражданка-2", NameEn = "Citizen 2", Category = SkinCategory.Female, MinRole = SkinRoles.Player, Model = "a_f_y_beachtats_01" },
        new() { Id = "3",  NameRu = "Гражданин-1", NameEn = "Citizen 3", Category = SkinCategory.Male, MinRole = SkinRoles.Player, Model = "a_m_m_beach_01" },
        new() { Id = "4",  NameRu = "Гражданин-2", NameEn = "Citizen 4", Category = SkinCategory.Male, MinRole = SkinRoles.Player, Model = "a_m_m_armchair_01" },
        new() { Id = "5",  NameRu = "Уличный бизнесмен", NameEn = "Street businessman", Category = SkinCategory.Male, MinRole = SkinRoles.Player, Model = "a_m_m_business_01" },
        new() { Id = "6",  NameRu = "Офисный клерк", NameEn = "Office clerk", Category = SkinCategory.Male, MinRole = SkinRoles.Player, Model = "s_m_m_office_01" },
        new() { Id = "7",  NameRu = "Повар", NameEn = "Cook", Category = SkinCategory.Male, MinRole = SkinRoles.Player, Model = "s_m_m_linecook" },
        new() { Id = "8",  NameRu = "Автомастер", NameEn = "Mechanic", Category = SkinCategory.Male, MinRole = SkinRoles.Player, Model = "s_m_m_autoshop_01" },
        new() { Id = "9",  NameRu = "Промоутер", NameEn = "Promoter", Category = SkinCategory.Male, MinRole = SkinRoles.Player, Model = "s_m_m_prolhost_01" },
        new() { Id = "10", NameRu = "Деловая леди", NameEn = "Business lady", Category = SkinCategory.Female, MinRole = SkinRoles.Player, Model = "a_f_y_business_01" },
        new() { Id = "11", NameRu = "Туристка", NameEn = "Tourist", Category = SkinCategory.Female, MinRole = SkinRoles.Player, Model = "a_f_y_hiker_01" },
        new() { Id = "12", NameRu = "Студент-скейтер", NameEn = "Skater student", Category = SkinCategory.Male, MinRole = SkinRoles.Player, Model = "a_m_y_skater_01" },
        new() { Id = "13", NameRu = "Спортсмен", NameEn = "Athlete", Category = SkinCategory.Male, MinRole = SkinRoles.Player, Model = "a_m_y_golfer_01" },
        new() { Id = "14", NameRu = "Продавец", NameEn = "Shopkeeper", Category = SkinCategory.Male, MinRole = SkinRoles.Player, Model = "s_m_m_armenian_01" },
        new() { Id = "15", NameRu = "Бомж", NameEn = "Tramp", Category = SkinCategory.Male, MinRole = SkinRoles.Player, Model = "a_m_m_tramp_01" },
        new() { Id = "16", NameRu = "Охранник", NameEn = "Security guard", Category = SkinCategory.Male, MinRole = SkinRoles.Player, Model = "s_m_m_prolsec_02" },
        // VIP-скины (101–112): роль ≥ vip
        new() { Id = "101", NameRu = "Дон «Круговорота»", NameEn = "Don of the Circle", Category = SkinCategory.Gang, MinRole = SkinRoles.Vip, Model = "a_m_m_business_01" },
        new() { Id = "102", NameRu = "Консольере", NameEn = "Fixer", Category = SkinCategory.Gang, MinRole = SkinRoles.Vip, Model = "s_m_m_office_01" },
        new() { Id = "103", NameRu = "Телохранитель", NameEn = "Bodyguard", Category = SkinCategory.Gang, MinRole = SkinRoles.Vip, Model = "a_m_m_armchair_01" },
        new() { Id = "104", NameRu = "Водитель картеля", NameEn = "Cartel driver", Category = SkinCategory.Gang, MinRole = SkinRoles.Vip, Model = "a_m_m_beach_01" },
        new() { Id = "105", NameRu = "Барон портовый", NameEn = "Docks baron", Category = SkinCategory.Gang, MinRole = SkinRoles.Vip, Model = "s_m_m_prolhost_01" },
        new() { Id = "106", NameRu = "Криптомагнат", NameEn = "Crypto magnate", Category = SkinCategory.Female, MinRole = SkinRoles.Vip, Model = "a_f_y_business_01" },
        new() { Id = "107", NameRu = "Переговорщик", NameEn = "Negotiator", Category = SkinCategory.Gang, MinRole = SkinRoles.Vip, Model = "s_m_m_office_01" },
        new() { Id = "108", NameRu = "Ночной клерк", NameEn = "Night clerk", Category = SkinCategory.Gang, MinRole = SkinRoles.Vip, Model = "a_m_m_armchair_01" },
        new() { Id = "109", NameRu = "Старый клан", NameEn = "Old clan", Category = SkinCategory.Gang, MinRole = SkinRoles.Vip, Model = "s_m_m_autoshop_01" },
        new() { Id = "110", NameRu = "Мессир", NameEn = "Messer", Category = SkinCategory.Gang, MinRole = SkinRoles.Vip, Model = "a_m_m_business_01" },
        new() { Id = "111", NameRu = "Тень порта", NameEn = "Shadow of the docks", Category = SkinCategory.Female, MinRole = SkinRoles.Vip, Model = "a_f_y_metro_01" },
        new() { Id = "112", NameRu = "Легенда квартала", NameEn = "Legend of the quarter", Category = SkinCategory.Female, MinRole = SkinRoles.Vip, Model = "a_f_y_beachtats_01" },
        // Полицейские/гос (201–206): роль ≥ moder
        new() { Id = "201", NameRu = "Полицейский", NameEn = "Police officer", Category = SkinCategory.Gov, MinRole = SkinRoles.Moder, Model = "s_m_m_prolsec_01" },
        new() { Id = "202", NameRu = "Частный охранник", NameEn = "Private security", Category = SkinCategory.Gov, MinRole = SkinRoles.Moder, Model = "s_m_m_security_01" },
        new() { Id = "203", NameRu = "Инспектор", NameEn = "Inspector", Category = SkinCategory.Gov, MinRole = SkinRoles.Moder, Model = "s_m_m_cop_01" },
        new() { Id = "204", NameRu = "Агент федеральной службы", NameEn = "Federal agent", Category = SkinCategory.Gov, MinRole = SkinRoles.Admin, Model = "s_m_m_armoured_01" },
        new() { Id = "205", NameRu = "Кинолог", NameEn = "K-9 handler", Category = SkinCategory.Gov, MinRole = SkinRoles.Moder, Model = "s_m_m_k9_01" },
        new() { Id = "206", NameRu = "Полномочный агент", NameEn = "Special agent", Category = SkinCategory.Gov, MinRole = SkinRoles.Admin, Model = "s_m_m_fiboffice_01" },
        // SWAT/спецназ (301–306): роль ≥ admin
        new() { Id = "301", NameRu = "Штурмовик SWAT", NameEn = "SWAT operative", Category = SkinCategory.Swat, MinRole = SkinRoles.Admin, Model = "s_m_y_swat_01" },
        new() { Id = "302", NameRu = "Спецназовец", NameEn = "Task force", Category = SkinCategory.Swat, MinRole = SkinRoles.Admin, Model = "s_m_y_blackops_01" },
        new() { Id = "303", NameRu = "Снайпер", NameEn = "Sniper", Category = SkinCategory.Swat, MinRole = SkinRoles.Admin, Model = "s_m_y_blackops_02" },
        new() { Id = "304", NameRu = "Диверсант", NameEn = "Demolition", Category = SkinCategory.Swat, MinRole = SkinRoles.Admin, Model = "s_m_y_armychief_01" },
        new() { Id = "305", NameRu = "Командир SWAT", NameEn = "SWAT commander", Category = SkinCategory.Swat, MinRole = SkinRoles.Admin, Model = "s_m_y_swat_02" },
        new() { Id = "306", NameRu = "Агент IAA", NameEn = "IAA agent", Category = SkinCategory.Swat, MinRole = SkinRoles.Creator, Model = "s_m_y_agent_01" },
        // Эксклюзив (401–408): только creator
        new() { Id = "401", NameRu = "Эксклюзив «Ночной Майами»", NameEn = "Exclusive 'Night Miami'", Category = SkinCategory.Exclusive, MinRole = SkinRoles.Creator, Model = "a_f_y_beach_01" },
        new() { Id = "402", NameRu = "Эксклюзив «Рубин»", NameEn = "Exclusive 'Ruby'", Category = SkinCategory.Exclusive, MinRole = SkinRoles.Creator, Model = "a_f_y_business_02" },
        new() { Id = "403", NameRu = "Эксклюзив «Закат»", NameEn = "Exclusive 'Sunset'", Category = SkinCategory.Exclusive, MinRole = SkinRoles.Creator, Model = "a_m_beach_01" },
        new() { Id = "404", NameRu = "Эксклюзив «Неон»", NameEn = "Exclusive 'Neon'", Category = SkinCategory.Exclusive, MinRole = SkinRoles.Creator, Model = "a_f_y_thrift_01" },
        new() { Id = "405", NameRu = "Эксклюзив «Волна»", NameEn = "Exclusive 'Wave'", Category = SkinCategory.Exclusive, MinRole = SkinRoles.Creator, Model = "a_f_y_vinewood_03" },
        new() { Id = "406", NameRu = "Эксклюзив «Пальмы»", NameEn = "Exclusive 'Palm'", Category = SkinCategory.Exclusive, MinRole = SkinRoles.Creator, Model = "a_m_y_beach_01" },
        new() { Id = "407", NameRu = "Эксклюзив «Легенда»", NameEn = "Exclusive 'Legend'", Category = SkinCategory.Exclusive, MinRole = SkinRoles.Creator, Model = "a_m_y_vinewood_01" },
        new() { Id = "408", NameRu = "Эксклюзив «Тень города»", NameEn = "Exclusive 'City Shadow'", Category = SkinCategory.Exclusive, MinRole = SkinRoles.Creator, Model = "a_m_y_skater_02" },
    };
}