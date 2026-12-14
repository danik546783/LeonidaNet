using System.Text.RegularExpressions;
using LeonidaNet.Core.Manifest;

namespace LeonidaNet.Core.Tests;

public class ManifestParserTests
{
    /// <summary>Копия актуального manifest.json из корня репозитория (ROADMAP §0).</summary>
    private const string ValidManifestJson = """
{
  "manifest_version": 2,
  "launcher": { "repo": "danik546783/LeonidaNet", "asset": "LeonidaNet.exe" },
  "mod": { "repo": "joeplenty/menyoo-dx12", "asset_pattern": "Menyoo-DX12-*.zip", "proxy": "version" },
  "runners": [
    { "id": "larpcity", "repo": "larpcity/larp", "platforms": ["nvidia", "amd"] },
    { "id": "vodka", "repo": "skuza-oss/vodka", "platforms": ["amd"] }
  ],
  "addon": { "repo": "danik546783/LeonidaNet-Addon", "asset": "LeonidaNet_Addon.dll" },
  "clean_save": { "repo": "danik546783/LeonidaNet", "asset": "jason_house_save.zip", "sha256": "<фикс>" },
  "relays": [
    { "host": "169.40.37.158", "port": 27019 },
    { "host": "169.40.37.158", "port": 27020 },
    { "host": "169.40.37.158", "port": 27021 }
  ],
  "telegram_url": "https://t.me/nok01101",
  "donate_url": "https://www.donationalerts.com/r/djkidxd"
}
""";

    [Fact]
    public void Parse_ValidManifest_ReturnsAllSections()
    {
        var m = ManifestParser.Parse(ValidManifestJson);

        Assert.Equal(2, m.ManifestVersion);
        Assert.Equal("danik546783/LeonidaNet", m.Launcher.Repo);
        Assert.Equal("LeonidaNet.exe", m.Launcher.Asset);
        Assert.Equal("joeplenty/menyoo-dx12", m.Mod.Repo);
        Assert.Equal("Menyoo-DX12-*.zip", m.Mod.AssetPattern);
        Assert.Equal("version", m.Mod.Proxy);
        Assert.Equal(2, m.Runners.Count);
        Assert.Equal("larpcity", m.Runners[0].Id);
        Assert.Equal("vodka", m.Runners[1].Id);
        Assert.Equal("danik546783/LeonidaNet-Addon", m.Addon.Repo);
        Assert.Equal("LeonidaNet_Addon.dll", m.Addon.Asset);
        Assert.Equal("jason_house_save.zip", m.CleanSave.Asset);
        Assert.Equal("https://t.me/nok01101", m.TelegramUrl);
        Assert.Equal("https://www.donationalerts.com/r/djkidxd", m.DonateUrl);
    }

    [Fact]
    public void Parse_ValidManifest_RelaysMatchVps()
    {
        var m = ManifestParser.Parse(ValidManifestJson);

        Assert.Equal(3, m.Relays.Count);
        Assert.All(m.Relays, r => Assert.Equal("169.40.37.158", r.Host));
        Assert.Equal(new[] { 27019, 27020, 27021 }, m.Relays.Select(r => r.Port));
        Assert.Equal("169.40.37.158:27019", m.Relays[0].ToString());
    }

    [Fact]
    public void Parse_ActualRepoManifestJson_PassesValidation()
    {
        var path = FindRepoManifest();
        Assert.NotNull(path); // manifest.json обязан лежать в корне репозитория

        var m = ManifestParser.ParseFile(path!);
        Assert.Equal(2, m.ManifestVersion);
        Assert.Equal(3, m.Relays.Count);
        Assert.Contains(m.Relays, r => r.Port == 27019);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public void Parse_WrongManifestVersion_Throws(int version)
    {
        var json = ValidManifestJson.Replace("\"manifest_version\": 2", $"\"manifest_version\": {version}");
        Assert.Throws<ManifestParseException>(() => ManifestParser.Parse(json));
    }

    [Fact]
    public void Parse_EmptyRelays_Throws()
    {
        var json = ReplaceTopLevelArray(ValidManifestJson, "relays", "[]");
        Assert.Throws<ManifestParseException>(() => ManifestParser.Parse(json));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(70000)]
    public void Parse_InvalidRelayPort_Throws(int port)
    {
        var json = ValidManifestJson.Replace("\"port\": 27019", $"\"port\": {port}");
        Assert.Throws<ManifestParseException>(() => ManifestParser.Parse(json));
    }

    [Fact]
    public void Parse_DuplicateRelayEndpoint_Throws()
    {
        var json = ValidManifestJson.Replace("\"port\": 27020", "\"port\": 27019");
        Assert.Throws<ManifestParseException>(() => ManifestParser.Parse(json));
    }

    [Fact]
    public void Parse_EmptyRunners_Throws()
    {
        var json = ReplaceTopLevelArray(ValidManifestJson, "runners", "[]");
        Assert.Throws<ManifestParseException>(() => ManifestParser.Parse(json));
    }

    [Fact]
    public void Parse_DuplicateRunnerId_Throws()
    {
        var json = ValidManifestJson.Replace("\"id\": \"vodka\"", "\"id\": \"larpcity\"");
        Assert.Throws<ManifestParseException>(() => ManifestParser.Parse(json));
    }

    [Theory]
    [InlineData("xbox")]
    [InlineData("")]
    public void Parse_UnknownPlatform_Throws(string platform)
    {
        var json = ValidManifestJson.Replace(
            "\"platforms\": [\"nvidia\", \"amd\"]",
            $"\"platforms\": [\"{platform}\"]");
        Assert.Throws<ManifestParseException>(() => ManifestParser.Parse(json));
    }

    [Fact]
    public void Parse_EmptyPlatforms_Throws()
    {
        var json = ValidManifestJson.Replace(
            "\"platforms\": [\"nvidia\", \"amd\"]",
            "\"platforms\": []");
        Assert.Throws<ManifestParseException>(() => ManifestParser.Parse(json));
    }

    [Theory]
    [InlineData("not-a-repo")]
    [InlineData("owner/")]
    [InlineData("/name")]
    public void Parse_BadRepoFormat_Throws(string repo)
    {
        var json = ValidManifestJson.Replace("\"repo\": \"larpcity/larp\"", $"\"repo\": \"{repo}\"");
        Assert.Throws<ManifestParseException>(() => ManifestParser.Parse(json));
    }

    [Theory]
    [InlineData("t.me/nok01101")]
    [InlineData("ftp://example.com")]
    [InlineData("")]
    public void Parse_InvalidUrl_Throws(string url)
    {
        var json = ValidManifestJson.Replace(
            "\"telegram_url\": \"https://t.me/nok01101\"",
            $"\"telegram_url\": \"{url}\"");
        Assert.Throws<ManifestParseException>(() => ManifestParser.Parse(json));
    }

    [Fact]
    public void Parse_BrokenJson_Throws()
    {
        Assert.Throws<ManifestParseException>(() => ManifestParser.Parse("{ manifest_version: 2, ..."));
    }

    [Fact]
    public void Sha256_PlaceholderNotPinned_RealHashPinned()
    {
        var m = ManifestParser.Parse(ValidManifestJson);
        Assert.False(m.CleanSave.IsSha256Pinned); // «<фикс>» — плейсхолдер, не настоящий хеш

        var json = ValidManifestJson.Replace(
            "<фикс>",
            "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855");
        var pinned = ManifestParser.Parse(json);
        Assert.True(pinned.CleanSave.IsSha256Pinned);
    }

    [Fact]
    public void GetRunnerForPlatform_SelectsCorrectBranch()
    {
        var m = ManifestParser.Parse(ValidManifestJson);

        Assert.Equal("larpcity", m.GetRunnerForPlatform("nvidia")?.Id);
        Assert.Equal("larpcity", m.GetRunnerForPlatform("amd")?.Id); // первый совпавший в манифесте
        Assert.Null(m.GetRunnerForPlatform("intel"));
    }

    [Fact]
    public void GetRunnerForPlatform_CaseInsensitive()
    {
        var json = ValidManifestJson.Replace(
            "\"platforms\": [\"nvidia\", \"amd\"]",
            "\"platforms\": [\"NVIDIA\"]");
        var m = ManifestParser.Parse(json); // парсер нормализует регистр
        Assert.Equal("larpcity", m.GetRunnerForPlatform("nvidia")?.Id);
    }

    /// <summary>Заменяет верхнеуровневый массив по ключу (учитывает вложенные скобки).</summary>
    private static string ReplaceTopLevelArray(string json, string key, string newArray)
    {
        var keyIndex = json.IndexOf($"\"{key}\":", StringComparison.Ordinal);
        Assert.True(keyIndex >= 0, $"ключ '{key}' не найден");
        var open = json.IndexOf('[', keyIndex);
        Assert.True(open >= 0);

        var depth = 0;
        var end = -1;
        for (var i = open; i < json.Length; i++)
        {
            if (json[i] == '[') depth++;
            else if (json[i] == ']')
            {
                depth--;
                if (depth == 0)
                {
                    end = i;
                    break;
                }
            }
        }

        Assert.True(end > open, "массив не закрыт");
        return json[..open] + newArray + json[(end + 1)..];
    }

    /// <summary>Ищет manifest.json, поднимаясь от bin-папки тестов к корню репозитория.</summary>
    private static string? FindRepoManifest()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "manifest.json");
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        return null;
    }
}