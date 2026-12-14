namespace LeonidaNet.Core.Tests;

using LeonidaNet.Core.Saves;

/// <summary>§1.2 SaveLayout: имена папок сейвов (safe-name + '~' + FNV-1a64) и manifest XGame.</summary>
public class SaveFolderNamingTests
{
    [Fact]
    public void BuildFolderName_SafeNameUnchanged()
    {
        string folder = SaveFolderNaming.BuildFolderName("MySave-1");

        Assert.StartsWith("MySave-1~", folder);
        Assert.Equal("MySave-1~" + Fnv1a64.ComputeHex("MySave-1"), folder);
    }

    [Fact]
    public void BuildFolderName_UnicodePercentEncoded()
    {
        string folder = SaveFolderNaming.BuildFolderName("Сохранение");

        // Все не-latin символы закодированы %XX — безопасная часть пуста, поэтому имя начинается с '%'.
        Assert.DoesNotContain("Сохранение", folder);
        Assert.Contains("%", folder);
        Assert.EndsWith("~" + Fnv1a64.ComputeHex("Сохранение"), folder);
        // safe-name — всё до последнего '~', хеш — после.
        Assert.Equal('%', folder[0]);
    }

    [Fact]
    public void BuildFolderName_TruncatesTo100Chars()
    {
        string folder = SaveFolderNaming.BuildFolderName(new string('a', 200));
        string safeName = folder[..folder.IndexOf('~')];

        Assert.Equal(100, safeName.Length);
    }

    [Fact]
    public void BuildFolderName_SameNameStableHash()
    {
        Assert.Equal(SaveFolderNaming.BuildFolderName("Test"), SaveFolderNaming.BuildFolderName("Test"));
        Assert.NotEqual(SaveFolderNaming.BuildFolderName("Test"), SaveFolderNaming.BuildFolderName("test"));
    }

    [Fact]
    public void Fnv1a64_KnownVector()
    {
        // FNV-1a 64 от '' = offset basis, от 'a' = 0xaf63dc4c8601ec8c (известный вектор).
        Assert.Equal(0xcbf29ce484222325UL, Fnv1a64.Compute(""));
        Assert.Equal(0xaf63dc4c8601ec8cUL, Fnv1a64.Compute("a"));
    }
}

public class SaveManifestReaderTests
{
    [Fact]
    public void BuildParse_RoundTrip()
    {
        var entries = new List<string> { "save-name", "Display Name", "0", "1", "2" };
        byte[] bytes = SaveManifestReader.Build(entries);

        Assert.Equal(entries, SaveManifestReader.Parse(bytes));
    }

    [Fact]
    public void Parse_TruncatedManifest_ThrowsFormatException()
    {
        byte[] bytes = SaveManifestReader.Build(new List<string> { "abc" });
        byte[] truncated = bytes[..(bytes.Length - 1)];

        Assert.Throws<FormatException>(() => SaveManifestReader.Parse(truncated));
    }

    [Fact]
    public void Parse_UnicodeEntries_RoundTrip()
    {
        var entries = new List<string> { "имя-сейва", "Привет, мир!", "0" };
        Assert.Equal(entries, SaveManifestReader.Parse(SaveManifestReader.Build(entries)));
    }
}

public class SaveVersionFinderTests : IDisposable
{
    private readonly TempDir _temp;

    public SaveVersionFinderTests()
    {
        _temp = new TempDir();
    }

    private string _root => _temp.Root;

    public void Dispose() => _temp.Dispose();

    private void WriteVersion(string name, string[] blobs)
    {
        string dir = Path.Combine(_root, name);
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(
            Path.Combine(dir, "manifest"),
            SaveManifestReader.Build(new List<string>(new[] { "save", "Display" }).Concat(blobs).ToList()));
        foreach (string blob in blobs)
            File.WriteAllText(Path.Combine(dir, blob), "data-" + blob);
    }

    [Fact]
    public void FindLatestFullVersion_PicksMaxComplete()
    {
        WriteVersion("v0", new[] { "0" });
        WriteVersion("v1", new[] { "0", "1" });
        WriteVersion("v10", new[] { "0", "1", "2" });

        Assert.Equal(Path.Combine(_root, "v10"), SaveVersionFinder.FindLatestFullVersion(_root));
    }

    [Fact]
    public void FindLatestFullVersion_IncompleteNotPicked()
    {
        WriteVersion("v1", new[] { "0", "1" });
        WriteVersion("v2", new[] { "0", "1" }); // blob '1' удалён — версия неполная
        File.Delete(Path.Combine(_root, "v2", "1"));

        Assert.Equal(Path.Combine(_root, "v1"), SaveVersionFinder.FindLatestFullVersion(_root));
    }

    [Fact]
    public void FindLatestFullVersion_NoVersions_Null()
    {
        Assert.Null(SaveVersionFinder.FindLatestFullVersion(_root));
    }
}

public class SaveSyncManagerTests : IDisposable
{
    private readonly TempDir _localTemp;
    private readonly string _local;
    private readonly TempDir _remoteTemp;
    private readonly string _remote;

    public SaveSyncManagerTests()
    {
        _localTemp = new TempDir();
        _local = _localTemp.Root;
        _remoteTemp = new TempDir();
        _remote = _remoteTemp.Root;
    }

    public void Dispose()
    {
        _localTemp.Dispose();
        _remoteTemp.Dispose();
    }

    private void WriteLocalSave(params string[] blobs)
    {
        File.WriteAllBytes(
            Path.Combine(_local, "manifest"),
            SaveManifestReader.Build(new List<string>(new[] { "save", "Display" }).Concat(blobs).ToList()));
        foreach (string blob in blobs)
            File.WriteAllText(Path.Combine(_local, blob), "data-" + blob);
    }

    [Fact]
    public void Push_CopiesChangedAndWritesControl()
    {
        WriteLocalSave("0", "1");
        var manager = new SaveSyncManager();

        IReadOnlyList<string> changed = manager.Push(_local, _remote);

        Assert.Contains("manifest", changed);
        Assert.Contains("0", changed);
        Assert.Contains("1", changed);
        Assert.True(File.Exists(Path.Combine(_remote, "manifest")));
        Assert.True(File.Exists(SaveSyncManager.ChecksumsPath(_remote)));
    }

    [Fact]
    public void Push_SecondTime_NothingChanged()
    {
        WriteLocalSave("0");
        var manager = new SaveSyncManager();
        manager.Push(_local, _remote);

        IReadOnlyList<string> changed = manager.Push(_local, _remote);

        Assert.Empty(changed);
    }

    [Fact]
    public void Pull_RemoteNotNewer_Empty()
    {
        WriteLocalSave("0");
        var manager = new SaveSyncManager();
        manager.Push(_local, _remote);

        Assert.Empty(manager.Pull(_local, _remote)); // VPS не новее — не трогаем.
    }

    [Fact]
    public void Pull_RemoteNewer_RestoresFiles()
    {
        WriteLocalSave("0");
        var manager = new SaveSyncManager();
        manager.Push(_local, _remote);

        // VPS «новее»: меняем blob и mtime manifest на VPS.
        File.WriteAllText(Path.Combine(_remote, "0"), "data-from-vps");
        File.SetLastWriteTimeUtc(
            Path.Combine(_remote, "manifest"), DateTime.UtcNow.AddMinutes(1));

        IReadOnlyList<string> restored = manager.Pull(_local, _remote);

        Assert.NotEmpty(restored);
        Assert.Equal("data-from-vps", File.ReadAllText(Path.Combine(_local, "0")));
    }

    [Fact]
    public void Push_WithoutManifest_ThrowsInvalidData()
    {
        var manager = new SaveSyncManager();

        Assert.Throws<InvalidDataException>(() => manager.Push(_local, _remote));
    }
}


