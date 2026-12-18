namespace LeonidaNet.Core.Tests;

using LeonidaNet.Core.DevMode;
using LeonidaNet.Core.Skins;
using LeonidaNet.Core.StrictCoOp;

/// <summary>§3.4 Strict Co-Op: SHA-256-сверка DLL, карантин посторонних бинарников, конфиг online-режима.</summary>
public class StrictCoOpTests : IDisposable
{
    private readonly TempDir _game;

    public StrictCoOpTests() => _game = new TempDir();

    public void Dispose() => _game.Dispose();

    [Fact]
    public void VerifyFiles_PinnedHash_MatchAndMismatch()
    {
        File.WriteAllText(Path.Combine(_game.Root, "dxgi.dll"), "dxgi-content");
        var expected = new Dictionary<string, string?>
        {
            ["dxgi.dll"] = LeonidaNet.Core.Downloading.BuildDownloader.ComputeSha256(
                Path.Combine(_game.Root, "dxgi.dll")),
            ["missing.dll"] = new string('a', 64),
        };

        var results = new StrictCoOpVerifier().VerifyFiles(_game.Root, expected);

        Assert.Equal(FileCheckStatus.Ok, results.First(r => r.RelativePath == "dxgi.dll").Status);
        Assert.Equal(FileCheckStatus.Missing, results.First(r => r.RelativePath == "missing.dll").Status);
    }

    [Fact]
    public void VerifyFiles_PlaceholderHash_Skipped()
    {
        File.WriteAllText(Path.Combine(_game.Root, "dxgi.dll"), "x");
        var expected = new Dictionary<string, string?> { ["dxgi.dll"] = "<фикс>" };

        var results = new StrictCoOpVerifier().VerifyFiles(_game.Root, expected);

        Assert.Equal(FileCheckStatus.Ok, results[0].Status);
    }

    [Fact]
    public void Quarantine_MovesStrayBinariesOnly()
    {
        File.WriteAllText(Path.Combine(_game.Root, "dxgi.dll"), "menyoo");
        File.WriteAllText(Path.Combine(_game.Root, "cheat.dll"), "stray");
        File.WriteAllText(Path.Combine(_game.Root, "trainer.asi"), "stray");

        var whitelist = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "dxgi.dll" };
        var quarantined = new StrictCoOpVerifier().QuarantineStrayBinaries(_game.Root, whitelist);

        Assert.Contains("cheat.dll", quarantined);
        Assert.Contains("trainer.asi", quarantined);
        Assert.False(File.Exists(Path.Combine(_game.Root, "cheat.dll")));
        Assert.True(File.Exists(Path.Combine(_game.Root, ".leonidanet-quarantine", "cheat.dll")));
        Assert.True(File.Exists(Path.Combine(_game.Root, "dxgi.dll")));
    }

    [Fact]
    public void Quarantine_NeverTouchesRuntimeComponents_Sdl3D3D12Dlss()
    {
        // Фикс бага: SDL3.dll (runtime Vodka) улетал в карантин прямо перед запуском игры.
        // RuntimeQuarantineWhitelist — несъёмный минимум поверх узкого whitelist вызывающего кода;
        // папки D3D12\ и dlss\ карантин тоже не трогает.
        File.WriteAllText(Path.Combine(_game.Root, "SDL3.dll"), "runtime");
        Directory.CreateDirectory(Path.Combine(_game.Root, "D3D12"));
        File.WriteAllText(Path.Combine(_game.Root, "D3D12", "D3D12Core.dll"), "agility");
        Directory.CreateDirectory(Path.Combine(_game.Root, "dlss"));
        File.WriteAllText(Path.Combine(_game.Root, "dlss", "nvngx_dlss.dll"), "dlss");
        File.WriteAllText(Path.Combine(_game.Root, "menyooConfig.ini"), "cfg");
        File.WriteAllText(Path.Combine(_game.Root, "cheat.dll"), "stray");

        var narrowWhitelist = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "dxgi.dll" };
        var quarantined = new StrictCoOpVerifier().QuarantineStrayBinaries(_game.Root, narrowWhitelist);

        Assert.Equal(new[] { "cheat.dll" }, quarantined);
        Assert.True(File.Exists(Path.Combine(_game.Root, "SDL3.dll")), "SDL3.dll должен остаться в корне игры");
        Assert.True(File.Exists(Path.Combine(_game.Root, "D3D12", "D3D12Core.dll")));
        Assert.True(File.Exists(Path.Combine(_game.Root, "dlss", "nvngx_dlss.dll")));
        Assert.True(File.Exists(Path.Combine(_game.Root, "menyooConfig.ini")));
        Assert.False(File.Exists(Path.Combine(_game.Root, ".leonidanet-quarantine", "SDL3.dll")));
    }

    [Fact]
    public void Quarantine_RestoresPreviouslyQuarantinedSdl3AndRuntimeDirs()
    {
        // SDL3.dll и папка D3D12\ оказались в карантине после предыдущего запуска —
        // «▶ ИГРАТЬ» обязан вернуть их в корень игры, а не оставить там.
        string quarantine = Path.Combine(_game.Root, ".leonidanet-quarantine");
        Directory.CreateDirectory(quarantine);
        File.WriteAllText(Path.Combine(quarantine, "SDL3.dll"), "runtime");
        Directory.CreateDirectory(Path.Combine(quarantine, "D3D12"));
        File.WriteAllText(Path.Combine(quarantine, "D3D12", "D3D12Core.dll"), "agility");
        File.WriteAllText(Path.Combine(quarantine, "cheat.dll"), "stray");

        var whitelisted = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "dxgi.dll" };
        new StrictCoOpVerifier().QuarantineStrayBinaries(_game.Root, whitelisted);

        Assert.True(File.Exists(Path.Combine(_game.Root, "SDL3.dll")));
        Assert.True(File.Exists(Path.Combine(_game.Root, "D3D12", "D3D12Core.dll")));
        Assert.False(File.Exists(Path.Combine(quarantine, "SDL3.dll")));
        Assert.False(Directory.Exists(Path.Combine(quarantine, "D3D12")));
        // Посторонние файлы внутри карантина НЕ возвращаются — только белый список.
        Assert.True(File.Exists(Path.Combine(quarantine, "cheat.dll")));
    }

    [Fact]
    public void RestoreQuarantinedWhitelisted_KeepsRootCopy_WhenAlreadyPresent()
    {
        // В корне уже лежит свежая копия — копия карантина не переносится (её снимет чистка корня).
        string quarantine = Path.Combine(_game.Root, ".leonidanet-quarantine");
        Directory.CreateDirectory(quarantine);
        File.WriteAllText(Path.Combine(_game.Root, "SDL3.dll"), "fresh");
        File.WriteAllText(Path.Combine(quarantine, "SDL3.dll"), "old");

        var restored = new StrictCoOpVerifier().RestoreQuarantinedWhitelisted(_game.Root);

        Assert.Empty(restored);
        Assert.Equal("fresh", File.ReadAllText(Path.Combine(_game.Root, "SDL3.dll")));
        Assert.True(File.Exists(Path.Combine(quarantine, "SDL3.dll")));
    }

    [Fact]
    public void RunFullCheck_CleanWhenNothingStray()
    {
        var whitelist = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "dxgi.dll" };
        var report = new StrictCoOpVerifier().RunFullCheck(_game.Root, new Dictionary<string, string?>(), whitelist);

        Assert.True(report.IsClean);
        Assert.Empty(report.FilesToRedownload);
    }

    [Fact]
    public void WriteInstallMode_Online()
    {
        StrictCoOpConfig.WriteInstallMode(_game.Root);

        Assert.Equal("online", File.ReadAllText(Path.Combine(_game.Root, "install_mode.txt")).Trim());
    }

    [Fact]
    public void RewriteCoopSection_WritesAndPreservesOtherSections()
    {
        File.WriteAllLines(Path.Combine(_game.Root, "menyooConfig.ini"), new[]
        {
            "[settings]",
            "open_key=F7",
            "[coop]",
            "player_name=old",
        });

        StrictCoOpConfig.RewriteCoopSection(_game.Root, "danik", "169.40.37.158:27019");

        string[] lines = File.ReadAllLines(Path.Combine(_game.Root, "menyooConfig.ini"));
        Assert.Contains("player_name=danik", lines);
        Assert.Contains("relay_addr=169.40.37.158:27019", lines);
        Assert.Contains("open_key=F7", lines); // [settings] не тронут (§3.4 п.3)
    }

    [Fact]
    public void WriteAutoJoin_CreatesJsonFiles()
    {
        StrictCoOpConfig.WriteAutoJoin(_game.Root, "169.40.37.158", 27025);

        string autoJoin = File.ReadAllText(Path.Combine(_game.Root, "menyooStuff", "auto_join.json"));
        string relays = File.ReadAllText(Path.Combine(_game.Root, "menyooStuff", "relays.json"));
        Assert.Contains("\"169.40.37.158\"", autoJoin);
        Assert.Contains("27025", relays);
    }
}

/// <summary>§3.6 dev.txt: переключение на 127.0.0.1, бейдж DEV.</summary>
public class DevModeTests : IDisposable
{
    private readonly TempDir _dir;

    public DevModeTests() => _dir = new TempDir();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void LoadFromFile_NoFile_Disabled()
    {
        var config = DevModeConfig.LoadFromFile(_dir.Root);

        Assert.False(config.Enabled);
        Assert.Equal(string.Empty, config.Badge);
    }

    [Fact]
    public void LoadFromFile_EmptyFile_Defaults()
    {
        File.WriteAllText(Path.Combine(_dir.Root, "dev.txt"), string.Empty);

        var config = DevModeConfig.LoadFromFile(_dir.Root);

        Assert.True(config.Enabled);
        Assert.Equal("DEV", config.Badge);
        Assert.Equal(("127.0.0.1", 27019), config.RelayEndpoint);
        Assert.Equal(("127.0.0.1", 27025), config.ServerEndpoint);
    }

    [Fact]
    public void Parse_PortOverrides()
    {
        var config = DevModeConfig.Parse("relay=27030\nserver=27035\n");

        Assert.Equal(27030, config.RelayPort);
        Assert.Equal(27035, config.ServerPort);
    }

    [Fact]
    public void Parse_CommentsAndInvalidLines_Ignored()
    {
        var config = DevModeConfig.Parse("# comment\nrelay=abc\n27019\n");

        Assert.True(config.Enabled);
        Assert.Equal(27019, config.RelayPort);
    }
}

/// <summary>§3.5 скины: группы по ролям, «Эксклюзив» только для creator.</summary>
public class SkinSelectorTests
{
    [Theory]
    [InlineData(SkinRoles.Player, SkinGroup.Civilian, true)]
    [InlineData(SkinRoles.Vip, SkinGroup.Vip, true)]
    [InlineData(SkinRoles.Moder, SkinGroup.Police, true)]
    [InlineData(SkinRoles.Admin, SkinGroup.Swat, true)]
    [InlineData(SkinRoles.Creator, SkinGroup.Exclusive, true)]
    [InlineData(SkinRoles.Player, SkinGroup.Exclusive, false)]
    [InlineData(SkinRoles.Admin, SkinGroup.Civilian, false)]
    public void IsGroupAvailable_RoleMatrix(string role, SkinGroup group, bool expected)
    {
        Assert.Equal(expected, SkinSelector.IsGroupAvailable(role, group));
    }

    [Fact]
    public void TrySelect_AcceptsOwnGroup_RejectsForeign()
    {
        var ok = SkinSelector.TrySelect(SkinRoles.Moder, "lspd_01", SkinGroup.Police);
        Assert.NotNull(ok);
        Assert.Equal("lspd_01", ok!.SkinId);

        Assert.Null(SkinSelector.TrySelect(SkinRoles.Moder, "swat_01", SkinGroup.Swat));
    }

    [Fact]
    public void TabTitles_Russian()
    {
        Assert.Equal("Гражданские", SkinRoles.TabTitle(SkinRoles.Player));
        Assert.Equal("Эксклюзив", SkinRoles.TabTitle(SkinRoles.Creator));
    }
}