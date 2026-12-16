using LeonidaNet.Core.Saves;

namespace LeonidaNet.Core.GameFolder;

/// <summary>Результат операции «удалить сборку и мод» (кнопка «🗑 Удалить сборку и мод»).</summary>
/// <param name="RemovedPaths">Абсолютные пути удалённых каталогов/файлов (для отчёта в UI).</param>
/// <param name="SavesRestored">true — сейвы игрока восстановлены из последнего бэкапа.</param>
public sealed record BuildUninstallResult(
    IReadOnlyList<string> RemovedPaths,
    bool SavesRestored);

/// <summary>
/// Удаление сборки и мода («🗑 Удалить сборку и мод») и чистка корневого мусора («🛠 Починить»):
/// удаляется &lt;gameFolder&gt;\_LeonidaNet (сборка + стейджинг мода) и внедрённые корневые файлы
/// (dxgi.dll и др.), сейвы игрока возвращаются из последнего бэкапа
/// &lt;профиль&gt;\.before-leonidanet\&lt;timestamp&gt;\ (см. SaveInstaller.BackupExistingSaves).
/// Файлы обязательных runtime-компонентов (SDL3.dll, D3D12\, dlss\) — зависимости самой игры
/// и НЕ удаляются (идемпотентно доустанавливаются при следующем скачивании).
/// </summary>
public static class BuildCleanup
{
    /// <summary>Корневые файлы игры, внедрённые лаунчером/модом, — удаляются при удалении сборки.</summary>
    public static readonly IReadOnlyList<string> InjectedRootFiles =
    [
        "dxgi.dll",
        "LeonidaNet_Addon.dll",
        "addon.ini",
        "install_mode.txt",
        "menyooConfig.ini",
    ];

    // Корневой мусор из архивов мода/сборки, который не должен лежать в корне игры.
    private static readonly string[] JunkDirectories = ["examples", "docs", "linux", "relay"];
    private static readonly string[] JunkFiles = ["SHA256SUMS", "asset-policy.md", "CHANGELOG.md"];

    private const string SaveBackupDirName = ".before-leonidanet";

    /// <summary>
    /// Чистка корневого мусора игры (только прямые вхождения в корне): папки examples/docs/linux/relay,
    /// файлы *.bat, SHA256SUMS, asset-policy.md, CHANGELOG.md. Возвращает список удалённых путей.
    /// </summary>
    public static List<string> CleanupRootJunk(string gameFolder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameFolder);
        if (!Directory.Exists(gameFolder))
            throw new DirectoryNotFoundException(gameFolder);

        var removed = new List<string>();

        foreach (string dir in JunkDirectories)
        {
            string path = Path.Combine(gameFolder, dir);
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
                removed.Add(path);
            }
        }

        foreach (string file in JunkFiles)
        {
            string path = Path.Combine(gameFolder, file);
            if (File.Exists(path))
            {
                File.Delete(path);
                removed.Add(path);
            }
        }

        foreach (string bat in Directory.GetFiles(gameFolder, "*.bat", SearchOption.TopDirectoryOnly))
        {
            File.Delete(bat);
            removed.Add(bat);
        }

        return removed;
    }

    /// <summary>
    /// Удаление сборки и мода: каталог _LeonidaNet целиком + внедрённые корневые файлы;
    /// затем восстановление сейвов игрока из последнего бэкапа (если он есть) и сброс маркера
    /// чистого сейва. Файлы игры и runtime-компоненты не затрагиваются.
    /// </summary>
    public static BuildUninstallResult UninstallBuild(string gameFolder, string? profileFolder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameFolder);
        if (!Directory.Exists(gameFolder))
            throw new DirectoryNotFoundException(gameFolder);

        var removed = new List<string>();

        // 1) Сборка Vodka + стейджинг мода: <gameFolder>\_LeonidaNet — целиком.
        string leonidaDir = Path.Combine(gameFolder, DirectLaunchSpec.LeonidaNetDirName);
        if (Directory.Exists(leonidaDir))
        {
            Directory.Delete(leonidaDir, recursive: true);
            removed.Add(leonidaDir);
        }

        // 2) Внедрённые корневые файлы (Co-Op прокси, аддон, конфиги, маркер режима).
        foreach (string name in InjectedRootFiles)
        {
            string path = Path.Combine(gameFolder, name);
            if (File.Exists(path))
            {
                File.Delete(path);
                removed.Add(path);
            }
        }

        // 3) Сейвы игрока — из последнего бэкапа SaveInstaller (никогда не удаляем молча).
        bool savesRestored = !string.IsNullOrWhiteSpace(profileFolder)
            && TryRestoreSaves(gameFolder, profileFolder!);

        return new BuildUninstallResult(removed, savesRestored);
    }

    /// <summary>Восстановить сейвы из самой свежей папки .before-leonidanet; true — восстановлены.</summary>
    private static bool TryRestoreSaves(string gameFolder, string profileFolder)
    {
        string backupRoot = Path.Combine(profileFolder, SaveBackupDirName);
        if (!Directory.Exists(backupRoot))
            return false;

        // Имя папки бэкапа — «yyyyMMdd-HHmmss»: лексикографический порядок == хронологический.
        string? latest = Directory.EnumerateDirectories(backupRoot)
            .OrderByDescending(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        if (latest is null || !Directory.Exists(latest))
            return false;

        string saveTarget = Path.Combine(gameFolder, SaveInstaller.SaveTargetRelativePath);
        if (Directory.Exists(saveTarget))
            Directory.Delete(saveTarget, recursive: true);
        CopyTree(latest, saveTarget);

        // Маркер «чистый сейв установлен» больше не верен — сейв вернулся к оригинальному.
        string marker = Path.Combine(profileFolder, SaveInstaller.InstalledMarkerFileName);
        if (File.Exists(marker))
            File.Delete(marker);

        // Восстановленный бэкап отслужил — удаляем только его (старые бэкапы не трогаем).
        try { Directory.Delete(latest, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        return true;
    }

    private static void CopyTree(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(source, file);
            string target = Path.Combine(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }
}