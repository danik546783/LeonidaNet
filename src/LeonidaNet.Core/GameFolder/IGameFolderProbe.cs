namespace LeonidaNet.Core.GameFolder;

/// <summary>
/// Абстракция файловой системы для сканера папки игры (ROADMAP §3.2) —
/// тестируемость: реальный диск (RealGameFolderProbe) или in-memory заглушка в тестах.
/// </summary>
public interface IGameFolderProbe
{
    /// <summary>Готовые корени дисков (типа 'C:\'), без съёмных/сетевых.</summary>
    IReadOnlyList<string> GetDriveRoots();

    bool DirectoryExists(string path);

    bool FileExists(string path);

    /// <summary>Вложенные каталоги первого уровня; при ошибке доступа — пустой список.</summary>
    IReadOnlyList<string> EnumerateSubDirectories(string path);
}

/// <summary>Реальная файловая система: DriveInfo + Directory/File API с защитой от ошибок доступа.</summary>
public sealed class RealGameFolderProbe : IGameFolderProbe
{
    public IReadOnlyList<string> GetDriveRoots()
    {
        try
        {
            return DriveInfo.GetDrives()
                .Where(d => d.IsReady && d.DriveType == DriveType.Fixed)
                .Select(d => d.RootDirectory.FullName)
                .ToList();
        }
        catch (IOException)
        {
            return Array.Empty<string>();
        }
        catch (UnauthorizedAccessException)
        {
            return Array.Empty<string>();
        }
    }

    public bool DirectoryExists(string path)
    {
        try
        {
            return Directory.Exists(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    public bool FileExists(string path)
    {
        try
        {
            return File.Exists(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    public IReadOnlyList<string> EnumerateSubDirectories(string path)
    {
        try
        {
            return Directory.EnumerateDirectories(path).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Array.Empty<string>();
        }
    }
}