namespace LeonidaNet.Core.Bundled;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

/// <summary>Как сравнивать встроенный файл с копией на диске.</summary>
public enum BundledAssetMatch
{
    /// <summary>Побайтово по SHA-256 (манифест, каталог скинов, аддон).</summary>
    Hash,

    /// <summary>Только по размеру — для сотен PNG-портретов (хэшировать 350 файлов дорого).</summary>
    Size,
}

/// <summary>
/// Встроенный в .exe файл: логическое имя managed-ресурса (EmbeddedResource LogicalName),
/// путь, по которому он должен лежать рядом с лаунчером, и режим сверки с диском.
/// </summary>
public sealed record BundledAsset(
    string ResourceName,
    string RelativePath,
    BundledAssetMatch Match = BundledAssetMatch.Hash);

/// <summary>Результат развёртывания одного встроенного файла.</summary>
public enum BundledAssetState
{
    /// <summary>Файл записан из ресурсов (отсутствовал или был устаревшим).</summary>
    Extracted,

    /// <summary>На диске уже актуальная копия (совпадает по SHA-256).</summary>
    UpToDate,

    /// <summary>На диске файл новее встроенного (автообновление) — не перезаписываем.</summary>
    NewerOnDiskKept,

    /// <summary>Ресурс не найден в сборке (например, аддон не собран при компиляции).</summary>
    EmbeddedMissing,
}

/// <summary>Итог развёртывания встроенных файлов: каталог-«корень» и состояние по каждому файлу.</summary>
public sealed record BundledAssetsResult(string RootDirectory, IReadOnlyList<BundledAssetOutcome> Outcomes);

/// <summary>Состояние одного файла после развёртывания.</summary>
public sealed record BundledAssetOutcome(string RelativePath, string FullPath, BundledAssetState State);

/// <summary>
/// Разворачивает файлы, зашитые в exe как EmbeddedResource (manifest.json, assets/skins.json,
/// LeonidaNet_Addon.dll), рядом с лаунчером — чтобы игрок скачивал ровно один .exe.
/// Логика чистая и тестируемая: содержимое ресурсов передаётся делегатом, «записываемость»
/// каталога — тоже делегатом (по умолчанию реальная проверка записи).
///
/// Правила:
///  • файла нет → извлекаем из ресурса;
///  • файл есть и SHA-256 совпадает со встроенным → не трогаем (UpToDate);
///  • файл есть и отличается: если он НОВЕЕ exe (LastWriteTimeUtc > embeddedUtc), значит его
///    обновил автоапдейтер — оставляем (NewerOnDiskKept); иначе перезаписываем (Extracted);
///  • каталог exe защищён от записи (Program Files) → работаем в fallback-каталоге
///    (%LOCALAPPDATA%\LeonidaNet), лаунчер читает файлы уже оттуда.
/// </summary>
public static class BundledAssetsExtractor
{
    /// <summary>Развернуть список встроенных файлов (см. правила в описании класса).</summary>
    /// <param name="assets">Встроенные файлы (имя ресурса + относительный путь).</param>
    /// <param name="openResource">Делегат чтения ресурса: имя → поток (null, если ресурса нет).</param>
    /// <param name="preferredRoot">Основной каталог (рядом с exe).</param>
    /// <param name="fallbackRoot">Резервный каталог, если основной недоступен для записи.</param>
    /// <param name="embeddedUtc">Время сборки exe (всё, что старше — устаревшее).</param>
    /// <param name="canWrite">Проверка «каталог доступен для записи» (для тестов).</param>
    /// <param name="log">Необязательный лог (Debug.WriteLine / статус-строка).</param>
    public static BundledAssetsResult Extract(
        IReadOnlyList<BundledAsset> assets,
        Func<string, Stream?> openResource,
        string preferredRoot,
        string fallbackRoot,
        DateTime embeddedUtc,
        Func<string, bool>? canWrite = null,
        Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(openResource);
        ArgumentException.ThrowIfNullOrWhiteSpace(preferredRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(fallbackRoot);

        canWrite ??= ProbeCanWrite;
        string root = canWrite(preferredRoot) ? preferredRoot : fallbackRoot;
        try
        {
            Directory.CreateDirectory(root);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Резервный каталог тоже недоступен — работаем «как есть» с основным.
            root = preferredRoot;
        }

        var outcomes = new List<BundledAssetOutcome>(assets.Count);
        foreach (BundledAsset asset in assets)
        {
            string target = Path.Combine(root, asset.RelativePath);
            outcomes.Add(ExtractOne(asset, openResource, target, embeddedUtc, log));
        }

        return new BundledAssetsResult(root, outcomes);
    }

    private static BundledAssetOutcome ExtractOne(
        BundledAsset asset,
        Func<string, Stream?> openResource,
        string target,
        DateTime embeddedUtc,
        Action<string>? log)
    {
        using Stream? embedded = openResource(asset.ResourceName);
        if (embedded is null)
        {
            log?.Invoke($"[assets] ресурс не найден: {asset.ResourceName}");
            return new BundledAssetOutcome(asset.RelativePath, target, BundledAssetState.EmbeddedMissing);
        }

        // Файлы маленькие (манифест ~1 КБ, каталог скинов ~100 КБ, аддон ~190 КБ) —
        // читаем ресурс в память один раз: нужен и хэш, и запись.
        using var buffer = new MemoryStream();
        embedded.CopyTo(buffer);
        byte[] embeddedBytes = buffer.ToArray();
        if (File.Exists(target))
        {
            // Портреты (350 PNG) сверяем по размеру — хэширование каждого файла на старте дорого.
            bool same = asset.Match == BundledAssetMatch.Size
                ? new FileInfo(target).Length == embeddedBytes.Length
                : FileHashEquals(target, Sha256(embeddedBytes));
            if (same)
            {
                log?.Invoke($"[assets] актуален: {target}");
                return new BundledAssetOutcome(asset.RelativePath, target, BundledAssetState.UpToDate);
            }

            // Автоапдейт положил файл позже сборки exe — доверяем ему.
            if (File.GetLastWriteTimeUtc(target) > embeddedUtc)
            {
                log?.Invoke($"[assets] на диске новее: {target}");
                return new BundledAssetOutcome(asset.RelativePath, target, BundledAssetState.NewerOnDiskKept);
            }
        }

        string? dir = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        // Атомарно: temp-файл рядом + File.Move(overwrite), чтобы не оставить огрызок при сбое.
        string temp = target + ".tmp";
        File.WriteAllBytes(temp, embeddedBytes);
        File.Move(temp, target, overwrite: true);
        log?.Invoke($"[assets] извлечён: {target} ({embeddedBytes.Length} Б)");
        return new BundledAssetOutcome(asset.RelativePath, target, BundledAssetState.Extracted);
    }

    /// <summary>Совпадает ли SHA-256 файла с ожидаемым (нет файла/ошибка чтения → false).</summary>
    public static bool FileHashEquals(string path, string expectedHash)
    {
        string? actual = FileHash(path);
        return actual is not null && string.Equals(actual, expectedHash, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>SHA-256 содержимого файла в hex (lowercase) или null, если файл не читается.</summary>
    public static string? FileHash(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>SHA-256 буфера в hex (lowercase).</summary>
    public static string Sha256(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    /// <summary>Реальная проверка записи: создать/удалить служебный файл в каталоге.</summary>
    public static bool ProbeCanWrite(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            string probe = Path.Combine(directory, ".leonidanet-write-test");
            using (File.Create(probe)) { }
            File.Delete(probe);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }
}
