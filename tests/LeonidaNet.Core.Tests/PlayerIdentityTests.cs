namespace LeonidaNet.Core.Tests;

using LeonidaNet.Core.Identity;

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