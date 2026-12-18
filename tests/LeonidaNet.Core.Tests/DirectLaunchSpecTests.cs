namespace LeonidaNet.Core.Tests;

using LeonidaNet.Core.GameFolder;
using LeonidaNet.Core.Gpu;

/// <summary>§2: прямой запуск Vodka 0.7.7 без чужих лаунчеров.</summary>
public class DirectLaunchSpecTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void BuildArguments_Vodka077_RunExecuteConsolePattern()
    {
        // Фикс CLI vodka.exe 0.7.7: run --execute --console <series-s|series-x> game_scarlett_master.exe [-- -skipToIIS]
        // (--stream-budget <MB> только при выбранном бюджете VRAM > 0; WorkingDirectory = папка игры).
        var spec = new DirectLaunchSpec(ConsoleProfile.SeriesS);
        var args = spec.BuildArguments(@"C:\build\vodka.exe", @"C:\GTA6 209GB");

        Assert.Equal(
            new[]
            {
                "run",
                "--execute",
                "--console",
                "series-s",
                "game_scarlett_master.exe",
                "--",
                "-skipToIIS",
            },
            args);

        // Тумблер «Пропуск тюрьмы» выключен — «-- -skipToIIS» не добавляется.
        var argsNoSkip = new DirectLaunchSpec(ConsoleProfile.SeriesX, skipIntro: false)
            .BuildArguments(@"C:\build\vodka.exe", @"C:\GTA6 209GB");
        Assert.Equal(
            new[]
            {
                "run",
                "--execute",
                "--console",
                "series-x",
                "game_scarlett_master.exe",
            },
            argsNoSkip);
    }

    [Fact]
    public void BuildArguments_StreamBudget_OnlyWhenPositive()
    {
        // Бюджет VRAM > 0 — добавляем --stream-budget <MB> перед игровым exe.
        var withBudget = new DirectLaunchSpec(ConsoleProfile.SeriesS, streamBudgetMb: 1500)
            .BuildArguments(@"C:\build\vodka.exe", @"C:\GTA6");
        Assert.Equal(
            new[]
            {
                "run",
                "--execute",
                "--console",
                "series-s",
                "--stream-budget",
                "1500",
                "game_scarlett_master.exe",
                "--",
                "-skipToIIS",
            },
            withBudget);

        // Бюджет 0 или отрицательный — --stream-budget не добавляется.
        var zeroBudget = new DirectLaunchSpec(ConsoleProfile.SeriesS, streamBudgetMb: 0)
            .BuildArguments(@"C:\build\vodka.exe", @"C:\GTA6");
        Assert.DoesNotContain("--stream-budget", zeroBudget);

        var negativeBudget = new DirectLaunchSpec(ConsoleProfile.SeriesX, streamBudgetMb: -100)
            .BuildArguments(@"C:\build\vodka.exe", @"C:\GTA6");
        Assert.DoesNotContain("--stream-budget", negativeBudget);
    }

    [Fact]
    public void ResolveProfile_PrefsOverrideThenAutoByVram()
    {
        Assert.Equal(ConsoleProfile.SeriesX,
            DirectLaunchSpec.ResolveProfile("series-x", 4UL * 1024 * 1024 * 1024));
        Assert.Equal(ConsoleProfile.SeriesS,
            DirectLaunchSpec.ResolveProfile("series-s", 24UL * 1024 * 1024 * 1024));
        // null/мусор → авто по VRAM.
        Assert.Equal(ConsoleProfile.SeriesS,
            DirectLaunchSpec.ResolveProfile(null, 8UL * 1024 * 1024 * 1024));
        Assert.Equal(ConsoleProfile.SeriesX,
            DirectLaunchSpec.ResolveProfile("мусор", 12UL * 1024 * 1024 * 1024));
    }

    [Fact]
    public void FindRunnerExe_LocatesVodkaInBuildFolder()
    {
        Directory.CreateDirectory(Path.Combine(_temp.Root, "bin"));
        Assert.Null(DirectLaunchSpec.FindRunnerExe(_temp.Root));

        // Приоритет у bin\vodka.exe; затем vodka.exe в корне папки сборки.
        File.WriteAllText(Path.Combine(_temp.Root, "bin", "vodka.exe"), "x");
        File.WriteAllText(Path.Combine(_temp.Root, "vodka.exe"), "x");
        Assert.Equal(Path.Combine(_temp.Root, "bin", "vodka.exe"), DirectLaunchSpec.FindRunnerExe(_temp.Root));

        File.Delete(Path.Combine(_temp.Root, "bin", "vodka.exe"));
        Assert.Equal(Path.Combine(_temp.Root, "vodka.exe"), DirectLaunchSpec.FindRunnerExe(_temp.Root));
    }

    [Fact]
    public void FindRunnerExeIn_LeonidaNetVodkaSubdirThenGameRoot()
    {
        // 1) Стандартный layout: <папка игры>\_LeonidaNet\Vodka\vodka.exe.
        Directory.CreateDirectory(Path.Combine(_temp.Root, "_LeonidaNet", "Vodka"));
        File.WriteAllText(Path.Combine(_temp.Root, "_LeonidaNet", "Vodka", "vodka.exe"), "x");
        Assert.Equal(Path.Combine(_temp.Root, "_LeonidaNet", "Vodka", "vodka.exe"),
            DirectLaunchSpec.FindRunnerExeIn(_temp.Root, "vodka.exe"));

        // 2) Legacy (без подпапки Vodka): раннер в _LeonidaNet\vodka.exe.
        File.Delete(Path.Combine(_temp.Root, "_LeonidaNet", "Vodka", "vodka.exe"));
        Directory.Delete(Path.Combine(_temp.Root, "_LeonidaNet", "Vodka"));
        File.WriteAllText(Path.Combine(_temp.Root, "_LeonidaNet", "vodka.exe"), "x");
        Assert.Equal(Path.Combine(_temp.Root, "_LeonidaNet", "vodka.exe"),
            DirectLaunchSpec.FindRunnerExeIn(_temp.Root, "vodka.exe"));

        // 3) Legacy (без _LeonidaNet): раннер в корне папки игры.
        Directory.Delete(Path.Combine(_temp.Root, "_LeonidaNet"), recursive: true);
        File.WriteAllText(Path.Combine(_temp.Root, "vodka.exe"), "x");
        Assert.Equal(Path.Combine(_temp.Root, "vodka.exe"),
            DirectLaunchSpec.FindRunnerExeIn(_temp.Root, "vodka.exe"));

        // Нет раннера → null (лаунчер покажет «сначала нажмите Скачать»).
        File.Delete(Path.Combine(_temp.Root, "vodka.exe"));
        Assert.Null(DirectLaunchSpec.FindRunnerExeIn(_temp.Root, "sixmoon.exe"));

        // GetBuildDir: <папка игры>\_LeonidaNet\Vodka.
        Assert.Equal(Path.Combine(_temp.Root, "_LeonidaNet", "Vodka"), DirectLaunchSpec.GetBuildDir(_temp.Root));
    }
}