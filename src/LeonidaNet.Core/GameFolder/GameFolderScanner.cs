namespace LeonidaNet.Core.GameFolder;

/// <summary>
/// Мгновенный скан папки игры (ROADMAP §3.2 п.1): корни дисков + папка 'Games',
/// только 1 уровень вглубь; маркеры runner-папки: game-dir.txt, bin\vodka.exe,
/// vodka.exe, series-s.cmd, options.ini (+ game_scarlett_master.exe из подсказки §3.2 п.2).
/// </summary>
public sealed class GameFolderScanner
{
    /// <summary>Маркеры-файлы внутри candidate-папки (ROADMAP §3.2 п.1).</summary>
    public static readonly string[] FileMarkers =
    {
        "game-dir.txt",
        @"bin\vodka.exe",
        "vodka.exe",
        "series-s.cmd",
        "options.ini",
        "game_scarlett_master.exe",
    };

    private readonly IGameFolderProbe _probe;

    public GameFolderScanner(IGameFolderProbe probe)
    {
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
    }

    /// <summary>
    /// Скан: для каждого корня диска проверяем 1 уровень вглубь (корень\подпапка),
    /// плюс папку 'Games' каждого диска (Games\подпапка). Возвращает пути-кандидаты без дублей.
    /// </summary>
    public IReadOnlyList<string> Scan()
    {
        var found = new List<string>();
        foreach (string root in _probe.GetDriveRoots())
        {
            AddIfCandidate(found, root);

            // Корень\подпапки — 1 уровень вглубь.
            foreach (string sub in _probe.EnumerateSubDirectories(root))
                AddIfCandidate(found, sub);

            // Корень\Games\подпапки — тот же «1 уровень» внутри Games (§3.2 п.1).
            string gamesRoot = Path.Combine(root.TrimEnd('\\'), "Games");
            if (_probe.DirectoryExists(gamesRoot))
            {
                foreach (string gamesSub in _probe.EnumerateSubDirectories(gamesRoot))
                    AddIfCandidate(found, gamesSub);
            }
        }
        return found;
    }

    /// <summary>Найденный маркер в папке (относительный путь) или null.</summary>
    public string? FindMarkerIn(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        foreach (string marker in FileMarkers)
        {
            if (_probe.FileExists(Path.Combine(folder, marker)))
                return marker;
        }
        return null;
    }

    /// <summary>Вложенные каталоги первого уровня через probe (используется GamePathCorrector).</summary>
    public IReadOnlyList<string> EnumerateSubDirectories(string folder) =>
        _probe.EnumerateSubDirectories(folder);

    private void AddIfCandidate(List<string> found, string folder)
    {
        if (FindMarkerIn(folder) is not null && !found.Contains(folder, StringComparer.OrdinalIgnoreCase))
            found.Add(folder);
    }
}