namespace LeonidaNet.Core.Saves;

/// <summary>
/// Чтение manifest'а сейва XGame (ROADMAP §1.2): последовательность записей
/// u32 LE длина + UTF-8 строка (имя сейва, display-имя, имена blob'ов); blob i — файл с именем 'i'.
/// </summary>
public static class SaveManifestReader
{
    /// <summary>
    /// Разбирает manifest в записи (имя сейва, display-имя, имена blob'ов).
    /// Битый manifest (обрезанный/невалидный UTF-8) →FormatException.
    /// </summary>
    public static IReadOnlyList<string> Parse(byte[] manifestBytes)
    {
        ArgumentNullException.ThrowIfNull(manifestBytes);

        var entries = new List<string>();
        int position = 0;
        while (position < manifestBytes.Length)
        {
            if (position + 4 > manifestBytes.Length)
                throw new FormatException("Manifest обрезан: не хватает 4 байт длины записи.");

            long length = BitConverter.ToUInt32(manifestBytes, position);
            position += 4;

            if (length == 0 || position + length > manifestBytes.Length)
                throw new FormatException($"Manifest обрезан: запись длины {length} не помещается.");

            entries.Add(System.Text.Encoding.UTF8.GetString(manifestBytes, position, (int)length));
            position += (int)length;
        }
        return entries;
    }

    /// <summary>Собирает manifest из строк (u32 LE + UTF-8) — для тестов и переустановки.</summary>
    public static byte[] Build(IReadOnlyList<string> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        using var stream = new MemoryStream();
        foreach (string entry in entries)
        {
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(entry);
            stream.Write(BitConverter.GetBytes((uint)bytes.Length), 0, 4);
            stream.Write(bytes, 0, bytes.Length);
        }
        return stream.ToArray();
    }

    /// <summary>True, если файл manifest существует и парсится без ошибок.</summary>
    public static bool IsValidManifest(string manifestPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestPath);
        try
        {
            Parse(File.ReadAllBytes(manifestPath));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException)
        {
            return false;
        }
    }
}

/// <summary>
/// Поиск актуальной версии сейва: из каталога версий 'v0','v1',... выбирается максимальная
/// ПОЛНАЯ версия — содержащая manifest и все blob-файлы из manifest (ROADMAP §1.2).
/// </summary>
public static class SaveVersionFinder
{
    /// <summary>
    /// Максимальная полная v&lt;N&gt; в каталоге savesFolder или null, если полных версий нет.
    /// </summary>
    public static string? FindLatestFullVersion(string savesFolder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(savesFolder);
        if (!Directory.Exists(savesFolder))
            return null;

        string? best = null;
        int bestNumber = -1;
        foreach (string dir in Directory.EnumerateDirectories(savesFolder))
        {
            string name = Path.GetFileName(dir);
            if (!name.StartsWith('v') || !int.TryParse(name[1..], out int number))
                continue;
            if (number <= bestNumber)
                continue;
            if (IsFullVersion(dir))
            {
                best = dir;
                bestNumber = number;
            }
        }
        return best;
    }

    /// <summary>Версия полная: есть manifest и все перечисленные в нём blob-файлы на месте.</summary>
    public static bool IsFullVersion(string versionDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(versionDir);
        string manifestPath = Path.Combine(versionDir, "manifest");
        if (!File.Exists(manifestPath))
            return false;

        try
        {
            var entries = SaveManifestReader.Parse(File.ReadAllBytes(manifestPath));
            // Первый элемент — имя сейва, второй — display-имя; остальные — имена blob'ов.
            for (int i = 2; i < entries.Count; i++)
            {
                if (!File.Exists(Path.Combine(versionDir, entries[i])))
                    return false;
            }
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}