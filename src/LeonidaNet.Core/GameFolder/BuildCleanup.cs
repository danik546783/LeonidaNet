using LeonidaNet.Core.Saves;
using LeonidaNet.Core.StrictCoOp;

namespace LeonidaNet.Core.GameFolder;

/// <summary>Результат операции «удалить сборку и мод» (кнопка «🗑 Удалить сборку и мод»).</summary>
/// <param name="RemovedPaths">Абсолютные пути удалённых каталогов/файлов (для отчёта в UI).</param>
/// <param name="SavesRestored">true — сейвы игрока восстановлены из последнего бэкапа.</param>
public sealed record BuildUninstallResult(
    IReadOnlyList<string> RemovedPaths,
    bool SavesRestored);

/// <summary>
/// Удаление сборки и мода («🗑 Удалить сборку и мод») и чистка корневого мусора («🛠 Починить»):
/// UninstallBuild — ПОЛНАЯ зачистка корня папки игры (сборка _LeonidaNet, карантин, папки мода
/// и runtime-компонентов, внедрённые файлы, бинарники Vodka/Menyoo, мусор архивов).
/// CleanupRootJunk — чистка только мусора: в корне GTA 6 остаётся ИСКЛЮЧИТЕЛЬНО минимальный
/// набор загрузчика (<see cref="AllowedRootFiles"/> + <see cref="AllowedRootDirectories"/>:
/// dxgi.dll, menyooConfig.ini, LeonidaNet_Addon.dll, addon.ini, SDL3.dll, install_mode.txt,
/// D3D12\, dlss\, menyooStuff\, _LeonidaNet\); всё остальное (addons/bins/config/licenses/
/// scripts/shader-replace/examples/docs/linux/relay, README/LICENSE/*.md/*.bat и пр.) удаляется.
/// Атрибут ReadOnly снимается перед удалением, чтобы .lock- и системные файлы не пропускались.
/// Родные файлы GTA 6 (game_scarlett_master.exe, *.rpf, *.xvd, *.parts, *.alignmentchunk,
/// Catalog000.bin, resources.pri, layout_*, xbs_*, папки data\ и pack\) — СТРОГО не затрагиваются.
/// Сейвы игрока возвращаются из последнего бэкапа &lt;профиль&gt;\.before-leonidanet\&lt;timestamp&gt;\
/// (см. SaveInstaller.BackupExistingSaves).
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

    /// <summary>
    /// Минимальный набор загрузчика — ЕДИНСТВЕННЫЙ допустимый набор файлов в корне папки игры.
    /// dxgi.dll — DXGI-прокси мода (без него Windows не подхватит мод при старте
    /// game_scarlett_master.exe); menyooConfig.ini/LeonidaNet_Addon.dll/addon.ini — Co-Op-прослойка;
    /// SDL3.dll — runtime Vodka; install_mode.txt — маркер строгого online-режима (читается
    /// статус-пилюлей Co-Op). CleanupRootJunk эти файлы НИКОГДА не удаляет.
    /// </summary>
    public static readonly IReadOnlyList<string> AllowedRootFiles =
    [
        "dxgi.dll",
        "menyooConfig.ini",
        "LeonidaNet_Addon.dll",
        "addon.ini",
        "SDL3.dll",
        StrictCoOpConfig.InstallModeFileName,
    ];

    /// <summary>
    /// Допустимые папки корня игры (помимо родных data\ и pack\): _LeonidaNet\ — сборка и мод,
    /// D3D12\ — Agility SDK, dlss\ — резолвится относительно папки игры (WorkingDirectory vodka.exe),
    /// menyooStuff\ — Co-Op-конфиги лаунчера (auto_join.json/relays.json) и файлы мода.
    /// CleanupRootJunk эти папки НИКОГДА не удаляет.
    /// </summary>
    public static readonly IReadOnlyList<string> AllowedRootDirectories =
    [
        DirectLaunchSpec.LeonidaNetDirName,
        "D3D12",
        "dlss",
        "menyooStuff",
    ];

    // Полная зачистка корня игры: папки сборки/карантина/мода/runtime-компонентов и мусор архивов.
    private static readonly string[] PurgeDirectories =
    [
        DirectLaunchSpec.LeonidaNetDirName, ".leonidanet-quarantine", "addons", "bins", "config",
        "D3D12", "dlss", "licenses", "menyooStuff", "scripts", "shader-replace",
        "examples", "docs", "linux", "relay",
    ];

    // Файлы, удаляемые сверх внедрённых: runtime Vodka/SDL3, бинарники Vodka/Menyoo, конфиги, доки, .bat.
    private static readonly string[] AdditionalPurgeFiles =
    [
        "SDL3.dll", "vodka.exe", "vodka-launcher.exe", "menyoo-preview.exe", "bindings.ini",
        "LICENSE", "sdl3-license.txt", "README.md", "README", "SHA256SUMS", "asset-policy.md",
        "CHANGELOG.md", "Install-Menyoo.bat", "Uninstall-Menyoo.bat", "Update-Menyoo.bat",
        ".vodka-install.lock",
    ];

    // Корневой мусор при CleanupRootJunk: папки сборки/карантина/мода — ВСЕ, кроме
    // допустимого набора (AllowedRootDirectories: _LeonidaNet/D3D12/dlss/menyooStuff).
    private static readonly string[] JunkDirectories =
    [
        ".leonidanet-quarantine", "addons", "bins", "config",
        "licenses", "scripts", "shader-replace", "examples", "docs", "linux", "relay",
    ];

    // Корневой мусор при CleanupRootJunk: AdditionalPurgeFiles без SDL3.dll
    // (SDL3.dll — часть минимального набора загрузчика и в корне остаётся).
    private static readonly string[] JunkFiles =
    [
        "vodka.exe", "vodka-launcher.exe", "menyoo-preview.exe", "bindings.ini",
        "LICENSE", "sdl3-license.txt", "README.md", "README", "SHA256SUMS", "asset-policy.md",
        "CHANGELOG.md", "Install-Menyoo.bat", "Uninstall-Menyoo.bat", "Update-Menyoo.bat",
        ".vodka-install.lock",
    ];

    // Базовые имена (БЕЗ расширения, регистронезависимо) последних файлов, которые обязаны
    // удалиться при «🗑 Удалить сборку и мод»: .bat-скрипты архива Menyoo и README. В архивах
    // они встречаются как «Install-Menyoo.bat», «install-menyoo» (без расширения),
    // «INSTALL-MENYOO.BAT», «Readme.txt» и т.п. — вычищаем ЛЮБОЙ регистр и ЛЮБОЕ расширение
    // (или его отсутствие), дополнительно к точным именам из AdditionalPurgeFiles.
    private static readonly string[] UninstallPurgeBaseNames =
        ["install-menyoo", "uninstall-menyoo", "update-menyoo", "readme"];

    // Родные файлы/папки GTA 6 — СТРОГО не удаляются (страховка от опечаток в списках зачистки).
    private static readonly string[] ProtectedNames =
    [
        "game_scarlett_master.exe", "appxmanifest.xml", "Catalog000.bin", "MicrosoftGame.Config",
        "microsoft_gameconfig.bin", "resources.pri",
    ];
    private static readonly string[] ProtectedExtensions = [".rpf", ".xvd", ".parts", ".alignmentchunk"];
    private static readonly string[] ProtectedPrefixes = ["layout_", "xbs_"];
    private static readonly string[] ProtectedDirectories = ["data", "pack"];

    private const string SaveBackupDirName = ".before-leonidanet";

    // Ретраи удаления занятых файлов/папок: .part-файл от идущей загрузки или антивирус
    // могут удерживать хэндл ещё мгновение — 3 попытки с задержкой 300 мс.
    private const int DeleteRetryCount = 3;
    private const int DeleteRetryDelayMs = 300;

    /// <summary>
    /// Чистка корневого мусора игры (вызывается после установки/запуска и «🛠 Починить»):
    /// удаляются папки сборки/карантина/мода (addons/bins/config/licenses/scripts/shader-replace/
    /// examples/docs/linux/relay), внедрённые бинарники/доки Vodka/Menyoo, ЛЮБЫЕ *.bat и *.md в корне.
    /// МИНИМАЛЬНЫЙ набор загрузчика (<see cref="AllowedRootFiles"/> + <see cref="AllowedRootDirectories"/>)
    /// и родные файлы GTA 6 — СТРОГО не затрагиваются. Только прямые вхождения в корне.
    /// Возвращает список удалённых путей.
    /// </summary>
    public static List<string> CleanupRootJunk(string gameFolder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameFolder);
        if (!Directory.Exists(gameFolder))
            throw new DirectoryNotFoundException(gameFolder);

        List<string> removed = new();

        foreach (string dir in JunkDirectories)
        {
            string path = Path.Combine(gameFolder, dir);
            if (!Directory.Exists(path))
                continue;
            DeleteDirectoryWithRetry(path);
            removed.Add(path);
        }

        foreach (string file in JunkFiles)
        {
            if (IsProtectedRootFile(file))
                continue; // Страховка: родные файлы GTA 6 не трогаем.
            string path = Path.Combine(gameFolder, file);
            if (!File.Exists(path))
                continue;
            DeleteFileWithRetry(path);
            removed.Add(path);
        }

        // Прочие *.bat и *.md из архивов Menyoo/Vodka (именованные уже выше) — мусор корня.
        foreach (string junk in Directory.GetFiles(gameFolder, "*.bat", SearchOption.TopDirectoryOnly)
            .Concat(Directory.GetFiles(gameFolder, "*.md", SearchOption.TopDirectoryOnly)))
        {
            if (IsProtectedRootFile(Path.GetFileName(junk)))
                continue;
            DeleteFileWithRetry(junk);
            removed.Add(junk);
        }

        return removed;
    }

    /// <summary>
    /// Имя — корневой мусор сборки/мода (папки addons/bins/config/..., README/LICENSE, *.bat, *.md)?
    /// Допустимый набор загрузчика (<see cref="AllowedRootFiles"/>/<see cref="AllowedRootDirectories"/>)
    /// мусором НЕ считается. Используется InstalledBuildApplier/VodkaComponentsInstaller
    /// как жёсткий запрет засорения корня папки игры.
    /// </summary>
    public static bool IsRootJunkName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return true;
        if (AllowedRootFiles.Contains(name, StringComparer.OrdinalIgnoreCase))
            return false;
        if (AllowedRootDirectories.Contains(name, StringComparer.OrdinalIgnoreCase))
            return false;
        if (JunkDirectories.Contains(name, StringComparer.OrdinalIgnoreCase))
            return true;
        if (JunkFiles.Contains(name, StringComparer.OrdinalIgnoreCase))
            return true;
        return name.EndsWith(".bat", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".md", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Удаление сборки и мода: ПОЛНАЯ зачистка корня игры (сборка _LeonidaNet, карантин, папки мода
    /// и runtime-компонентов, внедрённые файлы, бинарники Vodka/Menyoo и остатки архивов), затем
    /// восстановление сейвов игрока из последнего бэкапа (если он есть) и сброс маркера чистого сейва.
    /// Остаточные .part/.tmp-файлы удаляются первыми (до 3 ретраев с задержкой для занятых файлов);
    /// папки и файлы зачистки тоже ретраятся — занятый .part от загрузки не блокирует удаление.
    /// Родные файлы GTA 6 не затрагиваются.
    /// </summary>
    public static BuildUninstallResult UninstallBuild(string gameFolder, string? profileFolder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameFolder);
        if (!Directory.Exists(gameFolder))
            throw new DirectoryNotFoundException(gameFolder);

        // Остаточные .part/.tmp-файлы — удаляем первыми (3 ретрая с задержкой для занятых),
        // чтобы PurgeRoot не спотыкался о них при удалении _LeonidaNet\.
        var removed = DeleteTempArtifacts(gameFolder);
        removed.AddRange(PurgeRoot(gameFolder));

        // Сейвы игрока — из последнего бэкапа SaveInstaller (никогда не удаляем молча).
        bool savesRestored = !string.IsNullOrWhiteSpace(profileFolder)
            && TryRestoreSaves(gameFolder, profileFolder!);

        return new BuildUninstallResult(removed, savesRestored);
    }

    /// <summary>
    /// Общая зачистка корня игры: папки из <see cref="PurgeDirectories"/> (кроме защищённых data\ и pack\)
    /// и файлы (InjectedRootFiles + AdditionalPurgeFiles, кроме защищённых имён GTA 6).
    /// Перед удалением снимается атрибут ReadOnly — .lock- и системные файлы не пропускаются.
    /// Финальная доочистка: Install/Uninstall/Update-Menyoo .bat и README в ЛЮБОМ регистре
    /// и ЛЮБОМ/отсутствующем расширении (см. <see cref="UninstallPurgeBaseNames"/>).
    /// </summary>
    private static List<string> PurgeRoot(string gameFolder)
    {
        var removed = new List<string>();

        foreach (string dir in PurgeDirectories)
        {
            if (ProtectedDirectories.Contains(dir, StringComparer.OrdinalIgnoreCase))
                continue; // data\ и pack\ — родные папки GTA 6, не удаляем никогда.
            string path = Path.Combine(gameFolder, dir);
            if (!Directory.Exists(path))
                continue;
            DeleteDirectoryWithRetry(path);
            removed.Add(path);
        }

        foreach (string file in InjectedRootFiles.Concat(AdditionalPurgeFiles))
        {
            if (IsProtectedRootFile(file))
                continue; // Страховка: родные файлы GTA 6 не трогаем.
            string path = Path.Combine(gameFolder, file);
            if (!File.Exists(path))
                continue;
            DeleteFileWithRetry(path);
            removed.Add(path);
        }

        // Гарантированная доочистка «последних 4 файлов»: Install-Menyoo.bat, Uninstall-Menyoo.bat,
        // Update-Menyoo.bat и README — в любом регистре и с любым расширением (или без него):
        // «install-menyoo», «UPDATE-MENYOO.BAT», «Readme.txt» и т.п.
        foreach (string file in EnumerateRootFilesSafely(gameFolder))
        {
            string name = Path.GetFileName(file);
            if (IsProtectedRootFile(name))
                continue; // Страховка: родные файлы GTA 6 не трогаем.
            if (!UninstallPurgeBaseNames.Contains(
                    Path.GetFileNameWithoutExtension(name), StringComparer.OrdinalIgnoreCase))
                continue;
            DeleteFileWithRetry(file);
            removed.Add(file);
        }

        return removed;
    }

    /// <summary>Файлы верхнего уровня папки игры (best-effort: при недоступности корня — пустой список).</summary>
    private static List<string> EnumerateRootFilesSafely(string gameFolder)
    {
        try
        {
            return Directory.EnumerateFiles(gameFolder, "*", SearchOption.TopDirectoryOnly).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return []; // Доочистка не должна ломать основную зачистку.
        }
    }

    /// <summary>
    /// Родной файл GTA 6? Точные имена (game_scarlett_master.exe, Catalog000.bin и др.),
    /// расширения (*.rpf/*.xvd/*.parts/*.alignmentchunk) или префиксы (layout_*, xbs_*).
    /// </summary>
    private static bool IsProtectedRootFile(string name)
    {
        if (ProtectedNames.Any(p => string.Equals(p, name, StringComparison.OrdinalIgnoreCase)))
            return true;
        if (ProtectedPrefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
            return true;
        return ProtectedExtensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Снять ReadOnly со всех элементов дерева (файлы + папки) и с самой папки —
    /// чтобы .lock- и системные файлы не мешали удалению.</summary>
    private static void ClearReadOnlyTree(string root)
    {
        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            TryClearReadOnly(file);
        foreach (string dir in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories))
            TryClearReadOnly(dir);
        TryClearReadOnly(root);
    }

    private static void TryClearReadOnly(string path)
    {
        try
        {
            FileAttributes attrs = File.GetAttributes(path);
            if ((attrs & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Файл занят/нет доступа — попытка удаления сообщит об ошибке вызывающему коду.
        }
    }

    /// <summary>Имя — остаточный временный файл загрузки? ".part-&lt;guid&gt;" (BuildDownloader) или "*.tmp"
    /// (стейджинг компонентов). Родные файлы GTA 6 (*.parts!) временными НЕ являются:
    /// маркер ".part-" всегда с дефисом.</summary>
    public static bool IsTempArtifactName(string? name) =>
        !string.IsNullOrWhiteSpace(name)
        && (name!.Contains(".part-", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Рекурсивно удалить остаточные временные файлы (*.part-*, *.tmp) в папке игры — перед
    /// «🗑 Удалить сборку и мод» и «🛠 Починить». Занятые файлы ретраятся до 3 раз
    /// с задержкой 300 мс (.part-файл мог ещё удерживаться отменённой загрузкой/антивирусом).
    /// Родные файлы GTA 6 (*.parts) СТРОГО не затрагиваются. Best-effort: на занятых файлах
    /// исключение НЕ бросается — метод просто пропускает то, что не удалось удалить.
    /// </summary>
    public static List<string> DeleteTempArtifacts(string gameFolder)
    {
        var removed = new List<string>();
        if (string.IsNullOrWhiteSpace(gameFolder) || !Directory.Exists(gameFolder))
            return removed;

        string[] files;
        try
        {
            files = Directory.GetFiles(gameFolder, "*", SearchOption.AllDirectories);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return removed; // Папка занята/нет доступа — чистка best-effort.
        }

        foreach (string file in files)
        {
            if (IsTempArtifactName(Path.GetFileName(file)) && TryDeleteFileWithRetry(file))
                removed.Add(file);
        }
        return removed;
    }

    /// <summary>Удалить файл с до 3 ретраями и задержкой 300 мс (занятый .part/антивирус);
    /// true — удалён, false — так и остался (best-effort сценарии).</summary>
    private static bool TryDeleteFileWithRetry(string path)
    {
        for (int attempt = 1; attempt <= DeleteRetryCount; attempt++)
        {
            try
            {
                TryClearReadOnly(path);
                File.Delete(path);
                return true;
            }
            catch (IOException) when (attempt < DeleteRetryCount)
            {
                Thread.Sleep(DeleteRetryDelayMs); // Файл ещё занят — повторяем попытку.
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false; // Все ретраи исчерпаны / нет доступа — пропускаем.
            }
        }
        return false;
    }

    /// <summary>Удалить файл с до 3 ретраями и задержкой 300 мс; если не удалось — IOException
    /// пробрасывается вызывающему (полная зачистка при «🗑 Удалить сборку и мод»).</summary>
    private static void DeleteFileWithRetry(string path)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                TryClearReadOnly(path);
                File.Delete(path);
                return;
            }
            catch (IOException) when (attempt < DeleteRetryCount)
            {
                Thread.Sleep(DeleteRetryDelayMs); // Занятый .part/антивирус — повторяем.
            }
        }
    }

    /// <summary>Удалить папку рекурсивно с до 3 ретраями и задержкой 300 мс (например, занятый
    /// .part внутри _LeonidaNet\); ReadOnly снимается перед каждой попыткой; если не удалось —
    /// IOException пробрасывается вызывающему.</summary>
    private static void DeleteDirectoryWithRetry(string path)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                ClearReadOnlyTree(path);
                Directory.Delete(path, recursive: true);
                return;
            }
            catch (IOException) when (attempt < DeleteRetryCount)
            {
                Thread.Sleep(DeleteRetryDelayMs);
            }
        }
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