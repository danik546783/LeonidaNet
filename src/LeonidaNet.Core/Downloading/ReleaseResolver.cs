using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LeonidaNet.Core.Downloading;

/// <summary>
/// Резолвер сборок через GitHub Releases API (ROADMAP §0 п.3):
/// сначала 'releases/latest'; при 404 — fallback 'releases?per_page=20' с фильтром стабильных
/// (API отдаёт список в порядке создания — первый стабильный и есть самый свежий).
/// </summary>
public sealed class ReleaseResolver
{
    /// <summary>Базовый URL GitHub API (можно переопределить в тестах/enterprise-инсталляциях).</summary>
    public const string DefaultApiBaseUrl = "https://api.github.com";

    /// <summary>Формат GitHub-репозитория 'owner/name' (тот же, что в ManifestParser).</summary>
    private static readonly Regex RepoRegex = new(
        @"^[A-Za-z0-9][A-Za-z0-9_.\-]*/[A-Za-z0-9][A-Za-z0-9_.\-]*$",
        RegexOptions.Compiled);

    private readonly HttpClient _http;
    private readonly string _apiBaseUrl;

    public ReleaseResolver(HttpClient http, string? apiBaseUrl = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _apiBaseUrl = (string.IsNullOrWhiteSpace(apiBaseUrl) ? DefaultApiBaseUrl : apiBaseUrl).TrimEnd('/');
    }

    /// <summary>Последний стабильный релиз репозитория 'owner/name'.</summary>
    public async Task<GitHubRelease> ResolveLatestAsync(string repo, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repo);
        if (!RepoRegex.IsMatch(repo))
            throw new ArgumentException($"repo должен быть в формате 'owner/name', получено '{repo}'.", nameof(repo));

        using var latestResponse = await SendAsync($"{_apiBaseUrl}/repos/{repo}/releases/latest", ct)
            .ConfigureAwait(false);

        if (latestResponse.StatusCode == HttpStatusCode.NotFound)
            return await ResolveFromListAsync(repo, ct).ConfigureAwait(false);

        EnsureSuccess(latestResponse, repo);

        var latestJson = await latestResponse.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        GitHubRelease release;
        try
        {
            release = GitHubRelease.Parse(latestJson);
        }
        catch (FormatException e)
        {
            throw new DownloadException($"GitHub API для '{repo}' вернул JSON unexpected формата.", e);
        }

        if (release.Draft || release.PreRelease)
            throw new DownloadException(
                $"репозиторий '{repo}': 'releases/latest' вернул draft/prerelease '{release.TagName}' — неожиданное поведение API.");
        return release;
    }

    /// <summary>Последний стабильный релиз + выбранный из него asset (точное имя или glob-паттерн).</summary>
    public async Task<(GitHubRelease Release, GitHubAsset Asset)> ResolveAssetAsync(
        string repo, string nameOrPattern, CancellationToken ct = default, string? tag = null)
    {
        var release = string.IsNullOrWhiteSpace(tag)
            ? await ResolveLatestAsync(repo, ct).ConfigureAwait(false)
            : await ResolveByTagAsync(repo, tag!.Trim(), ct).ConfigureAwait(false);
        var asset = AssetPicker.Pick(release.Assets, nameOrPattern, repo);
        return (release, asset);
    }

    /// <summary>
    /// Список релизов репозитория (для автообновляемого списка версий): API отдаёт их
    /// от новых к старым; отбрасываются draft и версии сборки НИЖЕ 0.70 (Часть 2 из 3:
    /// см. BuildVersionFilter — оставляем 0.70 как базовую стабильную и новее);
    /// prerelease разрешены (многие старые версии сборки помечены как Pre-release
    /// и обязаны попадать в список версий, если они >= 0.70).
    /// По умолчанию — 30 последних (per_page=30), чтобы в выпадающем списке было
    /// абсолютно все актуальные релизы без потерь.
    /// </summary>
    public async Task<List<GitHubRelease>> FetchReleaseListAsync(
        string repo, int perPage = 30, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repo);
        if (!RepoRegex.IsMatch(repo))
            throw new ArgumentException($"repo должен быть в формате 'owner/name', получено '{repo}'.", nameof(repo));
        if (perPage <= 0 || perPage > 100)
            throw new ArgumentOutOfRangeException(nameof(perPage), "perPage должен быть в диапазоне 1–100.");

        using var response = await SendAsync($"{_apiBaseUrl}/repos/{repo}/releases?per_page={perPage}", ct)
            .ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new DownloadException(
                $"репозиторий '{repo}' не найден (404): он приватный, удалён или в нём ещё нет релизов.");
        EnsureSuccess(response, repo);

        var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        List<GitHubRelease>? releases;
        try
        {
            releases = JsonSerializer.Deserialize<List<GitHubRelease>>(json);
        }
        catch (JsonException e)
        {
            throw new DownloadException($"GitHub API для '{repo}' вернул JSON unexpected формата.", e);
        }

        if (releases is null)
            throw new DownloadException($"GitHub API для '{repo}' вернул unexpected JSON (null).");

        releases.ForEach(r => r.Assets ??= []);
        return releases.Where(r => !r.Draft && BuildVersionFilter.IsSupported(r.TagName)).ToList();
    }

    /// <summary>
    /// Конкретный релиз по тегу ('releases/tags/<tag>') — для скачивания зафиксированной
    /// игроком старой версии. 404 → поиск по списку релизов (per_page=100).
    /// </summary>
    private async Task<GitHubRelease> ResolveByTagAsync(string repo, string tag, CancellationToken ct)
    {
        using var response = await SendAsync(
            $"{_apiBaseUrl}/repos/{repo}/releases/tags/{Uri.EscapeDataString(tag)}", ct)
            .ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            // Fallback: тег мог выпасть из первой страницы списка — ищем по всем 100 последним.
            var all = await FetchReleaseListAsync(repo, 100, ct).ConfigureAwait(false);
            GitHubRelease? match = all.FirstOrDefault(r =>
                string.Equals(r.TagName, tag, StringComparison.OrdinalIgnoreCase));
            if (match is null)
                throw new DownloadException(
                    $"версия '{tag}' не найдена у '{repo}': релиз удалён из GitHub и отсутствует в локальной истории.");
            return match;
        }

        EnsureSuccess(response, repo);

        var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        try
        {
            var release = GitHubRelease.Parse(json);
            release.Assets ??= [];
            return release;
        }
        catch (FormatException)
        {
            throw new DownloadException($"GitHub API для '{repo}' вернул JSON unexpected формата.");
        }
    }

    private async Task<GitHubRelease> ResolveFromListAsync(string repo, CancellationToken ct)
    {
        using var response = await SendAsync($"{_apiBaseUrl}/repos/{repo}/releases?per_page=20", ct)
            .ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new DownloadException(
                $"репозиторий '{repo}' не найден (404): он приватный, удалён или в нём ещё нет релизов.");
        EnsureSuccess(response, repo);

        var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        List<GitHubRelease>? releases;
        try
        {
            releases = JsonSerializer.Deserialize<List<GitHubRelease>>(json);
        }
        catch (JsonException e)
        {
            throw new DownloadException($"GitHub API для '{repo}' вернул JSON unexpected формата.", e);
        }

        if (releases is null || releases.Count == 0)
            throw new DownloadException($"у репозитория '{repo}' нет релизов.");

        releases.ForEach(r => r.Assets ??= []);
        var stable = releases.FirstOrDefault(r => !r.Draft && !r.PreRelease);
        if (stable is null)
            throw new DownloadException(
                $"у репозитория '{repo}' нет стабильных релизов (только draft/prerelease).");
        return stable;
    }

    private async Task<HttpResponseMessage> SendAsync(string url, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", "LeonidaNet-Launcher");
        request.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
        try
        {
            return await _http.SendAsync(request, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException e)
        {
            throw new DownloadException($"сетевая ошибка при запросе {url}: {e.Message}", e);
        }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new DownloadException($"таймаут запроса к {url}.", e);
        }
    }

    private static void EnsureSuccess(HttpResponseMessage response, string repo)
    {
        if (response.IsSuccessStatusCode)
            return;

        var hint = (int)response.StatusCode switch
        {
            403 => " — возможен лимит rate-limit GitHub API (60 запросов/час без токена)",
            _ => string.Empty,
        };
        throw new DownloadException($"GitHub API вернул HTTP {(int)response.StatusCode} для '{repo}'{hint}.");
    }
}