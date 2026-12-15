using System.Net;
using LeonidaNet.Core.Downloading;

namespace LeonidaNet.Core.Tests;

/// <summary>
/// История версий сборок (versions_history.json): слияние GitHub-релизов со старой
/// историей (ссылки не теряются), хранилище файл↔объект, LatestStableTag.
/// </summary>
public class VersionsHistoryTests
{
    private static GitHubRelease Release(string tag, bool prerelease = false, bool draft = false) => new()
    {
        TagName = tag,
        Name = tag,
        Draft = draft,
        PreRelease = prerelease,
        Assets =
        [
            new GitHubAsset
            {
                Name = $"{tag}.zip",
                BrowserDownloadUrl = $"https://github.com/o/r/releases/download/{tag}/{tag}.zip",
                Size = 100,
            },
        ],
    };

    private static VersionEntry Stored(string tag, string url = "old-url") => new()
    {
        TagName = tag,
        Assets = [new VersionAssetEntry { Name = $"{tag}.zip", Url = url, Size = 1 }],
    };

    [Fact]
    public void Merge_EmptyHistory_ReturnsStableOnly_SkipsDraft()
    {
        var merged = VersionsHistoryStore.Merge(
            [Release("v0.7.1"), Release("v0.7.0-d", draft: true), Release("v0.6.9")], stored: null);

        Assert.Equal(["v0.7.1", "v0.6.9"], merged.Select(e => e.TagName));
        Assert.All(merged, e => Assert.Single(e.Assets));
    }

    [Fact]
    public void Merge_KeepsOldStoredEntries_NeverLosesLinks()
    {
        // GitHub почистили релизы: API вернул только новые — старые из истории обязаны остаться.
        var merged = VersionsHistoryStore.Merge(
            [Release("v0.7.1")], [Stored("v0.6.9", "https://old/v0.6.9.zip"), Stored("v0.5.0")]);

        Assert.Equal(["v0.7.1", "v0.6.9", "v0.5.0"], merged.Select(e => e.TagName));
        Assert.Equal("https://old/v0.6.9.zip", merged[1].Assets[0].Url); // ссылка сохранена
    }

    [Fact]
    public void Merge_DedupesByTag_FetchedVersionWins()
    {
        var merged = VersionsHistoryStore.Merge(
            [Release("v0.7.0")], [Stored("v0.7.0", "stale-url"), Stored("v0.6.9")]);

        Assert.Equal(["v0.7.0", "v0.6.9"], merged.Select(e => e.TagName));
        Assert.Equal(
            "https://github.com/o/r/releases/download/v0.7.0/v0.7.0.zip",
            merged[0].Assets[0].Url); // свежая ссылка из API заменила устаревшую
    }

    [Fact]
    public void Merge_IsCaseInsensitiveOnTag()
    {
        var merged = VersionsHistoryStore.Merge([Release("v0.7.0")], [Stored("V0.7.0")]);
        Assert.Single(merged);
    }

    [Fact]
    public void LatestStableTag_FirstNonPrerelease()
    {
        var entries = new List<VersionEntry> { Stored("v0.8.0-beta"), Stored("v0.7.1"), Stored("v0.7.0") };
        entries[0].PreRelease = true;

        Assert.Equal("v0.7.1", VersionsHistoryStore.LatestStableTag(entries));
        Assert.Null(VersionsHistoryStore.LatestStableTag([]));
    }

    [Fact]
    public void Store_SaveLoad_RoundTrip_PreservesTagsAndUrls()
    {
        using var tmp = new TempDir();
        var store = new VersionsHistoryStore(tmp.Root);

        store.Save(new Dictionary<string, List<VersionEntry>>(StringComparer.OrdinalIgnoreCase)
        {
            ["vodka"] = [Stored("v0.7.1"), Stored("v0.6.9")],
            ["larpcity"] = [Stored("v1.3.0")],
        });

        var loaded = store.Load();
        // Сохранённые записи — первыми; в хвост дописаны встроенные дефолты без дублей.
        Assert.Equal(["v0.7.1", "v0.6.9", "v0.5.5"], loaded["vodka"].Select(e => e.TagName));
        Assert.Equal("old-url", loaded["vodka"][0].Assets[0].Url);
        Assert.Equal(["v1.3.0", "v1.3.1", "v1.2.4"], loaded["larpcity"].Select(e => e.TagName));
    }

    [Fact]
    public void Store_MissingOrCorruptFile_ReturnsBuiltInDefaultVersions()
    {
        using var tmp = new TempDir();
        var store = new VersionsHistoryStore(tmp.Root);

        // Файла нет: стартовый список проверенных версий — сразу несколько на выбор.
        Assert.Equal(["v1.3.1", "v1.3.0", "v1.2.4"], store.Load()["larpcity"].Select(e => e.TagName));
        Assert.Equal(["v0.7.1", "v0.5.5"], store.Load()["vodka"].Select(e => e.TagName));

        File.WriteAllText(Path.Combine(tmp.Root, VersionsHistoryStore.FileName), "{ битый json");
        Assert.Equal(["v0.7.1", "v0.5.5"], store.Load()["vodka"].Select(e => e.TagName)); // битый файл — тоже дефолты
    }

    [Fact]
    public void Store_LatestStableTag_OnBuiltInDefaults()
    {
        using var tmp = new TempDir();
        var store = new VersionsHistoryStore(tmp.Root);

        // Первая самая свежая непроходная (не prerelease) запись и есть latest.
        Assert.Equal("v1.3.1", VersionsHistoryStore.LatestStableTag(store.Load()["larpcity"]));
        Assert.Equal("v0.7.1", VersionsHistoryStore.LatestStableTag(store.Load()["vodka"]));
    }

    [Fact]
    public void Store_DefaultFileIsVersionsHistoryJson()
    {
        using var tmp = new TempDir();
        var store = new VersionsHistoryStore(tmp.Root);
        store.Save(new Dictionary<string, List<VersionEntry>>(StringComparer.OrdinalIgnoreCase));

        Assert.True(File.Exists(Path.Combine(tmp.Root, "versions_history.json")));
    }

    [Fact]
    public async Task Resolver_FetchReleaseList_UsesPerPage15_AndSkipsDrafts()
    {
        const string listJson = """
        [
          {"id":3,"tag_name":"v0.7.1","draft":false,"prerelease":false,"assets":[]},
          {"id":2,"tag_name":"v0.7.0-d","draft":true,"prerelease":false,"assets":[]},
          {"id":1,"tag_name":"v0.6.9","draft":false,"prerelease":false,"assets":[]}
        ]
        """;
        var handler = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Json(listJson));
        using var http = new HttpClient(handler);
        var resolver = new ReleaseResolver(http);

        var releases = await resolver.FetchReleaseListAsync("skuza-oss/vodka");

        Assert.Equal(["v0.7.1", "v0.6.9"], releases.Select(r => r.TagName));
        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://api.github.com/repos/skuza-oss/vodka/releases?per_page=15", request.Uri.ToString());
    }

    [Fact]
    public async Task Resolver_FetchReleaseList_AllowsPrereleases_SkipsOnlyDrafts()
    {
        // Старые версии сборки часто помечены Pre-release — они обязаны попадать в список версий.
        const string listJson = """
        [
          {"id":4,"tag_name":"v1.4.0-rc1","draft":false,"prerelease":true,"assets":[]},
          {"id":3,"tag_name":"v1.3.1","draft":false,"prerelease":false,"assets":[]},
          {"id":2,"tag_name":"secret-draft","draft":true,"prerelease":false,"assets":[]},
          {"id":1,"tag_name":"v1.2.4","draft":false,"prerelease":true,"assets":[]}
        ]
        """;
        var handler = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Json(listJson));
        using var http = new HttpClient(handler);
        var resolver = new ReleaseResolver(http);

        var releases = await resolver.FetchReleaseListAsync("skuza-oss/larpcity");

        Assert.Equal(["v1.4.0-rc1", "v1.3.1", "v1.2.4"], releases.Select(r => r.TagName));
    }

    [Fact]
    public async Task Resolver_ResolveAssetByTag_UsesTagsEndpoint()
    {
        const string releaseJson = """
        {"id":7,"tag_name":"v0.7.0","draft":false,"prerelease":false,"assets":[
          {"id":70,"name":"vodka-0.7.0.zip","browser_download_url":"https://github.com/o/r/releases/download/v0.7.0/vodka-0.7.0.zip","size":5}
        ]}
        """;
        var handler = new StubHttpMessageHandler(req =>
            req.RequestUri!.AbsolutePath.EndsWith("/releases/tags/v0.7.0")
                ? StubHttpMessageHandler.Json(releaseJson)
                : StubHttpMessageHandler.Json("{}", HttpStatusCode.NotFound));
        using var http = new HttpClient(handler);
        var resolver = new ReleaseResolver(http);

        var (release, asset) = await resolver.ResolveAssetAsync("skuza-oss/vodka", "*.zip", tag: "v0.7.0");

        Assert.Equal("v0.7.0", release.TagName);
        Assert.Equal("vodka-0.7.0.zip", asset.Name);
        Assert.Contains("/releases/tags/v0.7.0", handler.Requests[0].Uri.ToString());
    }

    [Fact]
    public async Task Resolver_ResolveAssetByTag_Tag404_FallsBackToReleaseList()
    {
        const string listJson = """
        [{"id":1,"tag_name":"v0.6.9","draft":false,"prerelease":false,"assets":[
          {"id":10,"name":"vodka-0.6.9.zip","browser_download_url":"https://github.com/o/r/releases/download/v0.6.9/vodka-0.6.9.zip","size":5}
        ]}]
        """;
        var handler = new StubHttpMessageHandler(req =>
            req.RequestUri!.AbsolutePath.Contains("/tags/")
                ? StubHttpMessageHandler.Json("{}", HttpStatusCode.NotFound)
                : StubHttpMessageHandler.Json(listJson));
        using var http = new HttpClient(handler);
        var resolver = new ReleaseResolver(http);

        var (release, asset) = await resolver.ResolveAssetAsync("skuza-oss/vodka", "*.zip", tag: "v0.6.9");

        Assert.Equal("v0.6.9", release.TagName);
        Assert.Equal("vodka-0.6.9.zip", asset.Name);
        Assert.Contains("per_page=100", handler.Requests[1].Uri.Query);
    }

    [Fact]
    public async Task Resolver_ResolveAssetByTag_TagNotFoundAnywhere_Throws()
    {
        var handler = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Json("[]"));
        using var http = new HttpClient(handler);
        var resolver = new ReleaseResolver(http);

        await Assert.ThrowsAsync<DownloadException>(
            () => resolver.ResolveAssetAsync("skuza-oss/vodka", "*.zip", tag: "v9.9.9"));
    }
}