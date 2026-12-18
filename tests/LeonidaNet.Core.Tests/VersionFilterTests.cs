using LeonidaNet.Core.Downloading;

namespace LeonidaNet.Core.Tests;

/// <summary>
/// Фильтр версий >= 0.70 (Часть 2 из 3): BuildVersionFilter, отбрасывание старых версий
/// из Merge/Load истории, из GitHub-ленты релизов и из встроенного списка версий.
/// </summary>
public class VersionFilterTests
{
    private static GitHubRelease Release(string tag) => new()
    {
        TagName = tag,
        Name = tag,
        Assets =
        [
            new GitHubAsset
            {
                Name = $"{tag}.zip",
                BrowserDownloadUrl = $"https://github.com/o/r/releases/download/{tag}/{tag}.zip",
            },
        ],
    };

    private static VersionEntry Stored(string tag) => new()
    {
        TagName = tag,
        Assets = [new VersionAssetEntry { Name = $"{tag}.zip", Url = $"https://old/{tag}.zip" }],
    };

    [Theory]
    [InlineData("v0.7.0", true)]      // 0.70 — базовая стабильная
    [InlineData("0.70", true)]        // та же версия в короткой записи
    [InlineData("v0.7.1", true)]
    [InlineData("v0.7.4", true)]
    [InlineData("v1.0.0", true)]
    [InlineData("v2.5", true)]
    [InlineData("v0.7.1-beta", true)]   // prerelease >= 0.70 — поддерживается
    [InlineData("nightly-build", true)] // нераспознанный формат тега — сохраняем (не ломаем)
    [InlineData("v0.6.9", false)]       // ниже 0.70
    [InlineData("v0.5.5", false)]
    [InlineData("v0.1.0", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsSupported_Threshold070(string? tag, bool expected) =>
        Assert.Equal(expected, BuildVersionFilter.IsSupported(tag));

    [Fact]
    public void Merge_DropsVersionsBelow070_FromBothSources()
    {
        var merged = VersionsHistoryStore.Merge(
            [Release("v0.7.1"), Release("v0.6.9"), Release("v0.5.5")],
            [Stored("v0.6.5"), Stored("v0.7.0")]);

        Assert.Equal(["v0.7.1", "v0.7.0"], merged.Select(e => e.TagName));
    }

    [Fact]
    public void Load_DropsOldStoredVersions_FromSavedHistory()
    {
        using var tmp = new TempDir();
        var store = new VersionsHistoryStore(tmp.Root);
        store.Save(new Dictionary<string, List<VersionEntry>>(StringComparer.OrdinalIgnoreCase)
        {
            ["vodka"] = [Stored("v0.7.1"), Stored("v0.6.9"), Stored("v0.5.5")],
        });

        var loaded = store.Load()["vodka"].Select(e => e.TagName);

        Assert.DoesNotContain("v0.6.9", loaded);
        Assert.DoesNotContain("v0.5.5", loaded);
        Assert.Contains("v0.7.1", loaded);
        Assert.Contains("v0.7.0", loaded); // встроенная базовая стабильная
    }

    [Fact]
    public void BuiltInVersions_ContainNoVersionsBelow070()
    {
        foreach (string[] tags in VersionsHistoryStore.BuiltInVersions.Values)
            foreach (string tag in tags)
                Assert.True(BuildVersionFilter.IsSupported(tag), $"встроенная версия {tag} ниже 0.70");
    }

    [Fact]
    public async Task FetchReleaseList_DropsVersionsBelow070()
    {
        const string listJson = """
        [
          {"id":3,"tag_name":"v0.7.1","draft":false,"prerelease":false,"assets":[]},
          {"id":2,"tag_name":"v0.7.0","draft":false,"prerelease":false,"assets":[]},
          {"id":1,"tag_name":"v0.6.9","draft":false,"prerelease":false,"assets":[]}
        ]
        """;
        var handler = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Json(listJson));
        using var http = new HttpClient(handler);
        var resolver = new ReleaseResolver(http);

        var releases = await resolver.FetchReleaseListAsync("skuza-oss/vodka");

        Assert.Equal(["v0.7.1", "v0.7.0"], releases.Select(r => r.TagName));
    }
}