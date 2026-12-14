namespace LeonidaNet.Core.Saves;

/// <summary>Результат установки чистого сейва (ROADMAP §3.3).</summary>
public sealed record SaveInstallResult(
    bool Installed,
    bool SkippedByMarker,
    string? BackupPath,
    int FullSlotsFound,
    string Message);

/// <summary>
/// Установка чистого «мультиплеерного» сейва (ROADMAP §3.3):
/// целевой путь &lt;gameFolder&gt;\data\7952987A\saves\0009000000000001\00000000-0000-0000-0000-00007952987a\;
/// бэкап существующих сохранений в &lt;профиль&gt;\.before-leonidanet\&lt;timestamp&gt;\ (никогда не удаляем молча);
/// проверка manifest каждого слота после установки (битый → исключение — UI перекачивает из zip);
/// флаг-маркер .leonidanet-jason в профиле — не переустанавливать на каждом запуске (сброс кнопкой «ПОЧИНИТЬ»).
/// </summary>
public sealed class SaveInstaller
{
    /// <summary>Целевой путь сейва относительно папки игры (ROADMAP §3.3 п.2, аудит §1.2).</summary>
    public const string SaveTargetRelativePath =
        @"data\7952987A\saves\0009000000000001\00000000-0000-0000-0000-00007952987a";

    /// <summary>Маркер «сейв уже установлен» в профиле (§3.3 п.5).</summary>
    public const string InstalledMarkerFileName = ".leonidanet-jason";

    public SaveInstallResult InstallFromDirectory(string sourceFolder, string gameFolder, string profileFolder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFolder);
        ArgumentException.ThrowIfNullOrWhiteSpace(gameFolder);
        ArgumentException.ThrowIfNullOrWhiteSpace(profileFolder);

        string targetPath = Path.Combine(gameFolder, SaveTargetRelativePath);
        bool markerExists = MarkerExists(profileFolder);

        if (markerExists && Directory.Exists(targetPath) && HasFullSlots(targetPath))
            return new SaveInstallResult(false, true, null, CountFullSlots(targetPath),
                "Чистый сейв уже установлен (маркер .leonidanet-jason).");

        // §3.3 п.3 — бэкап существующих сохранений перед записью (никогда не удаляем молча).
        string? backupPath = BackupExistingSaves(targetPath, profileFolder);

        Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
        if (Directory.Exists(targetPath))
            Directory.Delete(targetPath, recursive: true);
        CopyDirectoryTree(sourceFolder, targetPath);

        // §3.3 п.4 — проверка: полная версия со валидным manifest.
        int fullSlots = CountFullSlots(targetPath);
        if (fullSlots == 0)
            throw new SaveInstallException(
                "Установка не удалась: ни один слот v<N> не прошёл проверку manifest — " +
                "нужно перекачать архив clean_save из manifest.");

        File.WriteAllText(Path.Combine(profileFolder, InstalledMarkerFileName),
            DateTime.UtcNow.ToString("O"));

        return new SaveInstallResult(true, false, backupPath, fullSlots,
            "Чистый сейв установлен (Jason House, спавн в открытом мире).");
    }

    /// <summary>Есть ли маркер установленной установки.</summary>
    public static bool MarkerExists(string profileFolder) =>
        File.Exists(Path.Combine(profileFolder, InstalledMarkerFileName));

    /// <summary>Сброс маркера — кнопка «ПОЧИНИТЬ» переустановит сейв (§3.3 п.5, §3.7 п.3).</summary>
    public static void ResetMarker(string profileFolder)
    {
        string marker = Path.Combine(profileFolder, InstalledMarkerFileName);
        if (File.Exists(marker))
            File.Delete(marker);
    }

    /// <summary>Бэкап существующей папки сейва; null — если бэкапить нечего.</summary>
    private static string? BackupExistingSaves(string targetPath, string profileFolder)
    {
        if (!Directory.Exists(targetPath))
            return null;

        string backupRoot = Path.Combine(profileFolder, ".before-leonidanet");
        string backupPath = Path.Combine(backupRoot, DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        CopyDirectoryTree(targetPath, backupPath);
        return backupPath;
    }

    /// <summary>Количество полных версий v&lt;N&gt; (валидный manifest + все blob-файлы).</summary>
    public static int CountFullSlots(string saveTargetPath)
    {
        if (!Directory.Exists(saveTargetPath))
            return 0;
        return Directory.EnumerateDirectories(saveTargetPath)
            .Where(d => SaveVersionFinder.IsFullVersion(d))
            .Count();
    }

    private static bool HasFullSlots(string saveTargetPath) => CountFullSlots(saveTargetPath) > 0;

    private static void CopyDirectoryTree(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(source, file);
            string target = Path.Combine(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
        foreach (string dir in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, dir)));
    }
}

/// <summary>Ошибка установки сейва (битый manifest/архив — UI перекачивает clean_save).</summary>
public class SaveInstallException : Exception
{
    public SaveInstallException(string message) : base(message)
    {
    }
}