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

    /// <summary>Изолированный каталог скачанных сборок внутри папки игры.</summary>
    public const string LeonidaNetDirName = "_LeonidaNet";

    /// <summary>Подпапки _LeonidaNet: сборка раннера / файлы Menyoo Co-Op.</summary>
    public const string VodkaSubDir = "Vodka";
    public const string LarpSubDir = "LarpCity";
    public const string MenyooSubDir = "Menyoo";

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

    /// <summary>Стандартная папка сборки раннера: &lt;gameFolder&gt;\_LeonidaNet\{Vodka,LarpCity}.</summary>
    public static string GetBuildDir(string gameFolder, bool vodka)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameFolder);
        return Path.Combine(gameFolder.TrimEnd('\\', '/'), LeonidaNetDirName, vodka ? VodkaSubDir : LarpSubDir);
    }

    /// <summary>
    /// Найти исполняемый файл раннера для папки игры: сначала стандартный layout
    /// &lt;gameFolder&gt;\_LeonidaNet\{Vodka,LarpCity}\(bin\)\&lt;runnerExeName&gt;, затем legacy-locations
    /// (корень папки игры и родительская папка сборки). null — раннер не установлен.
    /// </summary>
    public static string? FindRunnerExeIn(string gameFolder, string runnerExeName)
    {
        if (string.IsNullOrWhiteSpace(gameFolder) || string.IsNullOrWhiteSpace(runnerExeName)
            || !Directory.Exists(gameFolder))
            return null;

        // 1) Стандартный layout: _LeonidaNet\Vodka и _LeonidaNet\LarpCity (корень + bin).
        foreach (string sub in new[] { VodkaSubDir, LarpSubDir })
        {
            string baseDir = Path.Combine(gameFolder, LeonidaNetDirName, sub);
            foreach (string candidate in new[]
            {
                Path.Combine(baseDir, runnerExeName),
                Path.Combine(baseDir, "bin", runnerExeName),
            })
            {
                if (File.Exists(candidate))
                    return candidate;
            }
        }

        // 2) Legacy: корень папки игры и родительская папка сборки (корень + bin).
        foreach (string baseDir in new[]
        {
            gameFolder,
            Directory.GetParent(gameFolder.TrimEnd('\\'))?.FullName ?? string.Empty,
        })
        {
            if (string.IsNullOrEmpty(baseDir) || !Directory.Exists(baseDir))
                continue;
            foreach (string candidate in new[]
            {
                Path.Combine(baseDir, runnerExeName),
                Path.Combine(baseDir, "bin", runnerExeName),
            })
            {
                if (File.Exists(candidate))
                    return candidate;
            }
        }
        return null;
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