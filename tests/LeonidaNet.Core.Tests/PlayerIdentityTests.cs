namespace LeonidaNet.Core.Tests;

using System.Net;
using LeonidaNet.Core.Identity;
using LeonidaNet.Core.Net;

/// <summary>§3.7 HWID-бейдж и валидация ника (латиница, reserved-имена — AGENTS.md §4).</summary>
public class PlayerIdentityTests
{
    [Fact]
    public void GetHwid_FromMachineGuid()
    {
        var store = new StubRegistryStore();
        store.Seed(@"HKLM\SOFTWARE\Microsoft\Cryptography", "MachineGuid",
            "d9db8c8e-1111-2222-3333-444455556666");

        Assert.Equal("d9db8c8e-1111-2222-3333-444455556666", PlayerIdentity.GetHwid(store));
    }

    [Fact]
    public void GetHwid_NoGuid_FallbackStable()
    {
        var store = new StubRegistryStore();

        string hwid = PlayerIdentity.GetHwid(store);

        Assert.StartsWith("machine-", hwid);
        Assert.Equal(hwid, PlayerIdentity.GetHwid(new StubRegistryStore()));
    }

    [Fact]
    public void FormatShort_First8Upper()
    {
        Assert.Equal("D9DB8C8E", PlayerIdentity.FormatShort("d9db8c8e-1111"));
        Assert.Equal("AB", PlayerIdentity.FormatShort("ab"));
    }

    [Theory]
    [InlineData("d9db8c8e-1111-2222-3333-444455556666", "d9db8c8e111122223333444455556666")]
    [InlineData("D9DB8C8E-1111-2222-3333-444455556666", "d9db8c8e111122223333444455556666")]
    [InlineData("d9db8c8e111122223333444455556666", "d9db8c8e111122223333444455556666")] // уже канон
    [InlineData("  d9db8c8e-1111-2222-3333-444455556666  ", "d9db8c8e111122223333444455556666")]
    public void Canonicalize_GuidTo32LowerHex(string input, string expected)
    {
        Assert.Equal(expected, PlayerIdentity.Canonicalize(input));
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData("machine-abc123", "machine-abc123")] // не-GUID fallback → trim+lower как есть
    public void Canonicalize_NonGuid_PassesThrough(string? input, string expected)
    {
        Assert.Equal(expected, PlayerIdentity.Canonicalize(input));
    }

    [Theory]
    [InlineData("Danik", true)]
    [InlineData("dan_546", true)]
    [InlineData("no", false)]                       // короче MinLength
    [InlineData("нет-ника", false)]                 // не латиница
    [InlineData("has space", false)]
    [InlineData("Creator", false)]                  // reserved
    [InlineData("admin", false)]
    public void NicknameValidator_Matrix(string nickname, bool expected)
    {
        Assert.Equal(expected, NicknameValidator.IsValid(nickname));
    }

    [Fact]
    public void NicknameValidator_Hints()
    {
        Assert.Contains("латинск", NicknameValidator.ErrorHint("привет"));
        Assert.Contains("зарезервированное", NicknameValidator.ErrorHint("creator"));
        Assert.Contains("пустым", NicknameValidator.ErrorHint(""));
    }
}

/// <summary>VPS API-клиент (deploy_vps/relay_monitor.py): /status и /profile без реальной сети.</summary>
public class VpsApiClientTests
{
    [Fact]
    public async Task FetchStatus_ParsesJson()
    {
        var stub = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Json(
            """{"online":7,"max_players":25,"ts":1734300000}"""));
        using var http = new HttpClient(stub);
        var api = new VpsApiClient(http);

        var result = await api.FetchStatusAsync("82.24.145.109", 27026);

        Assert.NotNull(result);
        Assert.Equal(7, result!.Online);
        Assert.Equal(25, result.MaxPlayers);
        Assert.Equal(new Uri("http://82.24.145.109:27026/status"), stub.Requests[0].Uri);
        Assert.Equal(HttpMethod.Get, stub.Requests[0].Method);
    }

    [Fact]
    public async Task FetchStatus_NonSuccessOrNull_ReturnsNull()
    {
        var stub = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Text("boom", HttpStatusCode.BadGateway));
        using var http = new HttpClient(stub);
        var api = new VpsApiClient(http);

        Assert.Null(await api.FetchStatusAsync("10.0.0.1", 27026));
    }

    [Fact]
    public async Task UploadProfile_PostsJsonBody()
    {
        var stub = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Json("""{"ok":true}"""));
        using var http = new HttpClient(stub);
        var api = new VpsApiClient(http);

        bool ok = await api.UploadProfileAsync("82.24.145.109", 27026, new ProfileUploadRequest
        {
            Hwid = "d9db8c8e111122223333444455556666",
            Nickname = "Danik",
            SkinId = 42,
            Weight = 3,
            Style = 5,
        });

        Assert.True(ok);
        Assert.Equal(HttpMethod.Post, stub.Requests[0].Method);
        Assert.Equal(new Uri("http://82.24.145.109:27026/profile"), stub.Requests[0].Uri);
        Assert.Contains("\"hwid\":\"d9db8c8e111122223333444455556666\"", stub.Bodies[0]);
        Assert.Contains("\"skin_id\":42", stub.Bodies[0]);
        Assert.Contains("\"nickname\":\"Danik\"", stub.Bodies[0]);
    }
}