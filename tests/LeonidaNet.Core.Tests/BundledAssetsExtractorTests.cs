namespace LeonidaNet.Core.Tests;

using System.Text;
using LeonidaNet.Core.Bundled;

/// <summary>
/// Развёртывание встроенных в exe ресурсов (manifest.json / assets/skins.json /
/// LeonidaNet_Addon.dll): извлечение при отсутствии, пропуск актуальных, доверие
/// файлам новее exe (автообновление) и работа в fallback-каталоге при read-only exe.
/// </summary>
public class BundledAssetsExtractorTests
{
    private const string ManifestResource = "LeonidaNet.manifest.json";
    private const string ManifestJson = "{\"launcher_version\":\"v2.0.0\"}";

    private static readonly DateTime EmbeddedUtc = new(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc);

    private static readonly BundledAsset Manifest = new(ManifestResource, "manifest.json");
    private static readonly BundledAsset Skins = new("LeonidaNet.skins.json", Path.Combine("assets", "skins.json"));

    private static Func<string, Stream?> Provider(params (string Name, string Content)[] items)
    {
        var map = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach ((string name, string content) in items)
            map[name] = Encoding.UTF8.GetBytes(content);
        return name => map.TryGetValue(name, out byte[]? data) ? new MemoryStream(data, writable: false) : null;
    }

    private static BundledAssetsResult Extract(
        TempDir dir, Func<string, Stream?> open, Func<string, bool>? canWrite = null, TempDir? fallback = null)
        => BundledAssetsExtractor.Extract(
            new[] { Manifest, Skins },
            open,
            dir.Root,
            fallback?.Root ?? Path.Combine(dir.Root, "fallback"),
            EmbeddedUtc,
            canWrite);

    [Fact]
    public void Extract_WritesMissingFiles_AndCreatesNestedDirectories()
    {
        using var dir = new TempDir();
        BundledAssetsResult result = Extract(dir, Provider(
            (ManifestResource, ManifestJson),
            ("LeonidaNet.skins.json", "{\"skins\":[]}")));

        Assert.Equal(dir.Root, result.RootDirectory);
        Assert.All(result.Outcomes, o => Assert.Equal(BundledAssetState.Extracted, o.State));
        Assert.Equal(ManifestJson, File.ReadAllText(Path.Combine(dir.Root, "manifest.json")));
        Assert.Equal("{\"skins\":[]}", File.ReadAllText(Path.Combine(dir.Root, "assets", "skins.json")));
        Assert.False(File.Exists(Path.Combine(dir.Root, "manifest.json.tmp")));
    }

    [Fact]
    public void Extract_KeepsIdenticalFile_Untouched()
    {
        using var dir = new TempDir();
        string path = Path.Combine(dir.Root, "manifest.json");
        File.WriteAllText(path, ManifestJson);
        DateTime stamp = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, stamp);

        BundledAssetsResult result = Extract(dir, Provider(
            (ManifestResource, ManifestJson),
            ("LeonidaNet.skins.json", "{\"skins\":[]}")));

        Assert.Equal(BundledAssetState.UpToDate, result.Outcomes[0].State);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(path)); // не перезаписали
    }

    [Fact]
    public void Extract_ReplacesOutdatedFile()
    {
        using var dir = new TempDir();
        string path = Path.Combine(dir.Root, "manifest.json");
        File.WriteAllText(path, "{\"launcher_version\":\"v0.0.1\"}");
        File.SetLastWriteTimeUtc(path, EmbeddedUtc.AddDays(-3)); // старше exe → устаревший

        BundledAssetsResult result = Extract(dir, Provider(
            (ManifestResource, ManifestJson),
            ("LeonidaNet.skins.json", "{\"skins\":[]}")));

        Assert.Equal(BundledAssetState.Extracted, result.Outcomes[0].State);
        Assert.Equal(ManifestJson, File.ReadAllText(path));
    }

    [Fact]
    public void Extract_KeepsFileNewerThanExe_AfterAutoUpdate()
    {
        using var dir = new TempDir();
        string path = Path.Combine(dir.Root, "manifest.json");
        const string updated = "{\"launcher_version\":\"v3.1.0\"}";
        File.WriteAllText(path, updated);
        File.SetLastWriteTimeUtc(path, EmbeddedUtc.AddHours(5)); // новее exe → автоапдейт

        BundledAssetsResult result = Extract(dir, Provider(
            (ManifestResource, ManifestJson),
            ("LeonidaNet.skins.json", "{\"skins\":[]}")));

        Assert.Equal(BundledAssetState.NewerOnDiskKept, result.Outcomes[0].State);
        Assert.Equal(updated, File.ReadAllText(path));
    }

    [Fact]
    public void Extract_ReportsMissingEmbeddedResource()
    {
        using var dir = new TempDir();
        BundledAssetsResult result = Extract(dir, Provider((ManifestResource, ManifestJson)));

        Assert.Equal(BundledAssetState.EmbeddedMissing, result.Outcomes[1].State);
        Assert.False(File.Exists(Path.Combine(dir.Root, "assets", "skins.json")));
    }

    [Fact]
    public void Extract_UsesFallbackRoot_WhenPrimaryIsReadOnly()
    {
        using var dir = new TempDir();
        using var fallback = new TempDir();
        BundledAssetsResult result = BundledAssetsExtractor.Extract(
            new[] { Manifest, Skins },
            Provider((ManifestResource, ManifestJson), ("LeonidaNet.skins.json", "{\"skins\":[]}")),
            dir.Root,
            fallback.Root,
            EmbeddedUtc,
            canWrite: _ => false);

        Assert.Equal(fallback.Root, result.RootDirectory);
        Assert.True(File.Exists(Path.Combine(fallback.Root, "manifest.json")));
        Assert.False(File.Exists(Path.Combine(dir.Root, "manifest.json")));
    }

    [Fact]
    public void Catalog_MapsPortraitResourceNames_ToSkinImagePaths()
    {
        string[] names =
        {
            "LeonidaNet.manifest.json",
            "LeonidaNet.skins_img.2.png",
            "LeonidaNet.skins_img.10.png",
            "LeonidaNet.skins_img.", // пустое имя — игнорируем
            "Other.skins_img.5.png",
        };

        IReadOnlyList<BundledAsset> assets = BundledAssetsCatalog.FromResourceNames(
            names, "LeonidaNet.skins_img.", "assets/skins_img");

        Assert.Equal(2, assets.Count);
        Assert.Equal("LeonidaNet.skins_img.10.png", assets[0].ResourceName); // Ordinal-сортировка
        Assert.Equal(Path.Combine("assets/skins_img", "10.png"), assets[0].RelativePath);
        Assert.Equal(BundledAssetMatch.Size, assets[0].Match);
        Assert.Equal(Path.Combine("assets/skins_img", "2.png"), assets[1].RelativePath);
    }

    [Fact]
    public void Catalog_ReturnsEmpty_WhenNoPortraitsEmbedded()
    {
        IReadOnlyList<BundledAsset> assets = BundledAssetsCatalog.FromResourceNames(
            new[] { "LeonidaNet.manifest.json", "LeonidaNet.skins.json" },
            "LeonidaNet.skins_img.", "assets/skins_img");

        Assert.Empty(assets);
    }

    [Fact]
    public void Extract_SizeMode_SkipsFileWithSameSize()
    {
        using var dir = new TempDir();
        var portrait = new BundledAsset("LeonidaNet.skins_img.1.png", Path.Combine("assets", "skins_img", "1.png"),
            BundledAssetMatch.Size);
        string path = Path.Combine(dir.Root, "assets", "skins_img", "1.png");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        byte[] sameSizeDifferentBytes = "XXXXXXXX"u8.ToArray();
        File.WriteAllBytes(path, sameSizeDifferentBytes);
        File.SetLastWriteTimeUtc(path, EmbeddedUtc.AddDays(-1));

        BundledAssetsResult result = BundledAssetsExtractor.Extract(
            new[] { portrait },
            Provider(("LeonidaNet.skins_img.1.png", "PORTRAIT")),
            dir.Root, Path.Combine(dir.Root, "fallback"), EmbeddedUtc);

        Assert.Equal(BundledAssetState.UpToDate, result.Outcomes[0].State);
        Assert.Equal(sameSizeDifferentBytes, File.ReadAllBytes(path));
    }

    [Fact]
    public void Extract_SizeMode_ReplacesFileWithDifferentSize()
    {
        using var dir = new TempDir();
        var portrait = new BundledAsset("LeonidaNet.skins_img.1.png", Path.Combine("assets", "skins_img", "1.png"),
            BundledAssetMatch.Size);
        string path = Path.Combine(dir.Root, "assets", "skins_img", "1.png");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[] { 1, 2 });
        File.SetLastWriteTimeUtc(path, EmbeddedUtc.AddDays(-5));

        BundledAssetsResult result = BundledAssetsExtractor.Extract(
            new[] { portrait },
            Provider(("LeonidaNet.skins_img.1.png", "PORTRAIT")),
            dir.Root, Path.Combine(dir.Root, "fallback"), EmbeddedUtc);

        Assert.Equal(BundledAssetState.Extracted, result.Outcomes[0].State);
        Assert.Equal("PORTRAIT", File.ReadAllText(path));
    }

    [Fact]
    public void Hashes_AreStable_LowerHex()
    {
        string hash = BundledAssetsExtractor.Sha256(Encoding.UTF8.GetBytes("abc"));
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", hash);
    }
}
