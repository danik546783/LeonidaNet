namespace LeonidaNet.Core.GameFolder;

/// <summary>Тип проблемы игровых файлов, найденной перед запуском игры (LaunchGame pre-check).</summary>
public enum GameFileIssue
{
    None,
    MissingSdl3,
    NoRpf,
    CorruptRpf,
}

/// <summary>Результат проверки целостности папки игры: проблема + имя проблемного файла.</summary>
public readonly record struct GameFileCheck(GameFileIssue Issue, string? IssueFile)
{
    public static readonly GameFileCheck Ok = new(GameFileIssue.None, null);
}

/// <summary>
/// Пре-летная проверка папки игры перед «▶ ИГРАТЬ»: SDL3.dll обязателен, .rpf-архивов
/// должен быть хотя бы один и ни один не может быть нулевого размера (перенос игры
/// на диск мог оборваться). Чистая файловая логика — покрывается юнит-тестами.
/// </summary>
public static class GameFileIntegrity
{
    /// <summary>
    /// Проверить папку игры: SDL3.dll → наличие .rpf → отсутствие пустых .rpf.
    /// Возвращает первую найденную проблему; ошибки доступа к каталогу не бросаются.
    /// </summary>
    public static GameFileCheck ValidateFolder(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            return new GameFileCheck(GameFileIssue.MissingSdl3, null);

        if (!File.Exists(Path.Combine(folder, "SDL3.dll")))
            return new GameFileCheck(GameFileIssue.MissingSdl3, "SDL3.dll");

        string? firstRpf = null;
        try
        {
            foreach (string rpf in Directory.EnumerateFiles(folder, "*.rpf", SearchOption.AllDirectories))
            {
                firstRpf ??= rpf;
                var fi = new FileInfo(rpf);
                if (!fi.Exists || fi.Length == 0)
                    return new GameFileCheck(GameFileIssue.CorruptRpf, fi.Name);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Каталог не читается — считаем, что архивов нет (игрок увидит понятный Toast).
            return firstRpf is null
                ? new GameFileCheck(GameFileIssue.NoRpf, null)
                : new GameFileCheck(GameFileIssue.CorruptRpf, Path.GetFileName(firstRpf));
        }

        return firstRpf is null
            ? new GameFileCheck(GameFileIssue.NoRpf, null)
            : GameFileCheck.Ok;
    }
}