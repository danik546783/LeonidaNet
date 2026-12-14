namespace LeonidaNet.Core.GameFolder;

using LeonidaNet.Core.Gpu;

/// <summary>
/// Прямой запуск игры без чужих лаунчеров: паттерн из bin\launch.ps1 сборок LarpCity/Vodka
/// и _ref_repos/revived-mp/launcher/src/larp.rs:
///   larp.exe run "&lt;папка игры&gt;\game_scarlett_master.exe" --execute --console series-s|x -- -skipToIIS
/// Профиль консоли (Series S/X) передаётся аргументом '--console', а не через options.ini.
/// </summary>
public sealed class DirectLaunchSpec
{
    /// <summary>Имя исполняемого файла игры в папке LarpCity/Vodka.</summary>
    public const string GameExeName = "game_scarlett_master.exe";

    /// <summary>Исполняемый файл раннера в папке сборки.</summary>
    public const string LarpExeName = "larp.exe";
    public const string VodkaExeName = "vodka.exe";

    /// <summary>Профиль консоли ('series-s' / 'series-x').</summary>
    public string Console { get; }

    /// <summary>Пропуск заставки (-skipToIIS) — по умолчанию да.</summary>
    public bool SkipIntro { get; }

    public DirectLaunchSpec(ConsoleProfile console, bool skipIntro = true)
    {
        Console = NvProfileAdvisor.ConsoleArgument(console);
        SkipIntro = skipIntro;
    }

    /// <summary>Собрать профиль консоли из prefs ('series-s'/'series-x'); null/мусор → авто по VRAM.</summary>
    public static ConsoleProfile ResolveProfile(string? prefsValue, ulong vramBytes)
    {
        if (string.Equals(prefsValue, "series-x", StringComparison.OrdinalIgnoreCase))
            return ConsoleProfile.SeriesX;
        if (string.Equals(prefsValue, "series-s", StringComparison.OrdinalIgnoreCase))
            return ConsoleProfile.SeriesS;
        return NvProfileAdvisor.DefaultConsoleProfile(vramBytes);
    }

    /// <summary>
    /// Полный аргумент-лист запуска. RunnerExe — bin\larp.exe или bin\vodka.exe (vodka.exe принимает
    /// те же команды larp); gameFolder — папка с game_scarlett_master.exe.
    /// </summary>
    public IReadOnlyList<string> BuildArguments(string runnerExePath, string gameFolder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runnerExePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(gameFolder);

        string gameExe = Path.Combine(gameFolder.TrimEnd('\\', '/'), GameExeName);
        var args = new List<string>
        {
            "run",
            gameExe,
            "--execute",
            "--console", Console,
            "--",
        };
        if (SkipIntro)
            args.Add("-skipToIIS");
        return args;
    }

    /// <summary>Найти исполняемый файл раннера в папке сборки (larp.exe/bin\larp.exe, vodka.exe/bin\vodka.exe).</summary>
    public static string? FindRunnerExe(string buildFolder)
    {
        if (string.IsNullOrWhiteSpace(buildFolder) || !Directory.Exists(buildFolder))
            return null;

        foreach (string candidate in new[]
        {
            Path.Combine(buildFolder, @"bin", LarpExeName),
            Path.Combine(buildFolder, LarpExeName),
            Path.Combine(buildFolder, @"bin", VodkaExeName),
            Path.Combine(buildFolder, VodkaExeName),
        })
        {
            if (File.Exists(candidate))
                return candidate;
        }
        return null;
    }
}