using System.Text.Json.Serialization;

namespace LeonidaNet.Core.Manifest;

/// <summary>
/// Внешний manifest.json (ROADMAP.md §0, manifest_version 2) — единый реестр ссылок
/// на сборки: лаунчер, мод, раннеры (LarpCity/Vodka), аддон, чистый сейв, релеи.
/// Обновить сборку = отредактировать manifest, перекомпиляция лаунчера не нужна.
/// </summary>
public sealed class LauncherManifest
{
    /// <summary>Единственная поддерживаемая версия схемы манифеста.</summary>
    public const int SupportedVersion = 2;

    [JsonPropertyName("manifest_version")]
    public int ManifestVersion { get; set; }

    [JsonPropertyName("launcher")]
    public RepoRef Launcher { get; set; } = new();

    [JsonPropertyName("mod")]
    public RepoRef Mod { get; set; } = new();

    [JsonPropertyName("runners")]
    public List<RunnerRef> Runners { get; set; } = new();

    [JsonPropertyName("addon")]
    public RepoRef Addon { get; set; } = new();

    [JsonPropertyName("clean_save")]
    public RepoRef CleanSave { get; set; } = new();

    [JsonPropertyName("relays")]
    public List<RelayEndpoint> Relays { get; set; } = new();

    [JsonPropertyName("telegram_url")]
    public string TelegramUrl { get; set; } = "";

    [JsonPropertyName("donate_url")]
    public string DonateUrl { get; set; } = "";

    /// <summary>Мини-лента новостей (опционально — старые манифесты без news остаются валидными).</summary>
    [JsonPropertyName("news")]
    public List<NewsItem> News { get; set; } = new();
}

/// <summary>Новость для мини-ленты в карточке «Сервер и поддержка».</summary>
public sealed class NewsItem
{
    /// <summary>Дата публикации ('yyyy-MM-dd').</summary>
    [JsonPropertyName("date")]
    public string Date { get; set; } = "";

    [JsonPropertyName("title_ru")]
    public string TitleRu { get; set; } = "";

    [JsonPropertyName("title_en")]
    public string TitleEn { get; set; } = "";

    /// <summary>Ссылка на подробный пост (Telegram и т.п.).</summary>
    [JsonPropertyName("url")]
    public string Url { get; set; } = "";
}

/// <summary>Репозиторий GitHub + asset для скачивания (опциональный SHA-256).</summary>
public sealed class RepoRef
{
    [JsonPropertyName("repo")]
    public string Repo { get; set; } = "";

    [JsonPropertyName("asset")]
    public string? Asset { get; set; }

    [JsonPropertyName("asset_pattern")]
    public string? AssetPattern { get; set; }

    [JsonPropertyName("proxy")]
    public string? Proxy { get; set; }

    [JsonPropertyName("sha256")]
    public string? Sha256 { get; set; }

    /// <summary>
    /// True, если зафиксирован настоящий SHA-256 (64 hex-символа), а не плейсхолдер вида «&lt;фикс&gt;».
    /// </summary>
    [JsonIgnore]
    public bool IsSha256Pinned => Sha256 is { Length: 64 } hash && hash.All(IsHexChar);

    private static bool IsHexChar(char c) =>
        (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
}

/// <summary>Игровой раннер: LarpCity или Vodka (оба работают на AMD и NVIDIA) — ROADMAP §1.1, §3.1.</summary>
public sealed class RunnerRef
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("repo")]
    public string Repo { get; set; } = "";

    [JsonPropertyName("platforms")]
    public List<string> Platforms { get; set; } = new();

    /// <summary>Точное имя asset в релизе (опционально).</summary>
    [JsonPropertyName("asset")]
    public string? Asset { get; set; }

    /// <summary>Glob-паттерн asset в релизе (опционально, если asset несколько).</summary>
    [JsonPropertyName("asset_pattern")]
    public string? AssetPattern { get; set; }
}

/// <summary>Endpoint релея (host:port). Relay-пробы — read-only, пиры не регистрируем (AGENTS.md).</summary>
public sealed class RelayEndpoint
{
    [JsonPropertyName("host")]
    public string Host { get; set; } = "";

    [JsonPropertyName("port")]
    public int Port { get; set; }

    public override string ToString() => $"{Host}:{Port}";
}

/// <summary>Удобные селекторы поверх манифеста.</summary>
public static class LauncherManifestExtensions
{
    /// <summary>Первый раннер, поддерживающий платформу (регистронезависимо: 'nvidia'/'amd').</summary>
    public static RunnerRef? GetRunnerForPlatform(this LauncherManifest manifest, string platform)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (string.IsNullOrWhiteSpace(platform))
            return null;
        return manifest.Runners.FirstOrDefault(r =>
            r.Platforms.Any(p => string.Equals(p, platform, StringComparison.OrdinalIgnoreCase)));
    }
}