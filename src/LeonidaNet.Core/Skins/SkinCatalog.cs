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
        new() { Id = "1",  NameRu = "Гражданка-1", NameEn = "Citizen 1", Category = SkinCategory.Female, MinRole = SkinRoles.Player },
        new() { Id = "2",  NameRu = "Гражданка-2", NameEn = "Citizen 2", Category = SkinCategory.Female, MinRole = SkinRoles.Player },
        new() { Id = "3",  NameRu = "Гражданин-1", NameEn = "Citizen 3", Category = SkinCategory.Male,   MinRole = SkinRoles.Player },
        new() { Id = "4",  NameRu = "Гражданин-2", NameEn = "Citizen 4", Category = SkinCategory.Male,   MinRole = SkinRoles.Player },
        new() { Id = "10", NameRu = "Бандит-1",    NameEn = "Gangster 1", Category = SkinCategory.Gang,  MinRole = SkinRoles.Vip },
        new() { Id = "11", NameRu = "Бандит-2",    NameEn = "Gangster 2", Category = SkinCategory.Gang,  MinRole = SkinRoles.Vip },
        new() { Id = "20", NameRu = "Полиция",     NameEn = "Police",     Category = SkinCategory.Gov,   MinRole = SkinRoles.Moder },
        new() { Id = "21", NameRu = "ФБР",         NameEn = "FBI",        Category = SkinCategory.Gov,   MinRole = SkinRoles.Admin },
        new() { Id = "40", NameRu = "Эксклюзив «Ночной Майами»", NameEn = "Exclusive 'Night Miami'", Category = SkinCategory.Exclusive, MinRole = SkinRoles.Creator },
        new() { Id = "41", NameRu = "Эксклюзив «Закат»",        NameEn = "Exclusive 'Sunset'",        Category = SkinCategory.Exclusive, MinRole = SkinRoles.Creator },
    };
}