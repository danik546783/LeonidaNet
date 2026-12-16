using System.IO.Compression;

namespace LeonidaNet.Core.Downloading;

/// <summary>
/// Безопасная распаковка ZIP (защита от Zip Slip / path traversal, AGENTS §4):
/// каждая запись проверяется на принадлежность целевому каталогу до создания файлов.
/// .NET 8 сам бросает IOException на выходе за корень, но мы не полагаемся на это поведение —
/// явная проверка FullName.StartsWith(targetRoot + separator) закрывает и абсолютные пути,
/// и '..'/'..\\' последовательности, и case-нюансы Windows.
/// </summary>
public static class SafeArchive
{
    /// <summary>Распаковывает архив в targetDir с перезаписью. Бросает InvalidDataException при попытке выхода за корень.</summary>
    public static void ExtractToDirectory(string zipPath, string targetDir, bool overwriteFiles = true)
    {
        if (string.IsNullOrWhiteSpace(zipPath))
            throw new ArgumentException("Пустой путь к архиву.", nameof(zipPath));
        if (string.IsNullOrWhiteSpace(targetDir))
            throw new ArgumentException("Пустой целевой каталог.", nameof(targetDir));

        Directory.CreateDirectory(targetDir);
        var rootFull = Path.GetFullPath(targetDir);

        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var entry in zip.Entries)
        {
            var full = Path.GetFullPath(Path.Combine(rootFull, entry.FullName));
            if (!IsInside(rootFull, full))
                throw new InvalidDataException(
                    $"Архив содержит небезопасную запись (Zip Slip): '{entry.FullName}'.");

            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(full); // каталог-запись — создаём папку
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            entry.ExtractToFile(full, overwriteFiles);
        }
    }

    /// <summary>Проверяет, что path лежит строго внутри root (root сам по себе разрешён).</summary>
    public static bool IsInside(string root, string path)
    {
        var rootFull = Path.GetFullPath(root);
        var pathFull = Path.GetFullPath(path);
        return pathFull.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)
               && (pathFull.Length == rootFull.Length
                   || pathFull[rootFull.Length] == Path.DirectorySeparatorChar
                   || pathFull[rootFull.Length] == Path.AltDirectorySeparatorChar);
    }

    /// <summary>Безопасный путь назначения для относительного пути внутри корня (для MoveToGameFolder).</summary>
    public static string ResolveInside(string root, string relativePath)
    {
        var rootFull = Path.GetFullPath(root);
        var full = Path.GetFullPath(Path.Combine(rootFull, relativePath ?? string.Empty));
        if (!IsInside(rootFull, full))
            throw new InvalidDataException(
                $"Путь '{relativePath}' выходит за пределы игрового каталога (Zip Slip).");
        return full;
    }
}