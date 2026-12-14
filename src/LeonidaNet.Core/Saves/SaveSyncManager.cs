namespace LeonidaNet.Core.Saves;

/// <summary>
/// Синхронизация сейва с VPS (ROADMAP §1.2 SaveLayout): pull (backup — если VPS новее
/// по mtime) и push (после успешной сессии — загрузка changed-blob'ов), сравнение по
/// контрольным суммам (SHA-256) через control-файл 'manifest.csum'. Сбой синка не ломает игру.
/// </summary>
public sealed class SaveSyncManager
{
    /// <summary>Имена служебных файлов в каталоге сейва на VPS.</summary>
    public const string ManifestName = "manifest";
    public const string ChecksumsName = "manifest.csum";

    public static string ManifestPath(string saveFolder) => Path.Combine(saveFolder, ManifestName);
    public static string ChecksumsPath(string saveFolder) => Path.Combine(saveFolder, ChecksumsName);

    /// <summary>
    /// Push: копируетchanged-файлы (отличающиеся по SHA-256 от control) из localSave в remoteSave,
    /// затем обновляет control (manifest.csum). Возвращает список скопированных имён.
    /// </summary>
    public IReadOnlyList<string> Push(string localSave, string remoteSave)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localSave);
        ArgumentException.ThrowIfNullOrWhiteSpace(remoteSave);
        if (!Directory.Exists(localSave))
            throw new DirectoryNotFoundException($"Локальная папка сейва не найдена: {localSave}");

        Directory.CreateDirectory(remoteSave);

        // Локальный inventory: имя файла → SHA-256 (manifest обязателен).
        var localFiles = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in Directory.GetFiles(localSave, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(localSave, file);
            localFiles[relative.Replace('\\', '/')] = LeonidaNet.Core.Downloading.BuildDownloader.ComputeSha256(file);
        }
        if (!localFiles.ContainsKey(ManifestName))
            throw new InvalidDataException($"В папке сейва нет '{ManifestName}': {localSave}");

        var remoteChecksums = ReadChecksums(remoteSave);

        // Changed = новые или изменившиеся файлы.
        var changed = localFiles
            .Where(kv => !remoteChecksums.TryGetValue(kv.Key, out string? old) || old != kv.Value)
            .Select(kv => kv.Key)
            .ToList();

        foreach (string relative in changed)
        {
            string target = Path.Combine(remoteSave, relative.Replace('/', Path.DirectorySeparatorChar));
            string? directory = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            File.Copy(Path.Combine(localSave, relative.Replace('/', Path.DirectorySeparatorChar)), target, overwrite: true);
        }

        WriteChecksums(remoteSave, localFiles);
        return changed;
    }

    /// <summary>
    /// Pull: если удалённый manifest новее локального (по mtime) — копируем удалённые файлы
    /// поверх локальных (backup-сценарий). Возвращает список восстановленных имён; пустой — VPS не новее.
    /// </summary>
    public IReadOnlyList<string> Pull(string localSave, string remoteSave)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localSave);
        ArgumentException.ThrowIfNullOrWhiteSpace(remoteSave);
        string remoteManifest = ManifestPath(remoteSave);
        if (!File.Exists(remoteManifest) || !File.Exists(ManifestPath(localSave)))
            return Array.Empty<string>();

        if (File.GetLastWriteTimeUtc(remoteManifest) <= File.GetLastWriteTimeUtc(ManifestPath(localSave)))
            return Array.Empty<string>(); // VPS не новее — ничего не делаем.

        var remoteChecksums = ReadChecksums(remoteSave);
        var restored = new List<string>();
        foreach (var kv in remoteChecksums)
        {
            string source = Path.Combine(remoteSave, kv.Key.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(source))
                continue;
            string target = Path.Combine(localSave, kv.Key.Replace('/', Path.DirectorySeparatorChar));
            string? directory = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            File.Copy(source, target, overwrite: true);
            restored.Add(kv.Key);
        }
        return restored;
    }

    /// <summary>Читает control-файл 'manifest.csum' (строки «sha256  путь», пробел или два пробела между хешем и именем).</summary>
    public static Dictionary<string, string> ReadChecksums(string saveFolder)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string path = ChecksumsPath(saveFolder);
        if (!File.Exists(path))
            return result;

        foreach (string line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;
            int separator = line.IndexOf(' ');
            if (separator <= 0)
                continue;
            string hash = line[..separator].Trim().ToLowerInvariant();
            string name = line[(separator + 1)..].Trim();
            if (name.Length > 0 && hash.Length == 64)
                result[name] = hash;
        }
        return result;
    }

    public static void WriteChecksums(string saveFolder, IReadOnlyDictionary<string, string> checksums)
    {
        Directory.CreateDirectory(saveFolder);
        var lines = checksums
            .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => $"{kv.Value.ToLowerInvariant()} {kv.Key}");
        File.WriteAllLines(ChecksumsPath(saveFolder), lines);
    }
}