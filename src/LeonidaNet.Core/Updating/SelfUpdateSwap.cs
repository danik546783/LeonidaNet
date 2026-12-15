namespace LeonidaNet.Core.Updating;

/// <summary>
/// Файловые операции self-update лаунчера: запущенный .exe нельзя перезаписать, но можно
/// переименовать — классическая схема (exe → exe.old; новый → exe; рестарт). '.old' удаляется
/// при следующем запуске. Любая занятость — IOException: обмен не начался, старая версия цела.
/// </summary>
public static class SelfUpdateSwap
{
    /// <summary>True, если файл имеет валидный PE-заголовок ('MZ') — проверка скачанного .exe.</summary>
    public static bool IsPeFile(string path)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length < 2)
                return false;
            byte[] header = new byte[2];
            using var stream = File.OpenRead(path);
            return stream.Read(header, 0, 2) == 2 && header[0] == (byte)'M' && header[1] == (byte)'Z';
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    /// <summary>exe → exe.old; newFile → exe. Сбой — откат. Занято → IOException (старая версия цела).</summary>
    public static void ApplyFileSwap(string exePath, string newFilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(newFilePath);

        string oldPath = exePath + ".old";
        TryDeleteFile(oldPath);
        File.Move(exePath, oldPath); // переименование работающего .exe в Windows разрешено
        try
        {
            File.Move(newFilePath, exePath);
        }
        catch
        {
            try { File.Move(oldPath, exePath); }
            catch (IOException) { /* откат тоже не удался */ }
            throw;
        }
        // exe.old не удаляем: запущенный процесс всё ещё держит образ — очистка на следующем запуске.
    }

    /// <summary>Очистить 'exe.old' при следующем запуске (best effort).</summary>
    public static void TryCleanupOld(string exePath) => TryDeleteFile(exePath + ".old");

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}