namespace LeonidaNet.Core.Tests;

using LeonidaNet.Core.GameFolder;
using LeonidaNet.Core.Saves;

/// <summary>«🗑 Удалить сборку и мод» + чистка корневого мусора: изоляция _LeonidaNet, restore сейвов.</summary>
public class BuildCleanupTests
{
    [Fact]
    public void CleanupRootJunk_RemovesJunkDirsFilesAndBats()
    {
        using var tmp = new TempDir();
        string game = Path.Combine(tmp.Root, "game");
        Directory.CreateDirectory(Path.Combine(game, "examples", "inner"));
        Directory.CreateDirectory(Path.Combine(game, "linux"));
        File.WriteAllText(Path.Combine(game, "examples", "a.txt"), "x");
        File.WriteAllText(Path.Combine(game, "SHA256SUMS"), "sums");
        File.WriteAllText(Path.Combine(game, "CHANGELOG.md"), "# changelog");
        File.WriteAllText(Path.Combine(game, "run.bat"), "echo hi");
        File.WriteAllText(Path.Combine(game, "game_scarlett_master.exe"), "game");

        List<string> removed = BuildCleanup.CleanupRootJunk(game);

        Assert.False(Directory.Exists(Path.Combine(game, "examples")));
        Assert.False(Directory.Exists(Path.Combine(game, "linux")));
        Assert.False(File.Exists(Path.Combine(game, "SHA256SUMS")));
        Assert.False(File.Exists(Path.Combine(game, "CHANGELOG.md")));
        Assert.False(File.Exists(Path.Combine(game, "run.bat")));
        Assert.Contains(Path.Combine(game, "examples"), removed);
        // Файлы игры не тронуты.
        Assert.True(File.Exists(Path.Combine(game, "game_scarlett_master.exe")));
    }

    [Fact]
    public void CleanupRootJunk_MissingFolder_Throws()
    {
        using var tmp = new TempDir();
        Assert.Throws<DirectoryNotFoundException>(
            () => BuildCleanup.CleanupRootJunk(Path.Combine(tmp.Root, "nope")));
    }

    [Fact]
    public void UninstallBuild_RemovesLeonidaDirAndInjectedFiles_KeepsGameAndRuntime()
    {
        using var tmp = new TempDir();
        string game = Path.Combine(tmp.Root, "game");
        Directory.CreateDirectory(Path.Combine(game, DirectLaunchSpec.LeonidaNetDirName, "Vodka"));
        Directory.CreateDirectory(Path.Combine(game, "D3D12"));
        File.WriteAllText(Path.Combine(game, DirectLaunchSpec.LeonidaNetDirName, "vodka.exe"), "build");
        File.WriteAllText(Path.Combine(game, "dxgi.dll"), "proxy");
        File.WriteAllText(Path.Combine(game, "install_mode.txt"), "coop");
        File.WriteAllText(Path.Combine(game, "menyooConfig.ini"), "cfg");
        File.WriteAllText(Path.Combine(game, "SDL3.dll"), "runtime");
        File.WriteAllText(Path.Combine(game, "D3D12", "D3D12Core.dll"), "runtime");
        File.WriteAllText(Path.Combine(game, "game_scarlett_master.exe"), "game");

        BuildUninstallResult result = BuildCleanup.UninstallBuild(game, profileFolder: null);

        Assert.False(Directory.Exists(Path.Combine(game, DirectLaunchSpec.LeonidaNetDirName)));
        Assert.False(File.Exists(Path.Combine(game, "dxgi.dll")));
        Assert.False(File.Exists(Path.Combine(game, "install_mode.txt")));
        Assert.False(File.Exists(Path.Combine(game, "menyooConfig.ini")));
        // Runtime-компоненты и файлы игры остаются (зависимости игры, переустановятся сами).
        Assert.True(File.Exists(Path.Combine(game, "SDL3.dll")));
        Assert.True(File.Exists(Path.Combine(game, "D3D12", "D3D12Core.dll")));
        Assert.True(File.Exists(Path.Combine(game, "game_scarlett_master.exe")));
        Assert.False(result.SavesRestored);
        Assert.Contains(Path.Combine(game, DirectLaunchSpec.LeonidaNetDirName), result.RemovedPaths);
    }

    [Fact]
    public void UninstallBuild_RestoresSavesFromLatestBackup_AndResetsMarker()
    {
        using var tmp = new TempDir();
        string game = Path.Combine(tmp.Root, "game");
        string profile = Path.Combine(tmp.Root, "profile");
        Directory.CreateDirectory(game);
        Directory.CreateDirectory(Path.Combine(game, SaveInstaller.SaveTargetRelativePath));
        File.WriteAllText(Path.Combine(game, SaveInstaller.SaveTargetRelativePath, "clean.sav"), "clean");

        // Два бэкапа: лексикографический порядок == хронологический, берём самый свежий.
        string backupRoot = Path.Combine(profile, ".before-leonidanet", "20260101-120000");
        string latest = Path.Combine(profile, ".before-leonidanet", "20260102-130000");
        Directory.CreateDirectory(Path.Combine(backupRoot, "sub"));
        File.WriteAllText(Path.Combine(backupRoot, "old.sav"), "old");
        Directory.CreateDirectory(Path.Combine(latest, "sub"));
        File.WriteAllText(Path.Combine(latest, "player.sav"), "new");
        File.WriteAllText(Path.Combine(latest, "sub", "nested.sav"), "new2");
        File.WriteAllText(Path.Combine(profile, SaveInstaller.InstalledMarkerFileName), "installed");

        BuildUninstallResult result = BuildCleanup.UninstallBuild(game, profile);

        Assert.True(result.SavesRestored);
        string saveTarget = Path.Combine(game, SaveInstaller.SaveTargetRelativePath);
        Assert.True(File.Exists(Path.Combine(saveTarget, "player.sav")));
        Assert.True(File.Exists(Path.Combine(saveTarget, "sub", "nested.sav")));
        Assert.False(File.Exists(Path.Combine(saveTarget, "clean.sav")));
        Assert.False(File.Exists(Path.Combine(saveTarget, "old.sav")));
        // Маркер сброшен; восстановленный бэкап удалён, старый — нет.
        Assert.False(File.Exists(Path.Combine(profile, SaveInstaller.InstalledMarkerFileName)));
        Assert.False(Directory.Exists(latest));
        Assert.True(Directory.Exists(backupRoot));
    }

    [Fact]
    public void UninstallBuild_Idempotent_WhenNothingInstalled()
    {
        using var tmp = new TempDir();
        string game = Path.Combine(tmp.Root, "game");
        Directory.CreateDirectory(game);
        File.WriteAllText(Path.Combine(game, "game_scarlett_master.exe"), "game");

        BuildUninstallResult first = BuildCleanup.UninstallBuild(game, profileFolder: null);
        BuildUninstallResult second = BuildCleanup.UninstallBuild(game, profileFolder: null);

        Assert.Empty(first.RemovedPaths);
        Assert.Empty(second.RemovedPaths);
        Assert.True(File.Exists(Path.Combine(game, "game_scarlett_master.exe")));
    }
}