namespace LeonidaNet.Core.GameFolder;

/// <summary>Тип проблемы игровых файлов, найденной перед запуском игры (LaunchGame pre-check).</summary>
public enum GameFileIssue
{
    None,
    MissingGameExe,
    NoRpf,
    CorruptRpf,
}

/// <summary>Результат проверки целостности папки игры: проблема + имя проблемного файла.</summary>
public readonly record struct GameFileCheck(GameFileIssue Issue, string? IssueFile)
{
    public static readonly GameFileCheck Ok = new(GameFileIssue.None, null);
}

/// <summary>
/// Пре-летная проверка папки игры перед «▶ ИГРАТЬ»: ТОЛЬКО оригинальные файлы самой GTA 6 —
/// game_scarlett_master.exe + хотя бы один .rpf-архив ненулевого размера (перенос игры
/// на диск мог оборваться). Runtime-компоненты (SDL3.dll, D3D12\, dlss\) здесь НЕ проверяются —
/// при их отсутствии лаунчер молча доустанавливает их (VodkaComponentsInstaller) и не выдаёт
/// красную ошибку. Чистая файловая логика — покрывается юнит-тестами.
/// </summary>
public static class GameFileIntegrity
{
    /// <summary>
    /// Проверить папку игры: game_scarlett_master.exe → наличие .rpf → отсутствие пустых .rpf.
    /// Возвращает первую найденную проблему; ошибки доступа к каталогу не бросаются.
    /// </summary>
    public static GameFileCheck ValidateFolder(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            return new GameFileCheck(GameFileIssue.MissingGameExe, null);

        if (!File.Exists(Path.Combine(folder, DirectLaunchSpec.GameExeName)))
            return new GameFileCheck(GameFileIssue.MissingGameExe, DirectLaunchSpec.GameExeName);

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