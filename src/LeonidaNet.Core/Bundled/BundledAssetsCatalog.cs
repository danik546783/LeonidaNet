namespace LeonidaNet.Core.Bundled;

using System;
using System.Collections.Generic;
using System.IO;

/// <summary>
/// Построение списка встроенных файлов из имён managed-ресурсов сборки — например, всех
/// PNG-портретов скинов: ресурс «LeonidaNet.skins_img.12.png» → файл «assets/skins_img/12.png».
/// Количество портретов заранее неизвестно (их генерирует tools/crop_skins.py), поэтому список
/// собирается в рантайме из Assembly.GetManifestResourceNames() и остаётся тестируемым.
/// </summary>
public static class BundledAssetsCatalog
{
    /// <summary>
    /// Отобрать ресурсы с заданным префиксом и разложить их по папке.
    /// </summary>
    /// <param name="resourceNames">Имена managed-ресурсов сборки.</param>
    /// <param name="resourcePrefix">Префикс LogicalName (например, «LeonidaNet.skins_img.»).</param>
    /// <param name="folder">Папка на диске относительно корня ресурсов («assets/skins_img»).</param>
    /// <param name="match">Режим сверки с диском (для портретов — по размеру).</param>
    public static IReadOnlyList<BundledAsset> FromResourceNames(
        IEnumerable<string> resourceNames,
        string resourcePrefix,
        string folder,
        BundledAssetMatch match = BundledAssetMatch.Size)
    {
        ArgumentNullException.ThrowIfNull(resourceNames);
        ArgumentException.ThrowIfNullOrWhiteSpace(resourcePrefix);
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);

        var assets = new List<BundledAsset>();
        foreach (string? name in resourceNames)
        {
            if (string.IsNullOrEmpty(name) ||
                !name.StartsWith(resourcePrefix, StringComparison.Ordinal))
                continue;
            string fileName = name.Substring(resourcePrefix.Length);
            if (fileName.Length == 0)
                continue;
            assets.Add(new BundledAsset(name, Path.Combine(folder, fileName), match));
        }

        // Детерминированный порядок: стабильные логи и предсказуемые тесты.
        assets.Sort((a, b) => string.CompareOrdinal(a.ResourceName, b.ResourceName));
        return assets;
    }
}
