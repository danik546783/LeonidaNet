using System.Net;
using LeonidaNet.Core.Downloading;

namespace LeonidaNet.Core.Tests;

public class ReleaseResolverTests
{
    private const string SingleReleaseJson = """
    {"id":1,"tag_name":"v1.2.0","name":"v1.2.0","draft":false,"prerelease":false,"assets":[
      {"id":10,"name":"Menyoo-DX12-1.2.0.zip","browser_download_url":"https://github.com/o/r/releases/download/v1.2.0/Menyoo-DX12-1.2.0.zip","size":123},
      {"id":11,"name":"SHA256SUMS.txt","browser_download_url":"https://github.com/o/r/releases/download/v1.2.0/SHA256SUMS.txt","size":90}
    ]}
    """;

    [Fact]
    public async Task ResolveLatest_UsesLatestEndpoint_ParsesReleaseAndSetsHeaders()
    {
        var handler = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Json(SingleReleaseJson));
        using var http = new HttpClient(handler);
        var resolver = new ReleaseResolver(http);

        var release = await resolver.ResolveLatestAsync("joeplenty/menyoo-dx12");

        Assert.Equal("v1.2.0", release.TagName);
        Assert.Equal(2, release.Assets.Count);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("https://api.github.com/repos/joeplenty/menyoo-dx12/releases/latest", request.Uri.ToString());
        Assert.Equal("LeonidaNet-Launcher", request.Headers["User-Agent"]);
    }

    [Fact]
    public async Task ResolveLatest_Latest404_FallsBackToList_SkipsUnstable()
    {
        const string listJson = """
        [
          {"id":3,"tag_name":"v2.0.0-beta.1","draft":false,"prerelease":true,"assets":[]},
          {"id":2,"tag_name":"v1.1.0","draft":false,"prerelease":false,"assets":[{"id":20,"name":"app.zip","browser_download_url":"https://github.com/o/r/releases/download/v1.1.0/app.zip","size":5}]},
          {"id":1,"tag_name":"v0.9.0-draft","draft":true,"prerelease":false,"assets":[]}
        ]
        """;
        var handler = new StubHttpMessageHandler(req =>
            req.RequestUri!.AbsolutePath.EndsWith("/releases/latest")
                ? StubHttpMessageHandler.Json("{}", HttpStatusCode.NotFound)
                : StubHttpMessageHandler.Json(listJson));
        using var http = new HttpClient(handler);
        var resolver = new ReleaseResolver(http);

        var release = await resolver.ResolveLatestAsync("skuza-oss/vodka");

        Assert.Equal("v1.1.0", release.TagName);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Contains("per_page=20", handler.Requests[1].Uri.Query);
    }

    [Fact]
    public async Task ResolveLatest_RepoNotFound_ThrowsWithPrivateHint()
    {
        var handler = new StubHttpMessageHandler(
            _ => StubHttpMessageHandler.Json("{\"message\":\"Not Found\"}", HttpStatusCode.NotFound));
        using var http = new HttpClient(handler);
        var resolver = new ReleaseResolver(http);

        var ex = await Assert.ThrowsAsync<DownloadException>(
            () => resolver.ResolveLatestAsync("danik546783/LeonidaNet"));

        Assert.Contains("приватный", ex.Message);
    }

    [Fact]
    public async Task ResolveLatest_OnlyUnstableReleases_Throws()
    {
        const string listJson = """
        [
          {"id":2,"tag_name":"v2.0.0-rc1","draft":false,"prerelease":true,"assets":[]},
          {"id":1,"tag_name":"v1.0.0-d","draft":true,"prerelease":false,"assets":[]}
        ]
        """;
        var handler = new StubHttpMessageHandler(req =>
            req.RequestUri!.AbsolutePath.EndsWith("/releases/latest")
                ? StubHttpMessageHandler.Json("{}", HttpStatusCode.NotFound)
                : StubHttpMessageHandler.Json(listJson));
        using var http = new HttpClient(handler);
        var resolver = new ReleaseResolver(http);

        var ex = await Assert.ThrowsAsync<DownloadException>(
            () => resolver.ResolveLatestAsync("owner/name"));

        Assert.Contains("стабильных", ex.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-repo")]
    [InlineData("owner/name/extra")]
    public async Task ResolveLatest_InvalidRepoFormat_ThrowsArgumentException(string repo)
    {
        var handler = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Json("{}"));
        using var http = new HttpClient(handler);
        var resolver = new ReleaseResolver(http);

        await Assert.ThrowsAsync<ArgumentException>(() => resolver.ResolveLatestAsync(repo));
    }

    [Fact]
    public async Task ResolveLatest_RateLimited403_ThrowsWithHint()
    {
        var handler = new StubHttpMessageHandler(
            _ => StubHttpMessageHandler.Json("{\"message\":\"rate limit\"}", HttpStatusCode.Forbidden));
        using var http = new HttpClient(handler);
        var resolver = new ReleaseResolver(http);

        var ex = await Assert.ThrowsAsync<DownloadException>(
            () => resolver.ResolveLatestAsync("owner/name"));

        Assert.Contains("rate-limit", ex.Message);
    }

    [Fact]
    public async Task ResolveAsset_PicksAssetByExactName_CaseInsensitive()
    {
        var handler = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Json(SingleReleaseJson));
        using var http = new HttpClient(handler);
        var resolver = new ReleaseResolver(http);

        var (release, asset) = await resolver.ResolveAssetAsync("joeplenty/menyoo-dx12", "sha256sums.txt");

        Assert.Equal("v1.2.0", release.TagName);
        Assert.Equal("SHA256SUMS.txt", asset.Name);
    }
}