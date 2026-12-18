namespace LeonidaNet.Core.Tests;

using LeonidaNet.Core.GameFolder;
using LeonidaNet.Core.Saves;

/// <summary>«🗑 Удалить сборку и мод» + чистка корневого мусора: полная зачистка корня игры,
/// защита родных файлов GTA 6, снятие ReadOnly, изоляция _LeonidaNet, restore сейвов.</summary>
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
    public void UninstallBuild_PurgesBuildModAndRuntime_KeepsNativeGameFiles()
    {
        using var tmp = new TempDir();
        string game = Path.Combine(tmp.Root, "game");
        // Сборка, карантин, папки мода/runtime и внедрённые файлы — всё сносится целиком.
        Directory.CreateDirectory(Path.Combine(game, DirectLaunchSpec.LeonidaNetDirName, "Vodka"));
        Directory.CreateDirectory(Path.Combine(game, ".leonidanet-quarantine"));
        Directory.CreateDirectory(Path.Combine(game, "addons"));
        Directory.CreateDirectory(Path.Combine(game, "menyooStuff", "potholes"));
        Directory.CreateDirectory(Path.Combine(game, "D3D12"));
        Directory.CreateDirectory(Path.Combine(game, "dlss"));
        File.WriteAllText(Path.Combine(game, DirectLaunchSpec.LeonidaNetDirName, "vodka.exe"), "build");
        File.WriteAllText(Path.Combine(game, ".leonidanet-quarantine", "stray.dll"), "stray");
        File.WriteAllText(Path.Combine(game, "dxgi.dll"), "proxy");
        File.WriteAllText(Path.Combine(game, "install_mode.txt"), "coop");
        File.WriteAllText(Path.Combine(game, "menyooConfig.ini"), "cfg");
        File.WriteAllText(Path.Combine(game, "SDL3.dll"), "runtime");
        File.WriteAllText(Path.Combine(game, "vodka.exe"), "legacy-runner");
        File.WriteAllText(Path.Combine(game, "D3D12", "D3D12Core.dll"), "runtime");
        File.WriteAllText(Path.Combine(game, ".vodka-install.lock"), "lock");
        // Родные файлы и папки GTA 6 — СТРОГО не трогаем.
        File.WriteAllText(Path.Combine(game, "game_scarlett_master.exe"), "game");
        File.WriteAllText(Path.Combine(game, "stream.rpf"), "rpf");
        Directory.CreateDirectory(Path.Combine(game, "data", "7952987A"));
        File.WriteAllText(Path.Combine(game, "data", "7952987A", "cache.bin"), "native");
        Directory.CreateDirectory(Path.Combine(game, "pack"));
        File.WriteAllText(Path.Combine(game, "pack", "item.bin"), "native");

        BuildUninstallResult result = BuildCleanup.UninstallBuild(game, profileFolder: null);

        Assert.False(Directory.Exists(Path.Combine(game, DirectLaunchSpec.LeonidaNetDirName)));
        Assert.False(Directory.Exists(Path.Combine(game, ".leonidanet-quarantine")));
        Assert.False(Directory.Exists(Path.Combine(game, "addons")));
        Assert.False(Directory.Exists(Path.Combine(game, "menyooStuff")));
        Assert.False(Directory.Exists(Path.Combine(game, "D3D12")));
        Assert.False(Directory.Exists(Path.Combine(game, "dlss")));
        Assert.False(File.Exists(Path.Combine(game, "dxgi.dll")));
        Assert.False(File.Exists(Path.Combine(game, "install_mode.txt")));
        Assert.False(File.Exists(Path.Combine(game, "menyooConfig.ini")));
        Assert.False(File.Exists(Path.Combine(game, "SDL3.dll")));
        Assert.False(File.Exists(Path.Combine(game, "vodka.exe")));
        Assert.False(File.Exists(Path.Combine(game, ".vodka-install.lock")));
        // Родные файлы и папки GTA 6 СТРОГО не тронуты.
        Assert.True(File.Exists(Path.Combine(game, "game_scarlett_master.exe")));
        Assert.True(File.Exists(Path.Combine(game, "stream.rpf")));
        Assert.True(File.Exists(Path.Combine(game, "data", "7952987A", "cache.bin")));
        Assert.True(File.Exists(Path.Combine(game, "pack", "item.bin")));
        Assert.False(result.SavesRestored);
        Assert.Contains(Path.Combine(game, DirectLaunchSpec.LeonidaNetDirName), result.RemovedPaths);
    }

    [Fact]
    public void CleanupRootJunk_PurgesFullList_KeepsNativeGameFiles()
    {
        using var tmp = new TempDir();
        string game = Path.Combine(tmp.Root, "game");
        string[] purgeDirs = ["addons", "bins", "config", "licenses", "scripts", "shader-replace", "relay"];
        // SDL3.dll — минимальный набор загрузчика: CleanupRootJunk его НЕ удаляет (см. AllowedRootFiles).
        string[] purgeFiles =
        [
            "vodka-launcher.exe", "menyoo-preview.exe", "bindings.ini", "LICENSE",
            "sdl3-license.txt", "README.md", "README", "asset-policy.md",
            "Install-Menyoo.bat", "Uninstall-Menyoo.bat", "Update-Menyoo.bat",
        ];
        foreach (string dir in purgeDirs)
            Directory.CreateDirectory(Path.Combine(game, dir));
        foreach (string file in purgeFiles)
            File.WriteAllText(Path.Combine(game, file), "junk");
        // Родные файлы GTA 6: точные имена, расширения, префиксы + папки data\ и pack\.
        File.WriteAllText(Path.Combine(game, "game_scarlett_master.exe"), "game");
        File.WriteAllText(Path.Combine(game, "appxmanifest.xml"), "manifest");
        File.WriteAllText(Path.Combine(game, "Catalog000.bin"), "catalog");
        File.WriteAllText(Path.Combine(game, "MicrosoftGame.Config"), "config");
        File.WriteAllText(Path.Combine(game, "microsoft_gameconfig.bin"), "gc");
        File.WriteAllText(Path.Combine(game, "resources.pri"), "pri");
        File.WriteAllText(Path.Combine(game, "layout_ui.xml"), "layout");
        File.WriteAllText(Path.Combine(game, "xbs_core.bin"), "xbs");
        File.WriteAllText(Path.Combine(game, "video.xvd"), "xvd");
        File.WriteAllText(Path.Combine(game, "chunk.parts"), "parts");
        File.WriteAllText(Path.Combine(game, "meta.alignmentchunk"), "alignment");
        Directory.CreateDirectory(Path.Combine(game, "data", "7952987A", "saves"));
        File.WriteAllText(Path.Combine(game, "data", "7952987A", "saves", "player.sav"), "save");
        Directory.CreateDirectory(Path.Combine(game, "pack"));
        File.WriteAllText(Path.Combine(game, "pack", "item.bin"), "native");

        BuildCleanup.CleanupRootJunk(game);

        foreach (string dir in purgeDirs)
            Assert.False(Directory.Exists(Path.Combine(game, dir)), dir + " должен быть удалён");
        foreach (string file in purgeFiles)
            Assert.False(File.Exists(Path.Combine(game, file)), file + " должен быть удалён");
        // Родные файлы GTA 6 СТРОГО не тронуты.
        Assert.True(File.Exists(Path.Combine(game, "game_scarlett_master.exe")));
        Assert.True(File.Exists(Path.Combine(game, "appxmanifest.xml")));
        Assert.True(File.Exists(Path.Combine(game, "Catalog000.bin")));
        Assert.True(File.Exists(Path.Combine(game, "MicrosoftGame.Config")));
        Assert.True(File.Exists(Path.Combine(game, "microsoft_gameconfig.bin")));
        Assert.True(File.Exists(Path.Combine(game, "resources.pri")));
        Assert.True(File.Exists(Path.Combine(game, "layout_ui.xml")));
        Assert.True(File.Exists(Path.Combine(game, "xbs_core.bin")));
        Assert.True(File.Exists(Path.Combine(game, "video.xvd")));
        Assert.True(File.Exists(Path.Combine(game, "chunk.parts")));
        Assert.True(File.Exists(Path.Combine(game, "meta.alignmentchunk")));
        Assert.True(File.Exists(Path.Combine(game, "data", "7952987A", "saves", "player.sav")));
        Assert.True(File.Exists(Path.Combine(game, "pack", "item.bin")));
    }

    [Fact]
    public void CleanupRootJunk_RemovesReadOnlyFilesAndTrees()
    {
        using var tmp = new TempDir();
        string game = Path.Combine(tmp.Root, "game");
        Directory.CreateDirectory(game);
        // ReadOnly .lock-файл и дерево addons с ReadOnly-вложениями — должны удаляться.
        string lockFile = Path.Combine(game, ".vodka-install.lock");
        File.WriteAllText(lockFile, "lock");
        File.SetAttributes(lockFile, FileAttributes.ReadOnly);

        string tree = Path.Combine(game, "addons", "inner");
        Directory.CreateDirectory(tree);
        File.WriteAllText(Path.Combine(tree, "plan.txt"), "junk");
        // Минимальный набор загрузчика — переживает чистку корневого мусора.
        File.WriteAllText(Path.Combine(game, "dxgi.dll"), "proxy");
        File.SetAttributes(Path.Combine(tree, "plan.txt"), FileAttributes.ReadOnly);
        File.SetAttributes(tree, FileAttributes.ReadOnly);
        File.SetAttributes(Path.Combine(game, "addons"), FileAttributes.ReadOnly);

        List<string> removed = BuildCleanup.CleanupRootJunk(game);

        Assert.False(File.Exists(lockFile));
        Assert.False(Directory.Exists(Path.Combine(game, "addons")));
        Assert.True(File.Exists(Path.Combine(game, "dxgi.dll")));
        Assert.Contains(lockFile, removed);
    }

    [Fact]
    public void CleanupRootJunk_KeepsMinimalLoaderSet_AndRemovesBuildJunk()
    {
        using var tmp = new TempDir();
        string game = Path.Combine(tmp.Root, "game");
        Directory.CreateDirectory(game);

        // Минимальный набор загрузчика — ЕДИНСТВЕННОЕ, что остаётся в корне после чистки.
        foreach (string file in BuildCleanup.AllowedRootFiles)
            File.WriteAllText(Path.Combine(game, file), "loader");
        foreach (string dir in BuildCleanup.AllowedRootDirectories.Concat(["data", "pack"]))
            Directory.CreateDirectory(Path.Combine(game, dir));
        File.WriteAllText(Path.Combine(game, "menyooStuff", "auto_join.json"), "{}");

        // Мусор корня из архивов сборки/мода — удаляется целиком.
        Directory.CreateDirectory(Path.Combine(game, "addons", "inner"));
        Directory.CreateDirectory(Path.Combine(game, "bins"));
        Directory.CreateDirectory(Path.Combine(game, "config"));
        Directory.CreateDirectory(Path.Combine(game, "licenses"));
        Directory.CreateDirectory(Path.Combine(game, "scripts"));
        Directory.CreateDirectory(Path.Combine(game, "shader-replace"));
        Directory.CreateDirectory(Path.Combine(game, ".leonidanet-quarantine"));
        File.WriteAllText(Path.Combine(game, "addons", "inner", "x.dll"), "junk");
        File.WriteAllText(Path.Combine(game, "vodka.exe"), "runner");
        File.WriteAllText(Path.Combine(game, "README.md"), "doc");
        File.WriteAllText(Path.Combine(game, "CHANGELOG.md"), "log");
        File.WriteAllText(Path.Combine(game, "setup.bat"), "echo hi");

        BuildCleanup.CleanupRootJunk(game);

        foreach (string file in BuildCleanup.AllowedRootFiles)
            Assert.True(File.Exists(Path.Combine(game, file)), file + " — набор загрузчика должен пережить чистку");
        foreach (string dir in BuildCleanup.AllowedRootDirectories.Concat(["data", "pack"]))
            Assert.True(Directory.Exists(Path.Combine(game, dir)), dir);
        Assert.True(File.Exists(Path.Combine(game, "menyooStuff", "auto_join.json")));
        Assert.False(Directory.Exists(Path.Combine(game, "addons")));
        Assert.False(Directory.Exists(Path.Combine(game, "bins")));
        Assert.False(Directory.Exists(Path.Combine(game, "config")));
        Assert.False(Directory.Exists(Path.Combine(game, "licenses")));
        Assert.False(Directory.Exists(Path.Combine(game, "scripts")));
        Assert.False(Directory.Exists(Path.Combine(game, "shader-replace")));
        Assert.False(Directory.Exists(Path.Combine(game, ".leonidanet-quarantine")));
        Assert.False(File.Exists(Path.Combine(game, "vodka.exe")));
        Assert.False(File.Exists(Path.Combine(game, "README.md")));
        Assert.False(File.Exists(Path.Combine(game, "CHANGELOG.md")));
        Assert.False(File.Exists(Path.Combine(game, "setup.bat")));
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

    [Fact]
    public void DeleteTempArtifacts_RemovesPartAndTmp_KeepsNativeParts()
    {
        using var tmp = new TempDir();
        string game = Path.Combine(tmp.Root, "game");
        Directory.CreateDirectory(Path.Combine(game, DirectLaunchSpec.LeonidaNetDirName, "Vodka"));

        // Остатки загрузок: ".part-<guid>" (BuildDownloader) и "*.tmp" (стейджинг компонентов).
        string part = Path.Combine(game, DirectLaunchSpec.LeonidaNetDirName, "Vodka", "vodka.zip.part-abc123def456");
        string stagedTmp = Path.Combine(game, DirectLaunchSpec.LeonidaNetDirName, "Vodka", "staging.tmp");
        string rootPart = Path.Combine(game, "asset.part-999");
        // Родной файл GTA 6 (*.parts!) — СТРОГО не временный, не трогаем.
        string nativeParts = Path.Combine(game, "chunk.parts");
        File.WriteAllText(part, "partial");
        File.WriteAllText(stagedTmp, "staging");
        File.WriteAllText(rootPart, "partial");
        File.WriteAllText(nativeParts, "native");

        List<string> removed = BuildCleanup.DeleteTempArtifacts(game);

        Assert.False(File.Exists(part));
        Assert.False(File.Exists(stagedTmp));
        Assert.False(File.Exists(rootPart));
        Assert.True(File.Exists(nativeParts), "*.parts — родной файл GTA 6, не должен удаляться");
        Assert.Contains(part, removed);
        Assert.Contains(stagedTmp, removed);
        Assert.Contains(rootPart, removed);
    }

    [Fact]
    public void DeleteTempArtifacts_LockedFile_RetriesAndDoesNotThrow()
    {
        using var tmp = new TempDir();
        string game = Path.Combine(tmp.Root, "game");
        Directory.CreateDirectory(game);

        // Занятый .part-файл (хэндл без FileShare): чистка best-effort — 3 ретрая с задержкой,
        // затем исключение НЕ бросается, файл остаётся.
        string locked = Path.Combine(game, "vodka.zip.part-locked000");
        File.WriteAllText(locked, "partial");
        using var handle = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        Exception? exception = Record.Exception(() => BuildCleanup.DeleteTempArtifacts(game));

        Assert.Null(exception);
        Assert.True(File.Exists(locked));
    }

    [Fact]
    public void UninstallBuild_RemovesLockedPartAfterRetries_WhenReleased()
    {
        using var tmp = new TempDir();
        string game = Path.Combine(tmp.Root, "game");
        string buildDir = Path.Combine(game, DirectLaunchSpec.LeonidaNetDirName, "Vodka");
        Directory.CreateDirectory(buildDir);

        // Занятый .part внутри _LeonidaNet\Vodka: UninstallBuild ретраит удаление папки
        // (3 × 300 мс); хэндл закрываем до вызова — папка должна удалиться целиком.
        string part = Path.Combine(buildDir, "vodka.zip.part-busy");
        File.WriteAllText(part, "partial");
        using (var handle = new FileStream(part, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            // Хэндл закрыт на выходе из using — до UninstallBuild файл уже свободен.
            Assert.True(File.Exists(part));
        }

        BuildUninstallResult result = BuildCleanup.UninstallBuild(game, profileFolder: null);

        Assert.False(Directory.Exists(Path.Combine(game, DirectLaunchSpec.LeonidaNetDirName)));
        Assert.Contains(Path.Combine(game, DirectLaunchSpec.LeonidaNetDirName), result.RemovedPaths);
    }

    [Fact]
    public void UninstallBuild_RemovesLastFourFiles_AnyCaseAnyExtension()
    {
        using var tmp = new TempDir();
        string game = Path.Combine(tmp.Root, "game");
        Directory.CreateDirectory(game);
        // Последние 4 файла архивов Menyoo/Vodka в разных регистрах и с любым расширением
        // (или без него) — «🗑 Удалить сборку и мод» обязан снести ВСЕ варианты.
        string[] leftovers =
        [
            "Install-Menyoo.bat", "install-menyoo", "Uninstall-Menyoo.BAT",
            "update-menyoo", "UPDATE-MENYOO.BAT", "README", "Readme.txt",
        ];
        foreach (string file in leftovers)
            File.WriteAllText(Path.Combine(game, file), "junk");
        // Родной файл GTA 6 — СТРОГО не трогаем.
        File.WriteAllText(Path.Combine(game, "game_scarlett_master.exe"), "game");

        BuildUninstallResult result = BuildCleanup.UninstallBuild(game, profileFolder: null);

        foreach (string file in leftovers)
        {
            string path = Path.Combine(game, file);
            Assert.False(File.Exists(path), file + " должен быть удалён");
            Assert.Contains(result.RemovedPaths, p =>
                string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        }
        Assert.True(File.Exists(Path.Combine(game, "game_scarlett_master.exe")));
    }
}