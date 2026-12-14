using System.Text.Json;
using System.Text.Json.Serialization;

namespace LeonidaNet.Core.Downloading;

/// <summary>One GitHub repository release (schema-conformant subset of the Releases API payload).</summary>
public sealed class GitHubRelease
{
    [JsonPropertyName("id")]
    public long Id { get; set; }

    [JsonPropertyName("tag_name")]
    public string TagName { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("draft")]
    public bool Draft { get; set; }

    [JsonPropertyName("prerelease")]
    public bool PreRelease { get; set; }

    [JsonPropertyName("assets")]
    public List<GitHubAsset> Assets { get; set; } = [];

    /// <summary>Parse a single release object from JSON.</summary>
    public static GitHubRelease Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            var release = JsonSerializer.Deserialize<GitHubRelease>(json)
                          ?? throw new FormatException("Release JSON deserialized to null.");
            release.Assets ??= [];
            return release;
        }
        catch (JsonException e)
        {
            throw new FormatException("Release JSON is not in the expected GitHub Releases format.", e);
        }
    }
}

/// <summary>One downloadable release asset (file).</summary>
public sealed class GitHubAsset
{
    [JsonPropertyName("id")]
    public long Id { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("browser_download_url")]
    public string BrowserDownloadUrl { get; set; } = string.Empty;

    [JsonPropertyName("size")]
    public long Size { get; set; }
}

/// <summary>Parsed line of a SHA256SUMS-style checksum file.</summary>
/// <param name="HexHash">The lowercase-hex SHA-256 digest.</param>
/// <param name="FileName">The file name the digest belongs to (may be a bare name or a path).</param>
public sealed record Sha256Line(string HexHash, string FileName);