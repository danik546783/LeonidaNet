namespace LeonidaNet.Core.GameFolder;

using LeonidaNet.Core.StrictCoOp;

/// <summary>
/// «Подкладка» Co-Op файлов в папку уже установленной сборки Vodka:
/// копирует локально найденные файлы раннера/мода (LeonidaNet_Addon.dll и др.)
/// из исходной директории в папку игры и включает строгий online-режим
/// (install_mode.txt). Отсутствующие файлы пропускаются без ошибки.
///
/// ЖЁСТКИЙ ЗАПРЕТ на засорение корня игры: в корень папки с GTA 6 копируются
/// ТОЛЬКО файлы минимального набора загрузчика (<see cref="BuildCleanup.AllowedRootFiles"/>:
/// dxgi.dll, menyooConfig.ini, LeonidaNet_Addon.dll, addon.ini, SDL3.dll).
/// Имена сборки/мода (vodka.exe, README, LICENSE, *.bat, addons\, bins\, config\ и т.п.),
/// случайно оказавшиеся в исходной директории, перенаправляются строго в
/// «&lt;папка игры&gt;\_LeonidaNet\» — в корень они не попадают никогда.
/// После подкладки автоматически вызывается <see cref="BuildCleanup.CleanupRootJunk"/>
/// (best-effort): в корне GTA 6 не остаётся ни одного лишнего файла.
/// </summary>
public static class InstalledBuildApplier
{
    /// <summary>
    /// Файлы минимального набора загрузчика: ЕДИНСТВЕННЫЕ имена, копируемые из sourceDir
    /// в КОРЕНЬ папки игры (совпадают с <see cref="BuildCleanup.AllowedRootFiles"/>
    /// минус install_mode.txt, который пишется строго Co-Op-конфигом).
    /// </summary>
    public static readonly string[] CoopFiles =
    {
        "dxgi.dll",
        "menyooConfig.ini",
        "LeonidaNet_Addon.dll",
        "addon.ini",
        "SDL3.dll",
    };

    /// <summary>
    /// Привязать готовую сборку: скопировать Co-Op файлы белого списка в корень игры,
    /// имена мусора сборки/мода перенаправить в _LeonidaNet\, записать install_mode.txt=online
    /// и почистить корень от мусора (BuildCleanup.CleanupRootJunk).
    /// Возвращает имена реально скопированных корневых файлов (+ install_mode.txt).
    /// </summary>
    public static IReadOnlyList<string> ApplyCoop(string gameFolder, string sourceDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameFolder);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceDir);
        if (!Directory.Exists(gameFolder))
            throw new DirectoryNotFoundException(gameFolder);

        var copied = new List<string>();
        if (Directory.Exists(sourceDir))
        {
            // 1) Корень игры — только минимальный набор загрузчика (белый список CoopFiles).
            foreach (string name in CoopFiles)
            {
                string source = Path.Combine(sourceDir, name);
                if (!File.Exists(source))
                    continue;

                string target = Path.Combine(gameFolder, name);
                if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                    continue; // уже на месте

                File.Copy(source, target, overwrite: true);
                copied.Add(name);
            }

            // 2) Имена сборки/мода в sourceDir — СТРОГО в _LeonidaNet\, в корень — никогда.
            RouteBuildJunkToLeonidaNet(sourceDir, gameFolder);
        }

        // Строгий online-режим Co-Op (тот же маркер, что проверяют статус-пилюли).
        StrictCoOpConfig.WriteInstallMode(gameFolder);
        if (!copied.Contains(StrictCoOpConfig.InstallModeFileName))
            copied.Add(StrictCoOpConfig.InstallModeFileName);

        // 3) Авто-чистка корня после подкладки (best-effort): ни одного лишнего файла в корне GTA 6.
        TryCleanupRoot(gameFolder);

        return copied;
    }

    /// <summary>
    /// Обход sourceDir: известные имена корневого мусора (<see cref="BuildCleanup.IsRootJunkName"/>)
    /// копируются в «&lt;папка игры&gt;\_LeonidaNet\&lt;имя&gt;» (каталоги — рекурсивно).
    /// Прочее (manifest.json, skins.json и т.п.) — пропускается: в корень игры не попадает.
    /// </summary>
    private static void RouteBuildJunkToLeonidaNet(string sourceDir, string gameFolder)
    {
        string leonidaDir = Path.Combine(gameFolder, DirectLaunchSpec.LeonidaNetDirName);
        foreach (string entry in Directory.GetFileSystemEntries(sourceDir))
        {
            string name = Path.GetFileName(entry);
            if (CoopFiles.Contains(name, StringComparer.OrdinalIgnoreCase))
                continue; // уже разложен по корню шагом 1
            if (!BuildCleanup.IsRootJunkName(name))
                continue; // постороннее не-мусорное имя — не трогаем

            Directory.CreateDirectory(leonidaDir);
            string target = Path.Combine(leonidaDir, name);
            if (Directory.Exists(entry))
                CopyTree(entry, target);
            else
                File.Copy(entry, target, overwrite: true);
        }
    }

    private static void CopyTree(string sourceDir, string targetDir)
    {
        Directory.CreateDirectory(targetDir);
        foreach (string file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(sourceDir, file);
            string target = Path.Combine(targetDir, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    private static void TryCleanupRoot(string gameFolder)
    {
        try
        {
            BuildCleanup.CleanupRootJunk(gameFolder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Корень занят игрой/антивирусом — чистка best-effort и подкладку не ломает.
        }
    }
}