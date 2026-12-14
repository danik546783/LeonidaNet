namespace LeonidaNet.Core.Manifest;

/// <summary>
/// Манифест не прошёл валидацию: сломанный JSON, отсутствующие поля
/// или некорректные значения (ROADMAP.md §0).
/// </summary>
public sealed class ManifestParseException : Exception
{
    public ManifestParseException(string message)
        : base(message)
    {
    }

    public ManifestParseException(string message, Exception inner)
        : base(message, inner)
    {
    }
}