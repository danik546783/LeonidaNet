using System.Text.Json;
using System.Text.RegularExpressions;

namespace LeonidaNet.Core.Manifest;

/// <summary>
/// Парсер и валидатор внешнего manifest.json — единого реестра ссылок
/// на сборки (ROADMAP.md §0). Поддерживается manifest_version 2.
/// Все ошибки описания — <see cref="ManifestParseException"/> с RU-сообщением.
/// </summary>
public static class ManifestParser
{
    /// <summary>Формат GitHub-репозитория 'owner/name' (латиница, цифры, точка, дефис, подчёркивание).</summary>
    private static readonly Regex RepoRegex = new(
        @"^[A-Za-z0-9][A-Za-z0-9_.\-]*/[A-Za-z0-9][A-Za-z0-9_.\-]*$",
        RegexOptions.Compiled);

    private static readonly string[] KnownPlatforms = { "nvidia", "amd" };

    public static LauncherManifest Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);

        LauncherManifest manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<LauncherManifest>(json)
                ?? throw new ManifestParseException("manifest: пустой документ (null).");
        }
        catch (JsonException ex)
        {
            throw new ManifestParseException("manifest: неверный JSON — " + ex.Message, ex);
        }

        Validate(manifest);
        return manifest;
    }

    public static LauncherManifest ParseFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Parse(File.ReadAllText(path));
    }

    private static void Validate(LauncherManifest m)
    {
        if (m.ManifestVersion != LauncherManifest.SupportedVersion)
            throw new ManifestParseException(
                $"manifest_version должен быть {LauncherManifest.SupportedVersion}, получено {m.ManifestVersion}.");

        ValidateRepoRef(m.Launcher.Repo, "launcher");
        RequireText(m.Launcher.Asset, "launcher.asset");

        ValidateRepoRef(m.Mod.Repo, "mod");
        RequireText(m.Mod.AssetPattern, "mod.asset_pattern");

        if (m.Runners.Count == 0)
            throw new ManifestParseException("runners: требуется хотя бы один runner.");

        var seenRunnerIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < m.Runners.Count; i++)
        {
            var runner = m.Runners[i];
            if (string.IsNullOrWhiteSpace(runner.Id))
                throw new ManifestParseException($"runners[{i}].id пустой.");
            if (!seenRunnerIds.Add(runner.Id))
                throw new ManifestParseException($"runners[{i}].id дублируется: '{runner.Id}'.");

            ValidateRepoRef(runner.Repo, $"runners[{i}]");

            if (runner.Platforms.Count == 0)
                throw new ManifestParseException($"runners[{i}].platforms пуста.");

            for (var j = 0; j < runner.Platforms.Count; j++)
            {
                var platform = runner.Platforms[j]?.Trim().ToLowerInvariant();
                if (platform is null || !KnownPlatforms.Contains(platform))
                    throw new ManifestParseException(
                        $"runners[{i}].platforms[{j}]: неизвестная платформа '{runner.Platforms[j]}', допустимы: nvidia, amd.");
                runner.Platforms[j] = platform;
            }
        }

        ValidateRepoRef(m.Addon.Repo, "addon");
        RequireText(m.Addon.Asset, "addon.asset");

        ValidateRepoRef(m.CleanSave.Repo, "clean_save");
        RequireText(m.CleanSave.Asset, "clean_save.asset");
        // clean_save.sha256 может быть плейсхолдером «<фикс>» — это не ошибка:
        // IsSha256Pinned вернёт false, пока настоящий хеш не зафиксирован в manifest.

        if (m.Relays.Count == 0)
            throw new ManifestParseException("relays: требуется хотя бы один relay.");

        var seenEndpoints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < m.Relays.Count; i++)
        {
            var relay = m.Relays[i];
            if (string.IsNullOrWhiteSpace(relay.Host))
                throw new ManifestParseException($"relays[{i}].host пустой.");
            if (relay.Port is < 1 or > 65535)
                throw new ManifestParseException($"relays[{i}].port вне диапазона 1..65535: {relay.Port}.");
            if (!seenEndpoints.Add($"{relay.Host}:{relay.Port}"))
                throw new ManifestParseException($"relays[{i}]: дубликат endpoint '{relay.Host}:{relay.Port}'.");
        }

        ValidateHttpUrl(m.TelegramUrl, "telegram_url");
        ValidateHttpUrl(m.DonateUrl, "donate_url");
    }

    private static void ValidateRepoRef(string? repo, string path)
    {
        if (repo is null || !RepoRegex.IsMatch(repo))
            throw new ManifestParseException(
                $"{path}.repo должен быть в формате 'owner/name', получено '{repo}'.");
    }

    private static void RequireText(string? value, string path)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ManifestParseException($"{path} обязателен (пустая строка).");
    }

    private static void ValidateHttpUrl(string? url, string path)
    {
        if (!string.IsNullOrWhiteSpace(url)
            && Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            return;
        }

        throw new ManifestParseException($"{path} должен быть абсолютным http(s)-URL, получено '{url}'.");
    }
}