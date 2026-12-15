namespace LeonidaNet.Core.Updating;

/// <summary>
/// Защита пользовательских данных при тихом обновлении мода: файлы игрока в папке игры
/// НИКОГДА не перезаписываются содержимым архива мода. Перечень защиты:
/// сейвы 'data\', маркер/стейджинги '_LeonidaNet\', 'logs\', карантин, 'menyooConfig.ini',
/// 'options.ini', 'install_mode.txt', а также любые '*.lock' и '*.log'.
/// Посторонние файлы старой версии НЕ удаляются — перезаписываются только файлы из архива.
/// </summary>
public static class ModFileFilter
{
    private static readonly string[] ProtectedDirs =
        ["data", "_LeonidaNet", "logs", ".leonidanet-quarantine"];

    private static readonly string[] ProtectedFiles =
        ["menyooConfig.ini", "options.ini", "install_mode.txt"];

    /// <summary>Относительный путь от корня игры ('data\saves\x.save'); допускаются '\' и '/'.</summary>
    public static bool IsProtected(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            return true;

        string[] segments = relativePath.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            return true;

        // Все сегменты кроме последнего — потенциальные каталоги (protect-каталоги на любой глубине).
        for (int i = 0; i < segments.Length - 1; i++)
        {
            if (ProtectedDirs.Any(d => string.Equals(segments[i], d, StringComparison.OrdinalIgnoreCase)))
                return true;
        }

        string fileName = segments[^1];
        if (ProtectedFiles.Any(f => string.Equals(fileName, f, StringComparison.OrdinalIgnoreCase)))
            return true;
        if (fileName.EndsWith(".lock", StringComparison.OrdinalIgnoreCase))
            return true;
        if (fileName.EndsWith(".log", StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

    /// <summary>
    /// «Расплющивание» архива: если в корне распаковки ровно один каталог и нет файлов
    /// (типичная раскладка 'Menyoo-DX12-vX\...') — путь к нему; иначе null (распаковка плоская).
    /// </summary>
    public static string? FlattenTopLevel(string extractRoot)
    {
        if (!Directory.Exists(extractRoot))
            return null;
        string[] dirs = Directory.GetDirectories(extractRoot);
        string[] files = Directory.GetFiles(extractRoot);
        return dirs.Length == 1 && files.Length == 0 ? dirs[0] : null;
    }
}