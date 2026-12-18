using System.Net;
using System.Security.Cryptography;
using System.Text;
using LeonidaNet.Core.Downloading;
using LeonidaNet.Core.Updating;

namespace LeonidaNet.Core.Tests;

/// <summary>
/// Клиент VPS-зеркала (Часть 2 из 3): пофайловая сверка SHA-256, докачка только
/// недостающих/изменённых файлов прямо в папку игры, protect-лист данных игрока
/// и MirrorUnavailableException при недоступности зеркала (откат на GitHub Releases).
/// </summary>
public class VpsMirrorClientTests
{
    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    private static string Sha256Hex(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    /// <summary>
    /// Заглушка зеркала: /manifest.json, /files/SHA256SUMS.txt и /files/&lt;относительный путь&gt;.
    /// </summary>
    private static StubHttpMessageHandler MirrorHandler(
        string manifestJson,
        string sumsText,
        Dictionary<string, byte[]> files) =>
        new(req =>
        {
            string path = req.RequestUri!.AbsolutePath;
            if (path == "/manifest.json")
                return StubHttpMessageHandler.Json(manifestJson);
            if (path == "/files/SHA256SUMS.txt")
                return StubHttpMessageHandler.Text(sumsText);
            if (path.StartsWith("/files/", StringComparison.Ordinal))
            {
                string rel = Uri.UnescapeDataString(path["/files/".Length..]);
                if (files.TryGetValue(rel, out byte[]? content))
                    return StubHttpMessageHandler.Bytes(content);
            }
            return StubHttpMessageHandler.Bytes(Array.Empty<byte>(), HttpStatusCode.NotFound);
        });

    private static Dictionary<string, byte[]> FileMap(params (string Path, byte[] Content)[] files) =>
        new(files.ToDictionary(f => f.Path, f => f.Content, StringComparer.OrdinalIgnoreCase));

    [Fact]
    public async Task Sync_DownloadsOnlyMissingOrChangedFiles()
    {
        using var dir = new TempDir();
        byte[] vodkaExe = Bytes("vodka-exe-payload");
        byte[] sdl = Bytes("sdl3-payload");
        byte[] cfg = Bytes("config-v2");

        // Локально: SDL3.dll уже идентичен эталону; config/old.ini — изменён; vodka.exe — отсутствует.
        File.WriteAllText(Path.Combine(dir.Root, "SDL3.dll"), Encoding.UTF8.GetString(sdl));
        Directory.CreateDirectory(Path.Combine(dir.Root, "config"));
        File.WriteAllText(Path.Combine(dir.Root, "config", "old.ini"), "stale");

        string sums = string.Join('\n', new[]
        {
            $"{Sha256Hex(vodkaExe)}  _LeonidaNet/Vodka/vodka.exe",
            $"{Sha256Hex(sdl)}  SDL3.dll",
            $"{Sha256Hex(cfg)}  config/old.ini",
        }) + "\n";

        var handler = MirrorHandler(
            """{"version":"v0.7.4","file_count":3}""",
            sums,
            FileMap(
                ("_LeonidaNet/Vodka/vodka.exe", vodkaExe),
                ("SDL3.dll", sdl),
                ("config/old.ini", cfg)));
        using var http = new HttpClient(handler);
        var client = new VpsMirrorClient(http);

        var report = await client.SyncAsync(dir.Root);

        Assert.Equal(3, report.TotalFiles);
        Assert.Equal(2, report.Downloaded); // vodka.exe (нет) + config/old.ini (изменён)
        Assert.Equal(1, report.Skipped);    // SDL3.dll — хеш совпал
        Assert.Equal(vodkaExe.Length + cfg.Length, report.DownloadedBytes);
        Assert.Equal(vodkaExe, await File.ReadAllBytesAsync(
            Path.Combine(dir.Root, "_LeonidaNet", "Vodka", "vodka.exe")));
        Assert.Equal(cfg, await File.ReadAllBytesAsync(
            Path.Combine(dir.Root, "config", "old.ini")));
        Assert.Empty(Directory.GetFiles(dir.Root, "*.part-*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Sync_ChecksumMismatch_Throws_KeepsOriginalAndCleansTemp()
    {
        using var dir = new TempDir();
        byte[] original = Bytes("original-local");
        byte[] declared = Bytes("declared-content");
        File.WriteAllText(Path.Combine(dir.Root, "game.dll"), Encoding.UTF8.GetString(original));

        // SHA256SUMS декларирует хеш 'declared-content', а сервер отдаёт другие байты.
        string sums = $"{Sha256Hex(declared)}  game.dll\n";
        var handler = MirrorHandler(
            """{"version":"v0.7.4"}""",
            sums,
            FileMap(("game.dll", Bytes("corrupted-server-bytes"))));
        using var http = new HttpClient(handler);
        var client = new VpsMirrorClient(http);

        await Assert.ThrowsAsync<ChecksumMismatchException>(() => client.SyncAsync(dir.Root));

        // Карантин: локальный файл не тронут, .part-файлы удалены.
        Assert.Equal(original, await File.ReadAllBytesAsync(Path.Combine(dir.Root, "game.dll")));
        Assert.Empty(Directory.GetFiles(dir.Root, "*.part-*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Sync_UnsafePaths_AreSkipped()
    {
        using var dir = new TempDir();
        byte[] payload = Bytes("payload");
        string hash = Sha256Hex(payload);
        string sums = string.Join('\n', new[]
        {
            $"{hash}  ../evil.dll",          // Zip Slip: выход за корень
            $"{hash}  C:/Windows/evil2.dll", // абсолютный (rooted) путь
            $"{hash}  safe.dll",
        });

        var handler = MirrorHandler(
            """{"version":"v0.7.4"}""",
            sums,
            FileMap(("safe.dll", payload)));
        using var http = new HttpClient(handler);
        var client = new VpsMirrorClient(http);

        var report = await client.SyncAsync(dir.Root);

        Assert.Equal(3, report.TotalFiles);
        Assert.Equal(1, report.Downloaded); // только safe.dll
        Assert.Equal(2, report.Skipped);    // traversal + rooted
        Assert.True(File.Exists(Path.Combine(dir.Root, "safe.dll")));
        Assert.False(File.Exists(Path.Combine(Path.GetTempPath(), "evil.dll")));
    }

    [Fact]
    public async Task Sync_ProtectList_NeverOverwritesPlayerData()
    {
        using var dir = new TempDir();
        byte[] mirrorCfg = Bytes("mirror-config");
        File.WriteAllText(Path.Combine(dir.Root, "menyooConfig.ini"), "player-settings");
        Directory.CreateDirectory(Path.Combine(dir.Root, "data"));
        File.WriteAllText(Path.Combine(dir.Root, "data", "save.save"), "player-save");

        string sums = string.Join('\n', new[]
        {
            $"{Sha256Hex(mirrorCfg)}  menyooConfig.ini",
            $"{Sha256Hex(mirrorCfg)}  data/save.save",
            $"{Sha256Hex(mirrorCfg)}  SDL3.dll",
        });
        var handler = MirrorHandler(
            """{"version":"v0.7.4"}""",
            sums,
            FileMap(
                ("menyooConfig.ini", mirrorCfg),
                ("data/save.save", mirrorCfg),
                ("SDL3.dll", mirrorCfg)));
        using var http = new HttpClient(handler);
        var client = new VpsMirrorClient(http);

        // Protect-лист лаунчера: всё вне '_LeonidaNet\' проходит через ModFileFilter.
        var report = await client.SyncAsync(dir.Root, shouldSkip: rel =>
        {
            string top = rel.Replace('\\', '/').Split('/')[0];
            return !string.Equals(top, "_LeonidaNet", StringComparison.OrdinalIgnoreCase)
                && ModFileFilter.IsProtected(rel);
        });

        Assert.Equal("player-settings", File.ReadAllText(Path.Combine(dir.Root, "menyooConfig.ini")));
        Assert.Equal("player-save", File.ReadAllText(Path.Combine(dir.Root, "data", "save.save")));
        Assert.Equal(mirrorCfg, await File.ReadAllBytesAsync(Path.Combine(dir.Root, "SDL3.dll")));
        Assert.Equal(1, report.Downloaded); // только SDL3.dll (не защищён)
        Assert.Equal(2, report.Skipped);
    }

    [Fact]
    public async Task Fetch_ManifestNetworkError_ThrowsMirrorUnavailable()
    {
        var handler = new StubHttpMessageHandler(_ => throw new HttpRequestException("connection refused"));
        using var http = new HttpClient(handler);
        var client = new VpsMirrorClient(http);

        await Assert.ThrowsAsync<MirrorUnavailableException>(() => client.FetchManifestAsync());
    }

    [Fact]
    public async Task Fetch_Sums404_ThrowsMirrorUnavailable()
    {
        var handler = new StubHttpMessageHandler(req =>
            req.RequestUri!.AbsolutePath.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal)
                ? StubHttpMessageHandler.Bytes(Array.Empty<byte>(), HttpStatusCode.NotFound)
                : StubHttpMessageHandler.Json("""{"version":"v0.7.4"}"""));
        using var http = new HttpClient(handler);
        var client = new VpsMirrorClient(http);

        await Assert.ThrowsAsync<MirrorUnavailableException>(() => client.FetchFileListAsync());
    }

    [Fact]
    public async Task Fetch_BrokenManifest_ThrowsMirrorUnavailable()
    {
        var handler = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Text("{ broken json"));
        using var http = new HttpClient(handler);
        var client = new VpsMirrorClient(http);

        await Assert.ThrowsAsync<MirrorUnavailableException>(() => client.FetchManifestAsync());
    }

    [Fact]
    public async Task FetchManifest_ParsesVersion_AndUsesDefaultVpsBaseUrl()
    {
        Assert.Equal("http://82.24.145.109:8088", VpsMirrorClient.DefaultBaseUrl);

        var handler = new StubHttpMessageHandler(
            _ => StubHttpMessageHandler.Json("""{"version":"v0.7.4","file_count":42}"""));
        using var http = new HttpClient(handler);
        var client = new VpsMirrorClient(http);

        MirrorManifest manifest = await client.FetchManifestAsync();

        Assert.Equal("v0.7.4", manifest.EffectiveVersion);
        Assert.Equal(42, manifest.FileCount);
        Assert.Equal("http://82.24.145.109:8088/manifest.json", handler.Requests[0].Uri.ToString());
    }

    [Fact]
    public async Task Sync_EmptySums_RequestsFilesSumsFromMirror()
    {
        using var dir = new TempDir();
        var handler = MirrorHandler("""{"version":"v0.7.4"}""", "", new Dictionary<string, byte[]>());
        using var http = new HttpClient(handler);
        var client = new VpsMirrorClient(http);

        var report = await client.SyncAsync(dir.Root);

        Assert.Equal(0, report.TotalFiles);
        Assert.Equal("http://82.24.145.109:8088/files/SHA256SUMS.txt", handler.Requests[0].Uri.ToString());
    }

    [Fact]
    public async Task Sync_CustomHttpsBaseUrl_Works()
    {
        using var dir = new TempDir();
        byte[] payload = Bytes("x");
        string sums = $"{Sha256Hex(payload)}  game.dll\n";
        var handler = MirrorHandler(
            """{"version":"v0.7.4"}""",
            sums,
            FileMap(("game.dll", payload)));
        using var http = new HttpClient(handler);
        var client = new VpsMirrorClient(http, "https://mirror.example.com/");

        var report = await client.SyncAsync(dir.Root);

        Assert.Equal("https://mirror.example.com", client.BaseUrl); // завершающий '/' срезан
        Assert.Equal(1, report.Downloaded);
        Assert.Equal("https://mirror.example.com/files/game.dll", handler.Requests[^1].Uri.ToString());
    }

    [Fact]
    public void ParseSums_PreservesRelativePaths_NormalizesAndSkipsGarbage()
    {
        string upperHash = new string('B', 64);
        string lowerHash = upperHash.ToLowerInvariant();

        var entries = VpsMirrorClient.ParseSums(string.Join('\n', new[]
        {
            $"{upperHash}  _LeonidaNet/Vodka/vodka.exe",
            $"{upperHash}  bin\\vodka.dll",      // '\' → '/'
            $"{upperHash}  /leading-slash.dll",   // ведущий '/' срезан
            "garbage line",
            "",
        }));

        Assert.Equal(3, entries.Count);
        Assert.Equal("_LeonidaNet/Vodka/vodka.exe", entries[0].RelativePath);
        Assert.Equal("bin/vodka.dll", entries[1].RelativePath);
        Assert.Equal("leading-slash.dll", entries[2].RelativePath);
        Assert.All(entries, e => Assert.Equal(lowerHash, e.Sha256)); // хеш — в нижнем регистре
    }
}