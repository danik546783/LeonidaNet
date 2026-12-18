namespace LeonidaNet.Core.GameFolder;

using LeonidaNet.Core.Gpu;

/// <summary>
/// Прямой запуск игры без чужих лаунчеров (фикс «код 1» от vodka.exe, подтверждён 2026-12-18):
///   vodka.exe game_scarlett_master.exe [-skipToIIS]
/// WorkingDirectory ВСЕГДА задаётся корнем папки GTA 6 (там лежит game_scarlett_master.exe) —
/// раннер резолвит относительно него игровой exe, SDL3.dll, dlss\ и *.rpf. Длинный рецепт
/// «run <путь> --execute --console series-s|x -- -skipToIIS» текущая сборка Vodka не поддерживает
/// и возвращает exit code 1. Профиль консоли (Series S/X) фиксируется в prefs.json
/// и применяется командой «vodka.exe nvprofile» (см. EnsureVramProfileAsync).
/// </summary>
public sealed class DirectLaunchSpec
{
    /// <summary>Имя исполняемого файла игры в папке сборки.</summary>
    public const string GameExeName = "game_scarlett_master.exe";

    /// <summary>Исполняемый файл раннера в папке сборки (Vodka — единственный официальный раннер).</summary>
    public const string VodkaExeName = "vodka.exe";

    /// <summary>Изолированный каталог скачанных сборок внутри папки игры.</summary>
    public const string LeonidaNetDirName = "_LeonidaNet";

    /// <summary>Подпапки _LeonidaNet: сборка раннера / файлы Menyoo Co-Op.</summary>
    public const string VodkaSubDir = "Vodka";
    public const string MenyooSubDir = "Menyoo";

    /// <summary>Профиль консоли ('series-s' / 'series-x').</summary>
    public string Console { get; }

    /// <summary>Пропуск заставки (-skipToIIS) — по тумблеру «Пропуск тюрьмы» в UI.</summary>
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
    /// Полный аргумент-лист запуска: «game_scarlett_master.exe [-skipToIIS]».
    /// Игровой exe передаётся ИМЕНЕМ — вызывающий обязан задать
    /// WorkingDirectory = корень папки GTA 6 (gameRoot), где лежит game_scarlett_master.exe;
    /// раннер резолвит его и игровые ассеты относительно этого каталога.
    /// RunnerExe — bin\vodka.exe или vodka.exe (vodka.exe принимает те же команды larp).
    /// </summary>
    public IReadOnlyList<string> BuildArguments(string runnerExePath, string gameFolder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runnerExePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(gameFolder);

        // Короткий рецепт (фикс «код 1»): vodka.exe game_scarlett_master.exe [-skipToIIS].
        // Длинный «run <путь> --execute --console ... --» текущая сборка Vodka не поддерживает.
        var args = new List<string> { GameExeName };
        if (SkipIntro)
            args.Add("-skipToIIS");
        return args;
    }

    /// <summary>Стандартная папка сборки раннера: &lt;gameFolder&gt;\_LeonidaNet\Vodka.</summary>
    public static string GetBuildDir(string gameFolder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameFolder);
        return Path.Combine(gameFolder.TrimEnd('\\', '/'), LeonidaNetDirName, VodkaSubDir);
    }

    /// <summary>
    /// Найти исполняемый файл раннера для папки игры: сначала стандартный layout
    /// &lt;gameFolder&gt;\_LeonidaNet\Vodka\(bin\)\&lt;runnerExeName&gt;, затем legacy-locations
    /// (корень папки игры и родительская папка сборки). null — раннер не установлен.
    /// </summary>
    public static string? FindRunnerExeIn(string gameFolder, string runnerExeName)
    {
        if (string.IsNullOrWhiteSpace(gameFolder) || string.IsNullOrWhiteSpace(runnerExeName)
            || !Directory.Exists(gameFolder))
            return null;

        // 1) Стандартный layout: _LeonidaNet\Vodka (корень + bin).
        foreach (string sub in new[] { VodkaSubDir })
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

    /// <summary>Найти исполняемый файл раннера в папке сборки (vodka.exe/bin\vodka.exe).</summary>
    public static string? FindRunnerExe(string buildFolder)
    {
        if (string.IsNullOrWhiteSpace(buildFolder) || !Directory.Exists(buildFolder))
            return null;

        foreach (string candidate in new[]
        {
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