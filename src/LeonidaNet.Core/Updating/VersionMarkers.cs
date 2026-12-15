namespace LeonidaNet.Core.Updating;

/// <summary>
/// Файлы-маркеры установленных версий компонентов (теги GitHub-релизов):
/// сборка Vodka — '.leonidanet-version' внутри каталога сборки, мод — 'mod.version'
/// в '_LeonidaNet', аддон — '.addon-version' рядом с .exe лаунчера.
/// Отсутствующий/пустой/битый файл → null («версия неизвестна» → компонента подлежит обновлению).
/// </summary>
public static class VersionMarkers
{
    public const string BuildMarkerName = ".leonidanet-version";
    public const string ModMarkerName = "mod.version";
    public const string AddonMarkerName = ".addon-version";

    public static string? Read(string path)
    {
        try
        {
            if (!File.Exists(path))
                return null;
            string text = File.ReadAllText(path).Trim();
            return text.Length == 0 ? null : text;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static void Write(string path, string tag)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(path, tag);
    }
}