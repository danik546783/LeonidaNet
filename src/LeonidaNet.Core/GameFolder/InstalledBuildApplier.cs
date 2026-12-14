namespace LeonidaNet.Core.GameFolder;

using LeonidaNet.Core.StrictCoOp;

/// <summary>
/// «Подкладка» Co-Op файлов в папку уже установленной сборки LarpCity/Vodka:
/// копирует локально найденные файлы раннера/мода (LeonidaNet_Addon.dll и др.)
/// из исходной директории в папку игры и включает строгий online-режим
/// (install_mode.txt). Отсутствующие файлы пропускаются без ошибки.
/// </summary>
public static class InstalledBuildApplier
{
    /// <summary>Co-Op файлы белого списка: копируются из sourceDir в папку игры, если есть.</summary>
    public static readonly string[] CoopFiles =
    {
        "LeonidaNet_Addon.dll",
    };

    /// <summary>
    /// Привязать готовую сборку: скопировать Co-Op файлы и записать install_mode.txt=online.
    /// Возвращает имена реально скопированных файлов.
    /// </summary>
    public static IReadOnlyList<string> ApplyCoop(string gameFolder, string sourceDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameFolder);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceDir);
        if (!Directory.Exists(gameFolder))
            throw new DirectoryNotFoundException(gameFolder);

        var copied = new List<string>();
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

        // Строгий online-режим Co-Op (тот же маркер, что проверяют статус-пилюли).
        StrictCoOpConfig.WriteInstallMode(gameFolder);
        if (!copied.Contains(StrictCoOpConfig.InstallModeFileName))
            copied.Add(StrictCoOpConfig.InstallModeFileName);

        return copied;
    }
}