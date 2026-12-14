namespace LeonidaNet.Core.Downloading;

/// <summary>
/// Защита от дурака: перед скачиванием сборки проверяем свободное место на диске
/// (DriveInfo). Если свободно меньше минимума (10 ГБ по умолчанию) — отменяем скачивание
/// до старта и показываем понятный Toast с указанием нехватки места.
/// </summary>
public static class DiskSpaceChecker
{
    /// <summary>Минимум свободного места для сборки игры, байт (10 ГБ).</summary>
    public const ulong MinFreeBytesForBuild = 10UL * 1024 * 1024 * 1024;

    /// <summary>Результат проверки диска.</summary>
    public sealed record Report(bool IsEnough, ulong FreeBytes, ulong RequiredBytes)
    {
        /// <summary>Сколько байт не хватает (0 — если места хватает).</summary>
        public ulong MissingBytes => IsEnough ? 0UL : RequiredBytes - FreeBytes;
    }

    /// <summary>Проверить свободное место на диске корня папки игры (или системного диска).</summary>
    public static Report Check(string? targetFolder, ulong requiredBytes = MinFreeBytesForBuild)
    {
        try
        {
            // Ищем корень диска по пути папки; если путь пуст/недоступен — системный диск.
            string root;
            if (!string.IsNullOrWhiteSpace(targetFolder))
            {
                var info = new DirectoryInfo(targetFolder);
                root = info.Exists ? info.Root.FullName : Path.GetPathRoot(targetFolder) ?? "";
            }
            else
            {
                root = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.System)) ?? "";
            }

            if (string.IsNullOrEmpty(root))
                return new Report(true, ulong.MaxValue, requiredBytes); // не смогли определить — не блокируем.

            var drive = new DriveInfo(root);
            if (!drive.IsReady)
                return new Report(false, 0, requiredBytes);

            ulong free = (ulong)drive.AvailableFreeSpace;
            return new Report(free >= requiredBytes, free, requiredBytes);
        }
        catch (Exception)
        {
            // DriveInfo недоступен (подвешенный диск и т.п.) — скачивание не блокируем.
            return new Report(true, ulong.MaxValue, requiredBytes);
        }
    }
}