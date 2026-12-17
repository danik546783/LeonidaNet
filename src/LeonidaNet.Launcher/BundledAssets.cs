namespace LeonidaNet.Launcher;

using System.IO;
using LeonidaNet.Core.Bundled;

/// <summary>
/// Встроенные в .exe ресурсы (manifest.json, assets/skins.json, LeonidaNet_Addon.dll).
/// Игрок скачивает ровно ОДИН LeonidaNet.Launcher.exe; при старте эти файлы разворачиваются
/// рядом с exe, а если каталог защищён от записи (Program Files) — в %LOCALAPPDATA%\LeonidaNet.
/// Лаунчер дальше читает их из App.AssetRoot, поэтому «соседние папки» ему больше не нужны.
/// </summary>
internal static class BundledAssets
{
    public const string ManifestResource = "LeonidaNet.manifest.json";
    public const string SkinsResource = "LeonidaNet.skins.json";
    public const string AddonResource = "LeonidaNet.LeonidaNet_Addon.dll";
    public const string AddonFileName = "LeonidaNet_Addon.dll";

    /// <summary>Логический префикс ресурсов-портретов: LeonidaNet.skins_img.&lt;id&gt;.png.</summary>
    public const string PortraitsResourcePrefix = "LeonidaNet.skins_img.";

    /// <summary>Папка портретов относительно App.AssetRoot (её и читает галерея скинов).</summary>
    public const string PortraitsFolder = "assets/skins_img";

    /// <summary>Встроенные файлы: имя managed-ресурса + путь рядом с лаунчером.</summary>
    private static readonly BundledAsset[] Assets =
    {
        new(ManifestResource, "manifest.json"),
        new(SkinsResource, Path.Combine("assets", "skins.json")),
        new(AddonResource, AddonFileName),
    };

    /// <summary>Поток managed-ресурса из этой сборки (null, если аддон не был собран при компиляции).</summary>
    public static Stream? Open(string resourceName) =>
        typeof(BundledAssets).Assembly.GetManifestResourceStream(resourceName);

    /// <summary>
    /// Полный список встроенных файлов: фиксированные (манифест, каталог скинов, аддон) +
    /// все PNG-портреты, реально зашитые при сборке (их количество задаёт tools/crop_skins.py).
    /// </summary>
    private static IReadOnlyList<BundledAsset> AllAssets()
    {
        var portraits = BundledAssetsCatalog.FromResourceNames(
            typeof(BundledAssets).Assembly.GetManifestResourceNames(),
            PortraitsResourcePrefix,
            PortraitsFolder,
            BundledAssetMatch.Size);
        if (portraits.Count == 0)
            return Assets;

        var all = new BundledAsset[Assets.Length + portraits.Count];
        Assets.CopyTo(all, 0);
        for (int i = 0; i < portraits.Count; i++)
            all[Assets.Length + i] = portraits[i];
        return all;
    }

    /// <summary>
    /// Развернуть встроенные файлы и вернуть каталог-«корень» для чтения (App.AssetRoot).
    /// Ошибки записи не роняют лаунчер: тогда остаётся каталог exe (скины — встроенный дефолт).
    /// </summary>
    public static string Materialize()
    {
        string exeDir = ExeDirectory();
        string fallback = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LeonidaNet");
        DateTime embeddedUtc = File.Exists(Environment.ProcessPath)
            ? File.GetLastWriteTimeUtc(Environment.ProcessPath!)
            : DateTime.UtcNow;
        try
        {
            return BundledAssetsExtractor.Extract(AllAssets(), Open, exeDir, fallback, embeddedUtc).RootDirectory;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return exeDir;
        }
    }

    /// <summary>
    /// Каталог, в котором лежит LeonidaNet_Addon.dll («подкладка» в папку игры при PLAY/Скачать).
    /// Если файла нет (удалён вручную/антивирусом) — распаковываем напрямую из ресурса .exe.
    /// </summary>
    public static string EnsureAddonDirectory(string root)
    {
        string target = Path.Combine(root, AddonFileName);
        if (File.Exists(target))
            return root;
        try
        {
            using Stream? stream = Open(AddonResource);
            if (stream is null)
                return root;
            Directory.CreateDirectory(root);
            using FileStream fs = new(target, FileMode.Create, FileAccess.Write, FileShare.None);
            stream.CopyTo(fs);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Не удалось записать — вернём каталог как есть (файла нет, аддон просто не скопируется).
        }
        return root;
    }

    /// <summary>Каталог процесса (для single-file это папка, из которой запущен exe).</summary>
    public static string ExeDirectory()
    {
        string? dir = Path.GetDirectoryName(Environment.ProcessPath);
        return string.IsNullOrEmpty(dir) ? AppContext.BaseDirectory : dir;
    }
}
