namespace LeonidaNet.Core.GameFolder;

/// <summary>Направление автокоррекции пути (ROADMAP §3.2 п.3).</summary>
public enum GamePathCorrectionDirection
{
    /// <summary>Папка выбрана верно — маркеры найдены прямо в ней.</summary>
    None,

    /// <summary>Маркеры на 1 уровень выше — предложено исправиться вверх.</summary>
    Up,

    /// <summary>Маркеры во вложенной папке 1 уровня — предложено исправиться вниз.</summary>
    Down,
}

/// <summary>Результат автокоррекции: направление, исправленный путь и текст предложения для UI.</summary>
public sealed record GamePathCorrection(
    GamePathCorrectionDirection Direction,
    string SelectedPath,
    string? CorrectedPath,
    string Suggestion);

/// <summary>
/// Автокоррекция пути игры (ROADMAP §3.2 п.3): пользователь выбрал папку на 1 уровень глубже/выше
/// маркера — лаунчер предлагает исправление (вверх: есть game-dir.txt/bin\; вниз: есть вложенная
/// папка с маркером) и переписывает путь после подтверждения (подтверждение — слой UI).
/// </summary>
public sealed class GamePathCorrector
{
    private readonly GameFolderScanner _scanner;

    public GamePathCorrector(GameFolderScanner scanner)
    {
        _scanner = scanner ?? throw new ArgumentNullException(nameof(scanner));
    }

    public GamePathCorrector(IGameFolderProbe probe) : this(new GameFolderScanner(probe))
    {
    }

    public GamePathCorrection Correct(string selectedPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(selectedPath);

        // 1) Папка сама является runner-папкой.
        if (_scanner.FindMarkerIn(selectedPath) is not null)
            return new GamePathCorrection(GamePathCorrectionDirection.None, selectedPath, null,
                "Папка выбрана верно.");

        // 2) Маркеры на 1 уровень выше (выбор на 1 уровень глубже маркера).
        DirectoryInfo? parent = SafeParent(selectedPath);
        if (parent is not null && _scanner.FindMarkerIn(parent.FullName) is not null)
            return new GamePathCorrection(GamePathCorrectionDirection.Up, selectedPath, parent.FullName,
                $"Папка игры найдена на уровень выше: {parent.FullName}. Исправить путь?");

        // 3) Маркеры во вложенной папке 1 уровня (выбор на 1 уровень выше маркера).
        foreach (string sub in _scanner.EnumerateSubDirectories(selectedPath))
        {
            if (_scanner.FindMarkerIn(sub) is not null)
                return new GamePathCorrection(GamePathCorrectionDirection.Down, selectedPath, sub,
                    $"Папка игры найдена внутри: {Path.GetFileName(sub)}. Исправить путь?");
        }

        return new GamePathCorrection(GamePathCorrectionDirection.None, selectedPath, null,
            "Маркеры игры не найдены — укажи папку, внутри которой лежит game_scarlett_master.exe.");
    }

    private DirectoryInfo? SafeParent(string path)
    {
        try
        {
            return Directory.GetParent(path);
        }
        catch (Exception e) when (e is ArgumentException or IOException)
        {
            return null;
        }
    }
}