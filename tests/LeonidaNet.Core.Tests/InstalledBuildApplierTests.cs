namespace LeonidaNet.Core.Tests;

using LeonidaNet.Core.GameFolder;
using LeonidaNet.Core.StrictCoOp;

/// <summary>«Подкладка» Co-Op файлов в папку готовой сборки Vodka.</summary>
public class InstalledBuildApplierTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void ApplyCoop_CopiesAddonAndWritesInstallMode()
    {
        string game = Path.Combine(_temp.Root, "game");
        string source = Path.Combine(_temp.Root, "source");
        Directory.CreateDirectory(game);
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "LeonidaNet_Addon.dll"), "addon-bytes");

        IReadOnlyList<string> applied = InstalledBuildApplier.ApplyCoop(game, source);

        Assert.Contains("LeonidaNet_Addon.dll", applied);
        Assert.True(File.Exists(Path.Combine(game, "LeonidaNet_Addon.dll")));
        Assert.Equal("addon-bytes", File.ReadAllText(Path.Combine(game, "LeonidaNet_Addon.dll")));
        // Строгий online-режим: install_mode.txt записан.
        string installMode = Path.Combine(game, StrictCoOpConfig.InstallModeFileName);
        Assert.True(File.Exists(installMode));
        Assert.Contains(StrictCoOpConfig.OnlineMode, File.ReadAllText(installMode));
    }

    [Fact]
    public void ApplyCoop_MissingSourceFiles_StillWritesInstallMode()
    {
        string game = Path.Combine(_temp.Root, "game2");
        string source = Path.Combine(_temp.Root, "source2");
        Directory.CreateDirectory(game);
        Directory.CreateDirectory(source);

        IReadOnlyList<string> applied = InstalledBuildApplier.ApplyCoop(game, source);

        // Файлов мода нет — привязка всё равно включает online-режим.
        Assert.Contains(StrictCoOpConfig.InstallModeFileName, applied);
        Assert.True(File.Exists(Path.Combine(game, StrictCoOpConfig.InstallModeFileName)));
    }

    [Fact]
    public void ApplyCoop_MissingGameFolder_Throws()
    {
        string source = Path.Combine(_temp.Root, "src3");
        Directory.CreateDirectory(source);

        Assert.Throws<DirectoryNotFoundException>(
            () => InstalledBuildApplier.ApplyCoop(Path.Combine(_temp.Root, "nope"), source));
    }

    [Fact]
    public void ApplyCoop_CopiesLoaderWhitelistFiles_IntoGameRoot()
    {
        string game = Path.Combine(_temp.Root, "game-wl");
        string source = Path.Combine(_temp.Root, "source-wl");
        Directory.CreateDirectory(game);
        Directory.CreateDirectory(source);
        // Минимальный набор загрузчика — единственное, что копируется в корень игры.
        foreach (string name in new[] { "dxgi.dll", "menyooConfig.ini", "addon.ini", "SDL3.dll", "LeonidaNet_Addon.dll" })
            File.WriteAllText(Path.Combine(source, name), "bytes:" + name);

        InstalledBuildApplier.ApplyCoop(game, source);

        foreach (string name in new[] { "dxgi.dll", "menyooConfig.ini", "addon.ini", "SDL3.dll", "LeonidaNet_Addon.dll" })
        {
            string target = Path.Combine(game, name);
            Assert.True(File.Exists(target), name);
            Assert.Equal("bytes:" + name, File.ReadAllText(target));
        }
    }

    [Fact]
    public void ApplyCoop_RoutesBuildJunkIntoLeonidaNet_NotGameRoot()
    {
        string game = Path.Combine(_temp.Root, "game-junk");
        string source = Path.Combine(_temp.Root, "source-junk");
        Directory.CreateDirectory(game);
        Directory.CreateDirectory(source);
        // Имена сборки/мода в исходной директории — строго в _LeonidaNet\, в корень — никогда.
        File.WriteAllText(Path.Combine(source, "vodka.exe"), "runner");
        File.WriteAllText(Path.Combine(source, "README.md"), "doc");
        File.WriteAllText(Path.Combine(source, "setup.bat"), "echo hi");
        Directory.CreateDirectory(Path.Combine(source, "addons", "inner"));
        File.WriteAllText(Path.Combine(source, "addons", "inner", "x.dll"), "junk");

        InstalledBuildApplier.ApplyCoop(game, source);

        string leonida = Path.Combine(game, DirectLaunchSpec.LeonidaNetDirName);
        Assert.True(File.Exists(Path.Combine(leonida, "vodka.exe")));
        Assert.True(File.Exists(Path.Combine(leonida, "README.md")));
        Assert.True(File.Exists(Path.Combine(leonida, "setup.bat")));
        Assert.True(File.Exists(Path.Combine(leonida, "addons", "inner", "x.dll")));
        // В корне игры мусора не осталось.
        Assert.False(File.Exists(Path.Combine(game, "vodka.exe")));
        Assert.False(File.Exists(Path.Combine(game, "README.md")));
        Assert.False(File.Exists(Path.Combine(game, "setup.bat")));
        Assert.False(Directory.Exists(Path.Combine(game, "addons")));
    }

    [Fact]
    public void ApplyCoop_CleansGameRootJunk_AfterApply()
    {
        string game = Path.Combine(_temp.Root, "game-clean");
        string source = Path.Combine(_temp.Root, "source-clean");
        Directory.CreateDirectory(game);
        Directory.CreateDirectory(source);
        // Existing root junk must be purged automatically after the coop overlay.
        Directory.CreateDirectory(Path.Combine(game, "examples"));
        File.WriteAllText(Path.Combine(game, "examples", "demo.txt"), "junk");
        File.WriteAllText(Path.Combine(game, "SHA256SUMS"), "sums");
        File.WriteAllText(Path.Combine(game, "game_scarlett_master.exe"), "game");

        InstalledBuildApplier.ApplyCoop(game, source);

        Assert.False(Directory.Exists(Path.Combine(game, "examples")));
        Assert.False(File.Exists(Path.Combine(game, "SHA256SUMS")));
        Assert.True(File.Exists(Path.Combine(game, "game_scarlett_master.exe")));
    }

    [Fact]
    public void ApplyCoop_LeavesOnlyMinimalLoaderSetInGameRoot()
    {
        string game = Path.Combine(_temp.Root, "game-final");
        string source = Path.Combine(_temp.Root, "source-final");
        Directory.CreateDirectory(game);
        Directory.CreateDirectory(source);
        // «Распакованный» архив сборки: набор загрузчика + ВЕСЬ мусор архива.
        File.WriteAllText(Path.Combine(source, "LeonidaNet_Addon.dll"), "addon");
        File.WriteAllText(Path.Combine(source, "vodka.exe"), "runner");
        File.WriteAllText(Path.Combine(source, "README"), "read");
        File.WriteAllText(Path.Combine(source, "README.md"), "doc");
        File.WriteAllText(Path.Combine(source, "LICENSE"), "lic");
        File.WriteAllText(Path.Combine(source, "setup.bat"), "echo hi");
        Directory.CreateDirectory(Path.Combine(source, "addons", "inner"));
        File.WriteAllText(Path.Combine(source, "addons", "inner", "x.dll"), "junk");
        Directory.CreateDirectory(Path.Combine(source, "bins"));
        File.WriteAllText(Path.Combine(source, "bins", "b.dat"), "junk");
        Directory.CreateDirectory(Path.Combine(source, "scripts"));
        File.WriteAllText(Path.Combine(source, "scripts", "init.lua"), "script");
        // Родной файл игры — выживает всегда.
        File.WriteAllText(Path.Combine(game, "game_scarlett_master.exe"), "game");

        InstalledBuildApplier.ApplyCoop(game, source);

        // Мусор архива (README/LICENSE/vodka.exe/addons/bins/scripts/*.bat) — ТОЛЬКО в _LeonidaNet\.
        string leonida = Path.Combine(game, DirectLaunchSpec.LeonidaNetDirName);
        Assert.True(File.Exists(Path.Combine(leonida, "vodka.exe")));
        Assert.True(File.Exists(Path.Combine(leonida, "README")));
        Assert.True(File.Exists(Path.Combine(leonida, "README.md")));
        Assert.True(File.Exists(Path.Combine(leonida, "LICENSE")));
        Assert.True(File.Exists(Path.Combine(leonida, "setup.bat")));
        Assert.True(File.Exists(Path.Combine(leonida, "addons", "inner", "x.dll")));
        Assert.True(File.Exists(Path.Combine(leonida, "bins", "b.dat")));
        Assert.True(File.Exists(Path.Combine(leonida, "scripts", "init.lua")));

        // В корне игры — ни одного лишнего файла: перечисляем ВСЕ записи корня и сверяем
        // с допустимым набором (минимальный загрузчик + _LeonidaNet + родные файлы игры).
        string[] rootEntries = Directory.GetFileSystemEntries(game).Select(Path.GetFileName).ToArray();
        foreach (string entry in rootEntries)
        {
            bool allowed =
                string.Equals(entry, DirectLaunchSpec.LeonidaNetDirName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(entry, "game_scarlett_master.exe", StringComparison.OrdinalIgnoreCase) ||
                BuildCleanup.AllowedRootFiles.Contains(entry!, StringComparer.OrdinalIgnoreCase);
            Assert.True(allowed, $"Лишний файл в корне игры после установки: {entry}");
        }
        // Набор загрузчика на месте (аддон + маркер online-режима).
        Assert.Contains("LeonidaNet_Addon.dll", rootEntries);
        Assert.Contains(StrictCoOpConfig.InstallModeFileName, rootEntries);
    }
}