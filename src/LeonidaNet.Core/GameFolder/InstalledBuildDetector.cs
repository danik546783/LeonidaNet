namespace LeonidaNet.Core.GameFolder;

/// <summary>Тип готовой сборки, найденной в папке (строго LarpCity/Vodka).</summary>
public enum InstalledBuildKind
{
    /// <summary>Сборка не найдена или папка отклонена.</summary>
    None,
    LarpCity,
    Vodka,
}

/// <summary>Причина отклонения папки (для локализации сообщения в UI).</summary>
public enum BuildRejectReason
{
    /// <summary>Отклонения нет — сборка найдена.</summary>
    None,
    /// <summary>Папки не существует или она пуста.</summary>
    EmptyFolder,
    /// <summary>Чужой порт (Victory/sixmoon и т.п.) — не поддерживается.</summary>
    ForeignPort,
    /// <summary>Папка есть, но ни одного маркера LarpCity/Vodka.</summary>
    NoBuildExe,
}

/// <summary>Результат проверки папки на готовую сборку.</summary>
public sealed record InstalledBuildReport(
    InstalledBuildKind Kind,
    string? ExePath,
    BuildRejectReason RejectReason)
{
    /// <summary>Папка содержит рабочую структуру LarpCity или Vodka.</summary>
    public bool IsReady => Kind != InstalledBuildKind.None;
}

/// <summary>
/// Строгий детект уже установленной сборки в папке (без .zip-архивов):
/// LarpCity — 'bin\larp.exe' или 'larp.exe'; Vodka — 'vodka.exe' или 'bin\vodka.exe'.
/// Чужие порты (Victory/sixmoon) и пустые папки отклоняются с понятной причиной.
/// </summary>
public static class InstalledBuildDetector
{
    /// <summary>Маркеры LarpCity (в порядке приоритета): стандартный layout _LeonidaNet — первым.</summary>
    public static readonly string[] LarpCityMarkers =
    {
        @"_LeonidaNet\LarpCity\bin\larp.exe",
        @"_LeonidaNet\LarpCity\larp.exe",
        @"bin\larp.exe",
        "larp.exe",
    };

    /// <summary>Маркеры Vodka (в порядке приоритета): стандартный layout _LeonidaNet — первым.</summary>
    public static readonly string[] VodkaMarkers =
    {
        @"_LeonidaNet\Vodka\vodka.exe",
        @"_LeonidaNet\Vodka\bin\vodka.exe",
        "vodka.exe",
        @"bin\vodka.exe",
    };

    /// <summary>Известные чужие порты/раннеры — отклоняются с сообщением «только LarpCity/Vodka».</summary>
    public static readonly string[] ForeignMarkers =
    {
        "victory.exe",
        "sixmoon.exe",
        @"bin\victory.exe",
        @"bin\sixmoon.exe",
    };

    /// <summary>Проверить папку: найдена ли готовая сборка LarpCity/Vodka.</summary>
    public static InstalledBuildReport Detect(string folder, IGameFolderProbe? probe = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        probe ??= new RealGameFolderProbe();

        if (!probe.DirectoryExists(folder))
            return new InstalledBuildReport(InstalledBuildKind.None, null, BuildRejectReason.EmptyFolder);

        // 1) LarpCity: bin\larp.exe или larp.exe.
        foreach (string marker in LarpCityMarkers)
        {
            string path = Path.Combine(folder, marker);
            if (probe.FileExists(path))
                return new InstalledBuildReport(InstalledBuildKind.LarpCity, path, BuildRejectReason.None);
        }

        // 2) Vodka: vodka.exe или bin\vodka.exe.
        foreach (string marker in VodkaMarkers)
        {
            string path = Path.Combine(folder, marker);
            if (probe.FileExists(path))
                return new InstalledBuildReport(InstalledBuildKind.Vodka, path, BuildRejectReason.None);
        }

        // 3) Чужой порт (Victory/sixmoon) — отклоняем.
        if (ForeignMarkers.Any(m => probe.FileExists(Path.Combine(folder, m))))
            return new InstalledBuildReport(InstalledBuildKind.None, null, BuildRejectReason.ForeignPort);

        // 4) Пустая папка (нет ни файлов первого уровня, ни подпапок) — отклоняем.
        if (probe.EnumerateSubDirectories(folder).Count == 0 && !HasAnyFileFirstLevel(folder, probe))
            return new InstalledBuildReport(InstalledBuildKind.None, null, BuildRejectReason.EmptyFolder);

        return new InstalledBuildReport(InstalledBuildKind.None, null, BuildRejectReason.NoBuildExe);
    }

    // IGameFolderProbe не умеет перечислять файлы — проверяем типовые маркеры любого содержимого.
    private static bool HasAnyFileFirstLevel(string folder, IGameFolderProbe probe)
    {
        string[] common =
        {
            "game_scarlett_master.exe", "game-dir.txt", "series-s.cmd", "options.ini",
            "dxgi.dll", "version.dll", "menyooConfig.ini", "install_mode.txt",
        };
        return common.Any(m => probe.FileExists(Path.Combine(folder, m)));
    }
}