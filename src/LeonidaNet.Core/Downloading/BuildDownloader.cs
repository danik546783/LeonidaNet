using System.Security.Cryptography;

namespace LeonidaNet.Core.Downloading;

/// <summary>
/// Прогресс одного скачивания: получено байтов и общий размер
/// (Content-Length ответа; null — сервер размер не сообщил).
/// Единая полоска прогресса лаунчера строится по этому событию.
/// </summary>
public readonly record struct DownloadProgress(long DoneBytes, long? TotalBytes);

/// <summary>
/// Скачивание asset'а сборки (ROADMAP §0 п.3): только HTTPS, во временный файл '.part-&lt;guid&gt;',
/// сверка SHA-256 (из manifest / SHA256SUMS.txt), затем атомарный перенос в целевой путь.
/// При любой ошибке временный файл удаляется — «сборка не установлена» (карантин, ROADMAP §3.4).
/// </summary>
public sealed class BuildDownloader
{
    private const int BufferSize = 81920;

    private readonly HttpClient _http;

    public BuildDownloader(HttpClient http)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
    }

    /// <summary>
    /// Скачивает asset в destinationPath и возвращает итоговый путь.
    /// Прогресс — развёрнутый (получено байтов + общий размер из Content-Length):
    /// по нему строится единственная полоска прогресса лаунчера («⬇ Скачать» и
    /// «▶ ИГРАТЬ В 1 КЛИК» — сборка и runtime-компоненты одинаково).
    /// </summary>
    /// <param name="asset">Asset релиза GitHub (browser_download_url — только HTTPS).</param>
    /// <param name="destinationPath">Целевой файл (директория создаётся при необходимости).</param>
    /// <param name="expectedSha256">
    /// Ожидаемый SHA-256. Плейсхолдеры (не 64 hex-символа, например «&lt;фикс&gt;») и null —
    /// сверка пропускается (семантика RepoRef.IsSha256Pinned).
    /// </param>
    /// <param name="progress">Прогресс: байты + общий размер (опционально).</param>
    /// <param name="allowHttp">
    /// Разрешить http (НЕ https) в URL asset. По умолчанию false — строгий HTTPS-only.
    /// True передаёт ТОЛЬКО вызывающий код, гарантирующий, что http-ссылка принадлежит
    /// доверенному зеркалу (VpsMirrorClient: http разрешён лишь по базовому адресу VPS).
    /// </param>
    public async Task<string> DownloadAsync(
        GitHubAsset asset,
        string destinationPath,
        string? expectedSha256 = null,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken ct = default,
        bool allowHttp = false)
    {
        ArgumentNullException.ThrowIfNull(asset);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);

        var fullDestination = Path.GetFullPath(destinationPath);
        var directory = Path.GetDirectoryName(fullDestination);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var tempPath = fullDestination + ".part-" + Guid.NewGuid().ToString("N");
        try
        {
            await DownloadToTempAsync(asset, tempPath, progress, ct, allowHttp).ConfigureAwait(false);

            if (IsSha256Pinned(expectedSha256))
            {
                var actual = ComputeSha256(tempPath);
                if (!string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
                    throw new ChecksumMismatchException(tempPath, expectedSha256!.ToLowerInvariant(), actual);
            }

            File.Move(tempPath, fullDestination, overwrite: true);
            return fullDestination;
        }
        catch
        {
            TryDeleteTemp(tempPath);
            throw;
        }
    }

    /// <summary>
    /// True, если строка — настоящий зафиксированный SHA-256 (ровно 64 hex-символа),
    /// а не плейсхолдер вида «&lt;фикс&gt;» (та же семантика, что RepoRef.IsSha256Pinned).
    /// </summary>
    public static bool IsSha256Pinned(string? hash) =>
        hash is { Length: 64 } h
        && h.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F'));

    /// <summary>SHA-256 файла шестнадцатеричными строчными буквами.</summary>
    public static string ComputeSha256(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var sha = SHA256.Create();
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
    }

    private async Task DownloadToTempAsync(
        GitHubAsset asset,
        string tempPath,
        IProgress<DownloadProgress>? progress,
        CancellationToken ct,
        bool allowHttp)
    {
        if (!Uri.TryCreate(asset.BrowserDownloadUrl, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && !(allowHttp && uri.Scheme == Uri.UriSchemeHttp)))
        {
            throw new DownloadException(
                $"скачивание разрешено только по HTTPS, получено '{asset.BrowserDownloadUrl}'.");
        }

        using var response = await _http
            .GetAsync(asset.BrowserDownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
            throw new DownloadException(
                $"asset '{asset.Name}': HTTP {(int)response.StatusCode} при скачивании {uri}.");

        await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var target = new FileStream(
            tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, useAsync: true);

        var buffer = new byte[BufferSize];
        long downloaded = 0;
        int read;
        // Общий размер для процентов: Content-Length (null — сервер не сообщил).
        long? totalBytes = response.Content.Headers.ContentLength;
        while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            downloaded += read;
            progress?.Report(new DownloadProgress(downloaded, totalBytes));
        }
        await target.FlushAsync(ct).ConfigureAwait(false);
    }

    private static void TryDeleteTemp(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
            // Не блокируем основную ошибку скачивания.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}