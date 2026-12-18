using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace LeonidaNet.Core.Downloading;

/// <summary>
/// VPS-зеркало недоступно (сети нет, 404/5xx, битый manifest.json/SHA256SUMS.txt).
/// Вызывающий код обязан откатиться на резервный источник (GitHub Releases).
/// </summary>
public sealed class MirrorUnavailableException : DownloadException
{
    public MirrorUnavailableException(string message) : base(message)
    {
    }

    public MirrorUnavailableException(string message, Exception inner) : base(message, inner)
    {
    }
}

/// <summary>
/// manifest.json VPS-зеркала (http://82.24.145.109:8088/manifest.json): версия раздачи
/// и счётчик файлов. Парсится мягко: нераспознанные поля игнорируются, пустые значения —
/// «зеркало без версии» (маркер установки в этом случае не пишется).
/// </summary>
public sealed class MirrorManifest
{
    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;

    [JsonPropertyName("build_tag")]
    public string BuildTag { get; set; } = string.Empty;

    [JsonPropertyName("file_count")]
    public int FileCount { get; set; }

    [JsonPropertyName("generated")]
    public string Generated { get; set; } = string.Empty;

    /// <summary>Версия раздачи: 'version', иначе 'build_tag', иначе null (пустая строка → null).</summary>
    public string? EffectiveVersion
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Version))
                return Version.Trim();
            if (!string.IsNullOrWhiteSpace(BuildTag))
                return BuildTag.Trim();
            return null;
        }
    }
}

/// <summary>
/// Запись files/SHA256SUMS.txt зеркала: SHA-256 + ОТНОСИТЕЛЬНЫЙ путь (в отличие от
/// <see cref="Sha256Sums"/>, срезающего путь до имени файла — здесь путь нужен,
/// чтобы разложить файлы сразу в корень игры или '_LeonidaNet\').
/// </summary>
/// <param name="Sha256">Хеш в нижнем регистре (64 hex-символа).</param>
/// <param name="RelativePath">Путь с '/'-разделителями относительно корня раздачи (без leading '/').</param>
public readonly record struct MirrorFileEntry(string Sha256, string RelativePath);

/// <summary>Итог пофайловой синхронизации с зеркалом (для статуса и тестов).</summary>
/// <param name="TotalFiles">Записей в SHA256SUMS.txt.</param>
/// <param name="Downloaded">Скачано файлов (отсутствовали или хеш не совпал).</param>
/// <param name="Skipped">Пропущено (хеш совпал / protect-лист / небезопасный путь / хеш не зафиксирован).</param>
/// <param name="DownloadedBytes">Всего получено байт по всем файлам.</param>
public sealed record MirrorSyncReport(int TotalFiles, int Downloaded, int Skipped, long DownloadedBytes);

/// <summary>
/// Пофайловый клиент VPS-зеркала сборок/компонентов/мода (Часть 2 из 3):
/// сначала 'manifest.json' и 'files/SHA256SUMS.txt' по http://82.24.145.109:8088/,
/// затем сверка SHA-256 локальных файлов и поштучная докачка ТОЛЬКО недостающих
/// или изменённых — сразу в корень игры / '_LeonidaNet\' без промежуточного .zip
/// и распаковки. Любая недоступность зеркала — <see cref="MirrorUnavailableException"/>,
/// после чего вызывающий код откатывается на GitHub Releases (резерв).
///
/// Схема зеркальной раздачи:
///   http://82.24.145.109:8088/manifest.json          — версия раздачи;
///   http://82.24.145.109:8088/files/SHA256SUMS.txt   — 'HASH  путь/относительно/корня';
///   http://82.24.145.109:8088/files/&lt;путь&gt;           — сам файл.
/// </summary>
public sealed class VpsMirrorClient
{
    /// <summary>Базовый адрес нашего VPS-зеркала (Часть 2 из 3; http разрешён только для него).</summary>
    public const string DefaultBaseUrl = "http://82.24.145.109:8088";

    public const string ManifestRelativePath = "manifest.json";
    public const string SumsRelativePath = "files/SHA256SUMS.txt";

    /// <summary>Формат строки SHA256SUMS.txt: 64 hex + пробел/табуляция + опциональный '*' + путь.</summary>
    private static readonly Regex LineRegex = new(
        @"^([0-9a-fA-F]{64})[ \t]+(?:\*)?([^\r\n]+?)[ \t]*$",
        RegexOptions.Compiled);

    private readonly HttpClient _http;
    private readonly string _baseUrl;

    public VpsMirrorClient(HttpClient http, string? baseUrl = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _baseUrl = (string.IsNullOrWhiteSpace(baseUrl) ? DefaultBaseUrl : baseUrl).Trim().TrimEnd('/');
        if (!Uri.TryCreate(_baseUrl, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException(
                $"baseUrl зеркала должен быть абсолютным http/https-адресом, получено '{baseUrl}'.", nameof(baseUrl));
        }
    }

    /// <summary>Текущий базовый адрес зеркала (без завершающего '/').</summary>
    public string BaseUrl => _baseUrl;

    /// <summary>
    /// Скачать и разобрать 'manifest.json' зеркала.
    /// Любая недоступность/битый формат → <see cref="MirrorUnavailableException"/> (откат на GitHub).
    /// </summary>
    public async Task<MirrorManifest> FetchManifestAsync(CancellationToken ct = default)
    {
        string json = await GetStringAsync(BuildUrl(ManifestRelativePath), ct).ConfigureAwait(false);

        MirrorManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<MirrorManifest>(json);
        }
        catch (JsonException)
        {
            manifest = null;
        }

        if (manifest is null)
            throw new MirrorUnavailableException(
                $"зеркало VPS '{_baseUrl}': manifest.json unexpected формата или пуст.");
        return manifest;
    }

    /// <summary>
    /// Скачать и разобрать 'files/SHA256SUMS.txt' зеркала (пути сохраняются целиком).
    /// Недоступность → <see cref="MirrorUnavailableException"/>.
    /// </summary>
    public async Task<IReadOnlyList<MirrorFileEntry>> FetchFileListAsync(CancellationToken ct = default)
    {
        string text = await GetStringAsync(BuildUrl(SumsRelativePath), ct).ConfigureAwait(false);
        return ParseSums(text);
    }

    /// <summary>
    /// Пофайловая синхронизация раздачи зеркала в <paramref name="targetRoot"/> (корень игры):
    /// для каждой записи SHA256SUMS.txt локальный хеш сверяется с эталонным, и только
    /// недостающий/изменённый файл докачивается напрямую (temp-файл → сверка → атомарный перенос;
    /// при несовпадении хеша целевой файл НЕ трогается — карантин, как в BuildDownloader).
    /// </summary>
    /// <param name="targetRoot">Корень раскладки (папка игры; пути зеркала ложатся в корень или '_LeonidaNet\').</param>
    /// <param name="shouldSkip">
    /// Protect-лист вызывающего кода (например, данные игрока вне '_LeonidaNet\'):
    /// true — запись пропускается и НЕ перезаписывается содержимым зеркала.
    /// </param>
    /// <param name="progress">Прогресс каждого файла (байты + общий размер) — единая полоса лаунчера.</param>
    public async Task<MirrorSyncReport> SyncAsync(
        string targetRoot,
        Func<string, bool>? shouldSkip = null,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetRoot);

        IReadOnlyList<MirrorFileEntry> entries = await FetchFileListAsync(ct).ConfigureAwait(false);
        Directory.CreateDirectory(targetRoot);

        var downloader = new BuildDownloader(_http);
        var accumulating = new AccumulatingProgress(progress);
        int downloaded = 0;
        int skipped = 0;

        foreach (MirrorFileEntry entry in entries)
        {
            ct.ThrowIfCancellationRequested();

            // Небезопасный путь (traversal / rooted) — запись пропускаем (Zip Slip guard).
            if (!TryResolveInside(targetRoot, entry.RelativePath, out string target))
            {
                skipped++;
                continue;
            }

            // Protect-лист игрока: сейвы/конфиги/маркеры никогда не перезаписываем зеркалом.
            if (shouldSkip?.Invoke(entry.RelativePath) is true)
            {
                skipped++;
                continue;
            }

            // Хеш не зафиксирован — запись недоверенная, целевой файл не перезаписываем.
            if (!BuildDownloader.IsSha256Pinned(entry.Sha256))
            {
                skipped++;
                continue;
            }

            // Локальный файл уже идентичен эталону — не докачиваем (пофайловая экономия трафика).
            if (File.Exists(target)
                && string.Equals(
                    BuildDownloader.ComputeSha256(target),
                    entry.Sha256,
                    StringComparison.OrdinalIgnoreCase))
            {
                skipped++;
                continue;
            }

            string url = BuildUrl("files/" + entry.RelativePath);
            if (!IsAllowedUrl(url))
                throw new MirrorUnavailableException(
                    $"ссылка '{url}' вне настроенного базового адреса зеркала '{_baseUrl}'.");

            accumulating.ResetFile();
            var asset = new GitHubAsset { Name = entry.RelativePath, BrowserDownloadUrl = url };
            // DownloadAsync: temp-файл + SHA-256 сверка + атомарный перенос; http разрешён
            // только потому, что URL гарантированно собран из базового адреса нашего зеркала.
            await downloader
                .DownloadAsync(asset, target, entry.Sha256, accumulating, ct, allowHttp: true)
                .ConfigureAwait(false);
            downloaded++;
        }

        return new MirrorSyncReport(entries.Count, downloaded, skipped, accumulating.TotalBytes);
    }

    /// <summary>
    /// Разбор SHA256SUMS.txt с СОХРАНЕНИЕМ относительного пути (в отличие от Sha256Sums.Parse,
    /// режущего путь до имени файла). Мусорные строки пропускаются (lenient); записи с
    /// '..'-сегментами и абсолютными путями отбрасываются при резолве (TryResolveInside).
    /// </summary>
    public static IReadOnlyList<MirrorFileEntry> ParseSums(string content)
    {
        ArgumentNullException.ThrowIfNull(content);

        var result = new List<MirrorFileEntry>();
        foreach (string raw in content.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (line.Length == 0)
                continue;

            Match match = LineRegex.Match(line);
            if (!match.Success)
                continue; // мусорная строка — пропускаем

            // Нормализация разделителей: зеркало отдаёт пути с '/', локальные Accept('\'').
            string path = match.Groups[2].Value.Trim().Replace('\\', '/');
            if (path.Length == 0)
                continue;

            result.Add(new MirrorFileEntry(match.Groups[1].Value.ToLowerInvariant(), path.TrimStart('/')));
        }
        return result;
    }

    /// <summary>
    /// True, если URL разрешён к скачиванию: https — всегда; http — ТОЛЬКО по базовому
    /// адресу нашего зеркала (настраиваемый VPS); остальной http по-прежнему запрещён.
    /// </summary>
    private bool IsAllowedUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;
        if (uri.Scheme == Uri.UriSchemeHttps)
            return true;
        return uri.Scheme == Uri.UriSchemeHttp
            && url.StartsWith(_baseUrl, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>URL раздачи: базовый адрес зеркала + относительный путь (сегменты экранируются).</summary>
    private string BuildUrl(string relativePath)
    {
        string normalized = relativePath.Replace('\\', '/').TrimStart('/');
        string escaped = string.Join('/', normalized.Split('/').Select(Uri.EscapeDataString));
        return $"{_baseUrl}/{escaped}";
    }

    /// <summary>Целевой путь строго внутри корня (Zip Slip guard): '..' и абсолютные пути отбрасываются.</summary>
    private static bool TryResolveInside(string root, string relativePath, out string target)
    {
        target = string.Empty;
        if (string.IsNullOrWhiteSpace(relativePath))
            return false;

        string normalized = relativePath.Replace('\\', '/').TrimStart('/');
        if (Path.IsPathRooted(normalized))
            return false;

        string[] segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || segments.Any(s => s == ".."))
            return false;

        string fullRoot = Path.GetFullPath(root);
        string combined = Path.GetFullPath(Path.Combine([fullRoot, .. segments]));
        if (!SafeArchive.IsInside(fullRoot, combined))
            return false;

        target = combined;
        return true;
    }

    private async Task<string> GetStringAsync(string url, CancellationToken ct)
    {
        using var response = await SendAsync(url, ct).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
            throw new MirrorUnavailableException(
                $"зеркало VPS '{url}': HTTP {(int)response.StatusCode}.");

        try
        {
            return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch (HttpRequestException e)
        {
            throw new MirrorUnavailableException($"зеркало VPS '{url}': сбой чтения тела ответа. {e.Message}", e);
        }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new MirrorUnavailableException($"зеркало VPS '{url}': таймаут чтения ответа.", e);
        }
    }

    private async Task<HttpResponseMessage> SendAsync(string url, CancellationToken ct)
    {
        try
        {
            return await _http
                .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
        }
        catch (HttpRequestException e)
        {
            throw new MirrorUnavailableException($"зеркало VPS недоступно ({url}): {e.Message}", e);
        }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new MirrorUnavailableException($"таймаут запроса к зеркалу VPS ({url}).", e);
        }
    }

    /// <summary>
    /// Прогресс, накопливающий байты всех файлов сессии (для отчёта) и транслирующий
    /// пофайловые события во внешнюю полосу прогресса лаунчера.
    /// </summary>
    private sealed class AccumulatingProgress : IProgress<DownloadProgress>
    {
        private readonly IProgress<DownloadProgress>? _outer;
        private long _lastDoneForFile;

        public AccumulatingProgress(IProgress<DownloadProgress>? outer) => _outer = outer;

        public long TotalBytes { get; private set; }

        /// <summary>Сброс перед следующим файлом (DoneBytes в новом файле — снова от 0).</summary>
        public void ResetFile() => _lastDoneForFile = 0;

        public void Report(DownloadProgress value)
        {
            long delta = value.DoneBytes - _lastDoneForFile;
            if (delta > 0)
                TotalBytes += delta;
            _lastDoneForFile = value.DoneBytes;
            _outer?.Report(value);
        }
    }
}