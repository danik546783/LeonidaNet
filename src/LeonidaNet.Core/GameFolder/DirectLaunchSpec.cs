namespace LeonidaNet.Core.GameFolder;

using System.Globalization;
using LeonidaNet.Core.Gpu;

/// <summary>
/// Финальный шаг «▶ ИГРАТЬ / СКАЧАТЬ» — родной GUI-лаунчер сборки Vodka
/// (vodka-launcher.exe): открывается сразу с уже выбранной папкой GTA 6 —
/// путь к игре передаётся переменной окружения LARP_GAME_DIR (см. GameDirEnvVar).
/// Запасной вариант — CLI vodka.exe 0.7.7 (подтверждён 2026-12-19):
///   vodka.exe run --execute --console &lt;series-s|series-x&gt; [--stream-budget &lt;MB&gt;] game_scarlett_master.exe [-- -skipToIIS]
/// '--stream-budget &lt;MB&gt;' передаётся только при выбранном бюджете VRAM &gt; 0; '-- -skipToIIS' —
/// только при включённом тумблере пропуска вступления. WorkingDirectory ВСЕГДА задаётся
/// корнем папки GTA 6 (там лежит game_scarlett_master.exe) — раннер резолвит относительно него
/// игровой exe, SDL3.dll, dlss\ и *.rpf. Профиль консоли (Series S/X) фиксируется в prefs.json
/// и дополнительно применяется командой «vodka.exe nvprofile» (см. EnsureVramProfileAsync).
/// </summary>
public sealed class DirectLaunchSpec
{
    /// <summary>Имя исполняемого файла игры в папке сборки.</summary>
    public const string GameExeName = "game_scarlett_master.exe";

    /// <summary>Исполняемый файл раннера в папке сборки (Vodka — единственный официальный раннер).</summary>
    public const string VodkaExeName = "vodka.exe";

    /// <summary>Родной GUI-лаунчер сборки Vodka — основной целевой exe финального шага запуска.</summary>
    public const string VodkaLauncherExeName = "vodka-launcher.exe";

    /// <summary>
    /// Переменная окружения для передачи пути к папке GTA 6 (gameRoot) в vodka-launcher.exe:
    /// лаунчер открывается сразу с уже выбранной папкой игры, без ручного поиска.
    /// </summary>
    public const string GameDirEnvVar = "LARP_GAME_DIR";

    /// <summary>Изолированный каталог скачанных сборок внутри папки игры.</summary>
    public const string LeonidaNetDirName = "_LeonidaNet";

    /// <summary>Подпапки _LeonidaNet: сборка раннера / файлы Menyoo Co-Op.</summary>
    public const string VodkaSubDir = "Vodka";
    public const string MenyooSubDir = "Menyoo";

    /// <summary>Бюджет VRAM в МБ для '--stream-budget &lt;MB&gt;' (0 — не передавать аргумент).</summary>
    public int StreamBudgetMb { get; }

    /// <summary>Профиль консоли ('series-s' / 'series-x').</summary>
    public string Console { get; }

    /// <summary>Пропуск заставки (-- -skipToIIS) — по тумблеру «Пропуск тюрьмы» в UI.</summary>
    public bool SkipIntro { get; }

    public DirectLaunchSpec(ConsoleProfile console, bool skipIntro = true, int streamBudgetMb = 0)
    {
        Console = NvProfileAdvisor.ConsoleArgument(console);
        SkipIntro = skipIntro;
        StreamBudgetMb = streamBudgetMb;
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
    /// Полный аргумент-лист запуска под CLI vodka.exe 0.7.7:
    /// «run --execute --console &lt;series-s|series-x&gt; [--stream-budget &lt;MB&gt;] game_scarlett_master.exe [-- -skipToIIS]».
    /// Игровой exe передаётся ИМЕНЕМ — вызывающий обязан задать
    /// WorkingDirectory = корень папки GTA 6 (gameRoot), где лежит game_scarlett_master.exe;
    /// раннер резолвит его и игровые ассеты относительно этого каталога.
    /// RunnerExe — _LeonidaNet\vodka\vodka.exe, _LeonidaNet\vodka.exe или vodka.exe в корне игры.
    /// </summary>
    public IReadOnlyList<string> BuildArguments(string runnerExePath, string gameFolder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runnerExePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(gameFolder);

        // CLI vodka.exe 0.7.7: run --execute --console <профиль> [--stream-budget <MB>] <game.exe> [-- -skipToIIS].
        var args = new List<string> { "run", "--execute", "--console", Console };
        if (StreamBudgetMb > 0)
        {
            args.Add("--stream-budget");
            args.Add(StreamBudgetMb.ToString(CultureInfo.InvariantCulture));
        }
        args.Add(GameExeName);
        if (SkipIntro)
        {
            args.Add("--");
            args.Add("-skipToIIS");
        }
        return args;
    }

    /// <summary>Стандартная папка сборки раннера: &lt;gameFolder&gt;\_LeonidaNet\Vodka.</summary>
    public static string GetBuildDir(string gameFolder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameFolder);
        return Path.Combine(gameFolder.TrimEnd('\\', '/'), LeonidaNetDirName, VodkaSubDir);
    }

    /// <summary>
    /// Найти исполняемый файл раннера для папки игры (CLI vodka.exe 0.7.7): по порядку
    /// &lt;gameFolder&gt;\_LeonidaNet\vodka\vodka.exe → &lt;gameFolder&gt;\_LeonidaNet\vodka.exe →
    /// &lt;gameFolder&gt;\vodka.exe (корень игры). null — раннер не установлен.
    /// </summary>
    public static string? FindRunnerExeIn(string gameFolder, string runnerExeName)
    {
        if (string.IsNullOrWhiteSpace(gameFolder) || string.IsNullOrWhiteSpace(runnerExeName)
            || !Directory.Exists(gameFolder))
            return null;

        string root = gameFolder.TrimEnd('\\', '/');
        foreach (string candidate in new[]
        {
            // 1) Стандартный layout: _LeonidaNet\vodka\vodka.exe.
            Path.Combine(root, LeonidaNetDirName, VodkaSubDir, runnerExeName),
            // 2) _LeonidaNet\vodka.exe (без подпапки сборки).
            Path.Combine(root, LeonidaNetDirName, runnerExeName),
            // 3) Корень папки игры.
            Path.Combine(root, runnerExeName),
        })
        {
            if (File.Exists(candidate))
                return candidate;
        }
        return null;
    }

    /// <summary>
    /// Найти родной лаунчер для финального шага «▶ ИГРАТЬ / СКАЧАТЬ» по папке игры: по порядку
    /// &lt;gameFolder&gt;\_LeonidaNet\Vodka\vodka-launcher.exe → &lt;gameFolder&gt;\_LeonidaNet\vodka-launcher.exe →
    /// &lt;gameFolder&gt;\vodka-launcher.exe (корень игры); запасной вариант — vodka.exe в тех же трёх позициях.
    /// IsNativeLauncher=true — найден родной vodka-launcher.exe (GUI, аргументы CLI не нужны,
    /// путь к игре передаётся через LARP_GAME_DIR); false — fallback на CLI vodka.exe.
    /// null — раннер не установлен (лаунчер покажет «сначала нажмите Скачать»).
    /// </summary>
    public static (string ExePath, bool IsNativeLauncher)? FindNativeLauncherIn(string gameFolder)
    {
        string? native = FindRunnerExeIn(gameFolder, VodkaLauncherExeName);
        if (native is not null)
            return (native, true);

        string? fallback = FindRunnerExeIn(gameFolder, VodkaExeName);
        return fallback is null ? null : (fallback, false);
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
