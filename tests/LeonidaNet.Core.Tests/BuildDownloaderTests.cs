using System.Net;
using System.Security.Cryptography;
using System.Text;
using LeonidaNet.Core.Downloading;

namespace LeonidaNet.Core.Tests;

public class BuildDownloaderTests
{
    private const string AssetUrl = "https://github.com/o/r/releases/download/v1.0.0/file.zip";

    private static GitHubAsset Asset(string url = AssetUrl, string name = "file.zip") => new()
    {
        Name = name,
        BrowserDownloadUrl = url,
    };

    private static string Sha256Hex(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private sealed class CollectingProgress : IProgress<DownloadProgress>
    {
        public List<long> Values { get; } = [];
        public void Report(DownloadProgress value) => Values.Add(value.DoneBytes);
    }

    private sealed class DelegateProgress<T> : IProgress<T>
    {
        private readonly Action<T> _report;
        public DelegateProgress(Action<T> report) => _report = report;
        public void Report(T value) => _report(value);
    }

    [Fact]
    public async Task Download_ValidChecksum_WritesFileAndCleansTemp()
    {
        using var dir = new TempDir();
        var payload = Encoding.UTF8.GetBytes("leonidanet-payload-123");
        var expected = Sha256Hex(payload);
        var handler = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Bytes(payload));
        using var http = new HttpClient(handler);
        var downloader = new BuildDownloader(http);
        var dest = Path.Combine(dir.Root, "nested", "file.zip");

        var result = await downloader.DownloadAsync(Asset(), dest, expected);

        Assert.Equal(Path.GetFullPath(dest), result);
        Assert.Equal(payload, await File.ReadAllBytesAsync(dest));
        Assert.Empty(Directory.GetFiles(dir.Root, "*.part-*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Download_ChecksumMismatch_ThrowsAndLeavesNothing()
    {
        using var dir = new TempDir();
        var payload = Encoding.UTF8.GetBytes("payload");
        var handler = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Bytes(payload));
        using var http = new HttpClient(handler);
        var downloader = new BuildDownloader(http);
        var dest = Path.Combine(dir.Root, "file.zip");

        var ex = await Assert.ThrowsAsync<ChecksumMismatchException>(
            () => downloader.DownloadAsync(Asset(), dest, new string('0', 64)));

        Assert.Equal(new string('0', 64), ex.ExpectedSha256);
        Assert.False(File.Exists(dest));
        Assert.Empty(Directory.GetFiles(dir.Root, "*.part-*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Download_PlaceholderSha256_SkipsVerification()
    {
        using var dir = new TempDir();
        var payload = Encoding.UTF8.GetBytes("payload");
        var handler = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Bytes(payload));
        using var http = new HttpClient(handler);
        var downloader = new BuildDownloader(http);
        var dest = Path.Combine(dir.Root, "file.zip");

        await downloader.DownloadAsync(Asset(), dest, "<фикс>");

        Assert.True(File.Exists(dest));
    }

    [Fact]
    public async Task Download_NullSha256_SkipsVerification()
    {
        using var dir = new TempDir();
        var payload = Encoding.UTF8.GetBytes("payload");
        var handler = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Bytes(payload));
        using var http = new HttpClient(handler);
        var downloader = new BuildDownloader(http);
        var dest = Path.Combine(dir.Root, "file.zip");

        await downloader.DownloadAsync(Asset(), dest, null);

        Assert.True(File.Exists(dest));
    }

    [Theory]
    [InlineData("http://github.com/o/r/file.zip")]
    [InlineData("ftp://example.com/file.zip")]
    [InlineData("file:///c:/temp/file.zip")]
    public async Task Download_NonHttpsUrl_Throws(string url)
    {
        using var dir = new TempDir();
        var handler = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Bytes(new byte[] { 1 }));
        using var http = new HttpClient(handler);
        var downloader = new BuildDownloader(http);

        var ex = await Assert.ThrowsAsync<DownloadException>(
            () => downloader.DownloadAsync(Asset(url), Path.Combine(dir.Root, "file.zip")));

        Assert.Contains("HTTPS", ex.Message);
    }

    [Fact]
    public async Task Download_Http404_Throws()
    {
        using var dir = new TempDir();
        var handler = new StubHttpMessageHandler(
            _ => StubHttpMessageHandler.Bytes(Array.Empty<byte>(), HttpStatusCode.NotFound));
        using var http = new HttpClient(handler);
        var downloader = new BuildDownloader(http);

        var ex = await Assert.ThrowsAsync<DownloadException>(
            () => downloader.DownloadAsync(Asset(), Path.Combine(dir.Root, "file.zip")));

        Assert.Contains("404", ex.Message);
    }

    [Fact]
    public async Task Download_ReportsProgressBytes()
    {
        using var dir = new TempDir();
        var payload = new byte[200_000];
        new Random(42).NextBytes(payload);
        var progress = new CollectingProgress();
        var handler = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Bytes(payload));
        using var http = new HttpClient(handler);
        var downloader = new BuildDownloader(http);

        await downloader.DownloadAsync(Asset(), Path.Combine(dir.Root, "file.zip"), null, progress);

        Assert.NotEmpty(progress.Values);
        Assert.Equal(payload.Length, progress.Values[^1]);
        // Прогресс монотонно не убывает.
        for (var i = 1; i < progress.Values.Count; i++)
            Assert.True(progress.Values[i] >= progress.Values[i - 1]);
    }

    [Fact]
    public async Task Download_RichProgress_ReportsTotalBytes()
    {
        using var dir = new TempDir();
        var payload = new byte[123_456];
        var totals = new List<long?>();
        var progress = new DelegateProgress<DownloadProgress>(p => totals.Add(p.TotalBytes));
        var handler = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Bytes(payload));
        using var http = new HttpClient(handler);
        var downloader = new BuildDownloader(http);

        await downloader.DownloadAsync(Asset(), Path.Combine(dir.Root, "file.zip"), null, progress);

        // ByteArrayContent всегда отдаёт Content-Length — итог известен (проценты для полосы).
        Assert.NotEmpty(totals);
        Assert.All(totals, t => Assert.Equal((long)payload.Length, t));
    }

    [Fact]
    public void ComputeSha256_KnownVector()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Root, "abc.txt");
        File.WriteAllText(path, "abc"); // UTF-8 без BOM → байты 'abc'

        Assert.Equal(
            "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
            BuildDownloader.ComputeSha256(path));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("<фикс>")]
    [InlineData("abc")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")] // 63 символа
    public void IsSha256Pinned_PlaceholdersAreNotPinned(string? hash)
    {
        Assert.False(BuildDownloader.IsSha256Pinned(hash));
    }

    [Fact]
    public void IsSha256Pinned_RealHash_IsPinned()
    {
        Assert.True(BuildDownloader.IsSha256Pinned(new string('a', 64)));
        Assert.True(BuildDownloader.IsSha256Pinned(new string('F', 64))); // верхний регистр — тоже хеш
    }
}