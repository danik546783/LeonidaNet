using System.Text.Json;
using System.Text.Json.Serialization;

namespace LeonidaNet.Core.Downloading;

/// <summary>
/// Сохраняемая запись версии сборки (versions_history.json): тег релиза + прямые ссылки
/// на assets. История никогда не теряется, даже если репозиторий почистят (старые теги
/// и ссылки остаются в локальном файле и доступны для скачивания).
/// </summary>
public sealed class VersionEntry
{
    [JsonPropertyName("tag")]
    public string TagName { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("prerelease")]
    public bool PreRelease { get; set; }

    [JsonPropertyName("assets")]
    public List<VersionAssetEntry> Assets { get; set; } = [];

    public static VersionEntry FromRelease(GitHubRelease release)
    {
        ArgumentNullException.ThrowIfNull(release);
        return new VersionEntry
        {
            TagName = release.TagName,
            Name = release.Name,
            PreRelease = release.PreRelease,
            Assets = release.Assets
                .Where(a => !string.IsNullOrWhiteSpace(a.BrowserDownloadUrl))
                .Select(a => new VersionAssetEntry { Name = a.Name, Url = a.BrowserDownloadUrl, Size = a.Size })
                .ToList(),
        };
    }

    /// <summary>Обратно в доменную модель — для передачи в AssetPicker/BuildDownloader.</summary>
    public GitHubRelease ToRelease() => new()
    {
        TagName = TagName,
        Name = Name,
        PreRelease = PreRelease,
        Assets = Assets.Select(a => new GitHubAsset
        {
            Name = a.Name,
            BrowserDownloadUrl = a.Url,
            Size = a.Size,
        }).ToList(),
    };
}

/// <summary>Asset в истории версий: имя + прямая ссылка скачивания (browser_download_url).</summary>
public sealed class VersionAssetEntry
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("url")]
    public string Url { get; set; } = string.Empty;

    [JsonPropertyName("size")]
    public long Size { get; set; }
}

/// <summary>
/// Хранилище истории версий сборок: %LOCALAPPDATA%\LeonidaNet\versions_history.json.
/// Слияние (Merge) — чистая функция: новые релизы GitHub + старая локальная история;
/// старые версии никогда не пропадают, дубликаты по тегу обновляются свежими данными.
/// </summary>
public sealed class VersionsHistoryStore
{
    public const string FileName = "versions_history.json";

    /// <summary>
    /// Стартовый список проверенных рабочих версий: даже при первом запуске (без сети и без
    /// локальной истории) игроку сразу есть несколько версий на выбор в выпадающем списке.
    /// </summary>
    public static IReadOnlyDictionary<string, string[]> BuiltInVersions { get; } =
        new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["larpcity"] = ["v1.3.1", "v1.3.0", "v1.2.4"],
            ["vodka"] = ["v0.7.1", "v0.5.5"],
        };

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _filePath;

    public VersionsHistoryStore(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        Directory.CreateDirectory(directory);
        _filePath = Path.Combine(directory, FileName);
    }

    /// <summary>Дефолтный каталог: %LOCALAPPDATA%\LeonidaNet (рядом с prefs.json).</summary>
    public static VersionsHistoryStore CreateDefault()
    {
        string baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new VersionsHistoryStore(Path.Combine(baseDir, "LeonidaNet"));
    }

    /// <summary>
    /// runnerId → список версий. Битый/отсутствующий файл → стартовый список BuiltInVersions.
    /// Встроенные дефолтные версии добавляются в конец истории (без дублей по тегу).
    /// </summary>
    public Dictionary<string, List<VersionEntry>> Load()
    {
        Dictionary<string, List<VersionEntry>> history;
        try
        {
            if (!File.Exists(_filePath))
                history = new(StringComparer.OrdinalIgnoreCase);
            else
                history = JsonSerializer.Deserialize<Dictionary<string, List<VersionEntry>>>(
                    File.ReadAllText(_filePath), ReadOptions) ?? new(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            history = new(StringComparer.OrdinalIgnoreCase); // битый файл — начинаем со стартового списка
        }

        ApplyBuiltInDefaults(history);
        return history;
    }

    /// <summary>Дописать встроенные проверенные версии в историю (регистронезависимый дедуп по тегу).</summary>
    private static void ApplyBuiltInDefaults(Dictionary<string, List<VersionEntry>> history)
    {
        ArgumentNullException.ThrowIfNull(history);
        foreach ((string runnerId, string[] tags) in BuiltInVersions)
        {
            if (!history.TryGetValue(runnerId, out List<VersionEntry>? entries))
            {
                entries = [];
                history[runnerId] = entries;
            }
            foreach (string tag in tags)
            {
                if (entries.Any(e => string.Equals(e.TagName, tag, StringComparison.OrdinalIgnoreCase)))
                    continue;
                entries.Add(new VersionEntry { TagName = tag, Name = tag });
            }
        }
    }

    public void Save(Dictionary<string, List<VersionEntry>> history)
    {
        ArgumentNullException.ThrowIfNull(history);
        File.WriteAllText(_filePath, JsonSerializer.Serialize(history, JsonOptions));
    }

    /// <summary>
    /// Слияние: свежие релизы GitHub (порядок API — от новых к старым) + локальная история.
    /// Draft-релизы и релизы с пустым тегом пропускаются; дедуп по тегу (регистронезависимо);
    /// порядок результата: сначала свежие (fetched), затем только-loкальные (stored) в их порядке.
    /// </summary>
    public static List<VersionEntry> Merge(IReadOnlyList<GitHubRelease> fetched, IReadOnlyList<VersionEntry>? stored)
    {
        ArgumentNullException.ThrowIfNull(fetched);

        var map = new Dictionary<string, VersionEntry>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();

        foreach (GitHubRelease release in fetched)
        {
            if (release.Draft || string.IsNullOrWhiteSpace(release.TagName))
                continue;
            if (map.ContainsKey(release.TagName))
                continue;
            map[release.TagName] = VersionEntry.FromRelease(release);
            order.Add(release.TagName);
        }

        if (stored is not null)
        {
            foreach (VersionEntry entry in stored)
            {
                if (string.IsNullOrWhiteSpace(entry.TagName) || map.ContainsKey(entry.TagName))
                    continue;
                map[entry.TagName] = entry;
                order.Add(entry.TagName);
            }
        }

        return order.Select(tag => map[tag]).ToList();
    }

    /// <summary>Самая свежая стабильная версия (Merge держит порядок «сначала свежие»).</summary>
    public static string? LatestStableTag(IReadOnlyList<VersionEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return entries.FirstOrDefault(e => !e.PreRelease && !string.IsNullOrWhiteSpace(e.TagName))?.TagName;
    }
}