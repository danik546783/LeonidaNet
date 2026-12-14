namespace LeonidaNet.Core.Tests;

using LeonidaNet.Core.GameFolder;
using LeonidaNet.Core.StrictCoOp;

/// <summary>«Подкладка» Co-Op файлов в папку готовой сборки LarpCity/Vodka.</summary>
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
}