using System.Text.RegularExpressions;

namespace LeonidaNet.Core.Downloading;

/// <summary>
/// Парсер файлов SHA256SUMS.txt (формат 'HASH  имя', опциональный бинарный маркер '*'
/// и пути — срезается до имени файла). Повреждённые строки молча пропускаются (lenient).
/// </summary>
public static class Sha256Sums
{
    /// <summary>64 hex-символа, пробел/табуляция, опциональный '*', имя или путь до файла.</summary>
    private static readonly Regex LineRegex = new(
        @"^([0-9a-fA-F]{64})[ \t]+(?:\*)?([^\r\n]+?)[ \t]*$",
        RegexOptions.Compiled);

    public static IReadOnlyList<Sha256Line> Parse(string content)
    {
        ArgumentNullException.ThrowIfNull(content);

        var result = new List<Sha256Line>();
        foreach (var raw in content.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0)
                continue;

            var match = LineRegex.Match(line);
            if (!match.Success)
                continue; // мусорная строка — пропускаем

            // Путь (Windows- или Unix-разделитель) срезаем до имени файла.
            var fileName = Path.GetFileName(match.Groups[2].Value.Trim().Replace('\\', '/'));
            if (fileName.Length == 0)
                continue;

            result.Add(new Sha256Line(match.Groups[1].Value.ToLowerInvariant(), fileName));
        }
        return result;
    }

    /// <summary>Поиск записи по имени файла (регистронезависимо, с учётом пути в запросе).</summary>
    public static Sha256Line? Find(IEnumerable<Sha256Line> lines, string fileName)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        var bare = Path.GetFileName(fileName.Replace('\\', '/'));
        return lines.FirstOrDefault(l =>
            string.Equals(l.FileName, bare, StringComparison.OrdinalIgnoreCase));
    }
}