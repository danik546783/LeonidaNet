using LeonidaNet.Core.Profile;

namespace LeonidaNet.Core.Tests;

public class PrefsStoreTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void SaveAndLoad_RoundTrip()
    {
        var store = new PrefsStore(_temp.Root);
        store.Save(new LauncherPrefs
        {
            Nickname = "danik",
            GameFolder = @"C:\Games\Larp",
            RunnerBranch = "nvidia",
            SkinId = "30",
        });

        var loaded = store.Load();

        Assert.Equal("danik", loaded.Nickname);
        Assert.Equal(@"C:\Games\Larp", loaded.GameFolder);
        Assert.Equal("nvidia", loaded.RunnerBranch);
        Assert.Equal("30", loaded.SkinId);
    }

    [Fact]
    public void SaveAndLoad_Language_RoundTrip()
    {
        var store = new PrefsStore(_temp.Root);
        store.Save(new LauncherPrefs { Nickname = "danik", Language = "en" });

        var loaded = store.Load();

        Assert.Equal("en", loaded.Language);
    }

    [Fact]
    public void SaveAndLoad_BuildFolder_RoundTrip()
    {
        var store = new PrefsStore(_temp.Root);
        store.Save(new LauncherPrefs { BuildFolder = @"D:\Builds\Vodka" });

        var loaded = store.Load();

        Assert.Equal(@"D:\Builds\Vodka", loaded.BuildFolder);
    }

    [Fact]
    public void Load_CorruptFile_ReturnsDefaults()
    {
        File.WriteAllText(Path.Combine(_temp.Root, "prefs.json"), "{ не json");

        var loaded = new PrefsStore(_temp.Root).Load();

        Assert.Null(loaded.Nickname);
    }
}