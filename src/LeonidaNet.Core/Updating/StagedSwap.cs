namespace LeonidaNet.Core.Updating;

/// <summary>
/// Ступенчатая замена каталога сборки: новый билд сначала полностью скачивается/распаковывается
/// в staging, и лишь затем переименованием занимает место старого. Каталог занят (идёт игра) —
/// IOException: staging сохраняется и замена завершается при следующем запуске лаунчера.
/// Сбой посередине — откат: старый каталог возвращается на место.
/// </summary>
public static class StagedSwap
{
    /// <summary>True, если в staging лежит полноценная сборка, ожидающая замены (есть vodka.exe).</summary>
    public static bool HasPending(string stagingDir, string markerFileName) =>
        Directory.Exists(stagingDir) && File.Exists(Path.Combine(stagingDir, markerFileName));

    /// <summary>staging → target (target переименовывается в target.old и удаляется). Занято → IOException.</summary>
    public static void Apply(string stagingDir, string targetDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stagingDir);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetDir);
        if (!Directory.Exists(stagingDir))
            throw new DirectoryNotFoundException($"staging-каталог '{stagingDir}' не существует.");

        string oldDir = targetDir + ".old";
        bool hadTarget = Directory.Exists(targetDir);

        if (hadTarget)
        {
            TryCleanupDir(oldDir); // остатки предыдущей неудачной замены
            Directory.Move(targetDir, oldDir); // может кинуть IOException (игра занята) — staging останется
        }
        try
        {
            Directory.Move(stagingDir, targetDir);
        }
        catch
        {
            if (hadTarget)
            {
                try { Directory.Move(oldDir, targetDir); }
                catch (IOException) { /* откат тоже не удался — не блокируем основную ошибку */ }
            }
            throw;
        }
        TryCleanupDir(oldDir); // best effort: '.old' может остаться на очистку следующего запуска
    }

    /// <summary>Удалить каталог со staging-содержимым (best effort; мусор неудачной загрузки).</summary>
    public static void TryCleanupDir(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Очистить '&lt;dir&gt;.old' при следующем запуске (best effort).</summary>
    public static void TryCleanupOld(string targetDir) => TryCleanupDir(targetDir + ".old");
}