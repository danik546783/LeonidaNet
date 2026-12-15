using LeonidaNet.Core.Profile;
using LeonidaNet.Core.Updating;

namespace LeonidaNet.Core.Tests;

// ---------- TagVersion: парсинг/сравнение тегов для автообновления ----------

public class TagVersionTests
{
    [Theory]
    [InlineData("v0.7.5", 0, 7, 5)]
    [InlineData("v2.5", 2, 5, 0)]
    [InlineData("2.5.0", 2, 5, 0)]
    [InlineData("v2.10.3-beta", 2, 10, 3)]
    [InlineData("V1", 1, 0, 0)]
    public void TryParse_Valid(string tag, int major, int minor, int patch)
    {
        Assert.True(TagVersion.TryParse(tag, out TagVersion v));
        Assert.Equal((major, minor, patch), (v.Major, v.Minor, v.Patch));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    [InlineData("v")]
    [InlineData("release-candidate")]
    public void TryParse_Invalid(string? tag) => Assert.False(TagVersion.TryParse(tag, out _));

    [Fact]
    public void Compare_V25EqualsV250_V210NewerThanV29()
    {
        TagVersion.TryParse("v2.5", out TagVersion a);
        TagVersion.TryParse("v2.5.0", out TagVersion b);
        TagVersion.TryParse("v2.10", out TagVersion c);
        TagVersion.TryParse("v2.9", out TagVersion d);
        Assert.Equal(0, a.CompareTo(b));
        Assert.True(c.CompareTo(d) > 0);
    }

    [Theory]
    [InlineData("v0.7.5", "v0.7.4", true)]
    [InlineData("v0.7.5", "v0.7.5", false)]
    [InlineData("v0.7.5", "v0.7.10", false)]
    [InlineData("v2.10", "v2.9", true)]
    [InlineData("v1.0.0", "", true)]          // нет маркера — ставим
    [InlineData("v1.0.0", null, true)]
    [InlineData("v1.0.0", "garbage", true)]   // битый маркер — ставим
    [InlineData("garbage", "v1.0.0", false)]  // битый кандидат — не трогаем установленное
    [InlineData(null, "v1.0.0", false)]
    public void IsNewer(string? candidate, string? installed, bool expected)
        => Assert.Equal(expected, TagVersion.IsNewer(candidate, installed));
}

// ---------- VersionMarkers: файлы-маркеры установленных версий ----------

public class VersionMarkersTests
{
    [Fact]
    public void WriteRead_Roundtrip_CreatesDirectories()
    {
        using var tmp = new TempDir();
        string path = Path.Combine(tmp.Root, "sub", "mod.version");
        VersionMarkers.Write(path, "v0.7.5");
        Assert.Equal("v0.7.5", VersionMarkers.Read(path));
    }

    [Fact]
    public void Read_MissingOrEmpty_Null()
    {
        using var tmp = new TempDir();
        Assert.Null(VersionMarkers.Read(Path.Combine(tmp.Root, "nope.version")));
        string empty = Path.Combine(tmp.Root, "empty.version");
        File.WriteAllText(empty, "  \n ");
        Assert.Null(VersionMarkers.Read(empty));
    }

    [Fact]
    public void Write_RejectsEmptyTag()
    {
        using var tmp = new TempDir();
        Assert.Throws<ArgumentException>(
            () => VersionMarkers.Write(Path.Combine(tmp.Root, "x.version"), " "));
    }
}

// ---------- ModFileFilter: protect-лист и flatten архива ----------

public class ModFileFilterTests
{
    [Theory]
    [InlineData(@"data\saves\slot1.sav", true)]
    [InlineData(@"data\anything.bin", true)]
    [InlineData(@"_LeonidaNet\Vodka\vodka.exe", true)]
    [InlineData(@"_LeonidaNet\mod.version", true)]
    [InlineData(@"logs\play.log", true)]
    [InlineData(@".leonidanet-quarantine\dxgi.dll", true)]
    [InlineData("menyooConfig.ini", true)]
    [InlineData("options.ini", true)]
    [InlineData("install_mode.txt", true)]
    [InlineData("something.lock", true)]
    [InlineData("crash.log", true)]
    [InlineData(@"sub\data\x.bin", true)] // protect-каталог на любой глубине
    [InlineData("dxgi.dll", false)]
    [InlineData(@"scripts\main.cs", false)]
    [InlineData(@"menyooStuff\pedestrians.dat", false)]
    [InlineData(@"pack\common.dat", false)]
    [InlineData("CHANGELOG.md", false)]
    [InlineData(null, true)]
    public void IsProtected(string? rel, bool expected) => Assert.Equal(expected, ModFileFilter.IsProtected(rel));

    [Fact]
    public void FlattenTopLevel_SingleDir_ReturnsIt()
    {
        using var tmp = new TempDir();
        string inner = Directory.CreateDirectory(Path.Combine(tmp.Root, "Menyoo-DX12-v3.3.7")).FullName;
        File.WriteAllText(Path.Combine(inner, "dxgi.dll"), "x");
        Assert.Equal(inner, ModFileFilter.FlattenTopLevel(tmp.Root));
    }

    [Fact]
    public void FlattenTopLevel_FilesBesideDirs_Null()
    {
        using var tmp = new TempDir();
        Directory.CreateDirectory(Path.Combine(tmp.Root, "Menyoo-DX12"));
        File.WriteAllText(Path.Combine(tmp.Root, "readme.txt"), "x");
        Assert.Null(ModFileFilter.FlattenTopLevel(tmp.Root));
    }

    [Fact]
    public void FlattenTopLevel_PlatFiles_Null()
    {
        using var tmp = new TempDir();
        File.WriteAllText(Path.Combine(tmp.Root, "dxgi.dll"), "x");
        Assert.Null(ModFileFilter.FlattenTopLevel(tmp.Root));
    }
}

// ---------- StagedSwap: стейджинг-замена каталога сборки ----------

public class StagedSwapTests
{
    [Fact]
    public void Apply_ReplacesTarget_AndRemovesOld()
    {
        using var tmp = new TempDir();
        string target = Path.Combine(tmp.Root, "Vodka");
        string staging = Path.Combine(tmp.Root, "staging");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "old.txt"), "old");
        Directory.CreateDirectory(staging);
        File.WriteAllText(Path.Combine(staging, "new.txt"), "new");

        StagedSwap.Apply(staging, target);

        Assert.False(Directory.Exists(staging));
        Assert.False(Directory.Exists(target + ".old"));
        Assert.True(File.Exists(Path.Combine(target, "new.txt")));
        Assert.False(File.Exists(Path.Combine(target, "old.txt")));
    }

    [Fact]
    public void Apply_NoTarget_JustMovesStaging()
    {
        using var tmp = new TempDir();
        string target = Path.Combine(tmp.Root, "Vodka");
        string staging = Path.Combine(tmp.Root, "staging");
        Directory.CreateDirectory(staging);
        File.WriteAllText(Path.Combine(staging, "vodka.exe"), "x");

        StagedSwap.Apply(staging, target);

        Assert.True(File.Exists(Path.Combine(target, "vodka.exe")));
        Assert.False(Directory.Exists(staging));
    }

    [Fact]
    public void Apply_MissingStaging_Throws()
    {
        using var tmp = new TempDir();
        Assert.Throws<DirectoryNotFoundException>(
            () => StagedSwap.Apply(Path.Combine(tmp.Root, "nope"), Path.Combine(tmp.Root, "Vodka")));
    }

    [Fact]
    public void HasPending_RequiresExeInside()
    {
        using var tmp = new TempDir();
        string staging = Path.Combine(tmp.Root, "staging");
        Assert.False(StagedSwap.HasPending(staging, "vodka.exe")); // каталога нет
        Directory.CreateDirectory(staging);
        Assert.False(StagedSwap.HasPending(staging, "vodka.exe")); // каталог без exe — мусор загрузки
        File.WriteAllText(Path.Combine(staging, "vodka.exe"), "x");
        Assert.True(StagedSwap.HasPending(staging, "vodka.exe"));
    }

    [Fact]
    public void TryCleanupOld_Removes()
    {
        using var tmp = new TempDir();
        string target = Path.Combine(tmp.Root, "Vodka");
        string old = target + ".old";
        Directory.CreateDirectory(old);
        StagedSwap.TryCleanupOld(target);
        Assert.False(Directory.Exists(old));
    }
}

// ---------- SelfUpdateSwap: обмен работающего .exe ----------

public class SelfUpdateSwapTests
{
    [Fact]
    public void IsPeFile_MzHeaderOnly()
    {
        using var tmp = new TempDir();
        string pe = Path.Combine(tmp.Root, "a.exe");
        File.WriteAllBytes(pe, new byte[] { (byte)'M', (byte)'Z', 0x90, 0x00 });
        Assert.True(SelfUpdateSwap.IsPeFile(pe));

        string notPe = Path.Combine(tmp.Root, "b.exe");
        File.WriteAllBytes(notPe, new byte[] { 0x4D, 0x59, 0x90 }); // 'MY' — не PE
        Assert.False(SelfUpdateSwap.IsPeFile(notPe));

        Assert.False(SelfUpdateSwap.IsPeFile(Path.Combine(tmp.Root, "missing.exe")));
    }

    [Fact]
    public void ApplyFileSwap_SwapsAndKeepsOldForNextLaunch()
    {
        using var tmp = new TempDir();
        string exe = Path.Combine(tmp.Root, "launcher.exe");
        string newFile = Path.Combine(tmp.Root, "launcher.exe.new");
        File.WriteAllText(exe, "old");
        File.WriteAllText(newFile, "new");

        SelfUpdateSwap.ApplyFileSwap(exe, newFile);

        Assert.Equal("new", File.ReadAllText(exe));
        Assert.False(File.Exists(newFile));
        Assert.True(File.Exists(exe + ".old")); // '.old' чистится при следующем запуске
    }

    [Fact]
    public void ApplyFileSwap_ReplacesStaleOld()
    {
        using var tmp = new TempDir();
        string exe = Path.Combine(tmp.Root, "launcher.exe");
        string newFile = Path.Combine(tmp.Root, "launcher.exe.new");
        File.WriteAllText(exe, "old");
        File.WriteAllText(exe + ".old", "stale"); // остаток прошлого запуска
        File.WriteAllText(newFile, "new");

        SelfUpdateSwap.ApplyFileSwap(exe, newFile);

        Assert.Equal("new", File.ReadAllText(exe));
    }

    [Fact]
    public void TryCleanupOld_Removes()
    {
        using var tmp = new TempDir();
        string exe = Path.Combine(tmp.Root, "launcher.exe");
        File.WriteAllText(exe + ".old", "x");
        SelfUpdateSwap.TryCleanupOld(exe);
        Assert.False(File.Exists(exe + ".old"));
    }
}

// ---------- PrefsStore: тумблер автообновления ----------

public class PrefsAutoUpdateTests
{
    [Fact]
    public void AutoUpdateEnabled_DefaultTrue_Roundtrip()
    {
        using var tmp = new TempDir();
        var store = new PrefsStore(tmp.Root);
        Assert.True(store.Load().AutoUpdateEnabled);

        var prefs = store.Load();
        prefs.AutoUpdateEnabled = false;
        store.Save(prefs);
        Assert.False(store.Load().AutoUpdateEnabled);
    }

    [Fact]
    public void AutoUpdateEnabled_PrefsWithoutKey_DefaultsTrue()
    {
        using var tmp = new TempDir();
        // prefs.json старого лаунчера без ключа AutoUpdateEnabled → автообновление ВКЛ по умолчанию.
        File.WriteAllText(Path.Combine(tmp.Root, "prefs.json"),
            """{"Nickname":"Test","FirstRun":false}""");
        var store = new PrefsStore(tmp.Root);
        Assert.True(store.Load().AutoUpdateEnabled);
        Assert.Equal("Test", store.Load().Nickname);
    }
}