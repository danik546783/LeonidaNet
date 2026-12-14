using LeonidaNet.Core.Downloading;

namespace LeonidaNet.Core.Tests;

public class AssetPickerTests
{
    private static GitHubAsset A(string name, long id = 0) => new()
    {
        Id = id,
        Name = name,
        BrowserDownloadUrl = $"https://github.com/o/r/releases/download/v1/{name}",
    };

    [Fact]
    public void Pick_ExactName_CaseInsensitive()
    {
        var assets = new[] { A("LeonidaNet_Addon.dll", 1), A("other.dll", 2) };

        var picked = AssetPicker.Pick(assets, "leonidanet_addon.dll", "addon");

        Assert.Equal("LeonidaNet_Addon.dll", picked.Name);
        Assert.Equal(1, picked.Id);
    }

    [Fact]
    public void Pick_GlobStar_MatchesSingleAsset()
    {
        var assets = new[] { A("Menyoo-DX12-1.0.0.zip", 7), A("README.txt"), A("larp-nvidia.zip") };

        var picked = AssetPicker.Pick(assets, "Menyoo-DX12-*.zip", "mod");

        Assert.Equal("Menyoo-DX12-1.0.0.zip", picked.Name);
    }

    [Fact]
    public void Pick_GlobQuestionMark_MatchesExactlyOneChar()
    {
        var assets = new[] { A("save-1.zip", 1), A("save-10.zip", 2) };

        var picked = AssetPicker.Pick(assets, "save-?.zip", "saves");

        Assert.Equal("save-1.zip", picked.Name);
        Assert.Equal(1, picked.Id);
    }

    [Fact]
    public void Pick_GlobAmbiguous_Throws()
    {
        var assets = new[] { A("a-1.zip"), A("a-2.zip") };

        var ex = Assert.Throws<DownloadException>(() => AssetPicker.Pick(assets, "*.zip", "mod"));

        Assert.Contains("неоднозначен", ex.Message);
    }

    [Fact]
    public void Pick_NoMatch_Throws_ListingAvailableNames()
    {
        var assets = new[] { A("first.zip"), A("second.zip") };

        var ex = Assert.Throws<DownloadException>(() => AssetPicker.Pick(assets, "missing-*.zip", "mod"));

        Assert.Contains("first.zip", ex.Message);
        Assert.Contains("second.zip", ex.Message);
    }

    [Fact]
    public void Pick_EmptyAssetList_Throws()
    {
        var ex = Assert.Throws<DownloadException>(
            () => AssetPicker.Pick(Array.Empty<GitHubAsset>(), "*.zip", "mod"));

        Assert.Contains("нет ни одного asset", ex.Message);
    }

    [Fact]
    public void Pick_NullAssets_ThrowsArgumentNull()
    {
        Assert.Throws<ArgumentNullException>(() => AssetPicker.Pick(null!, "*.zip", "mod"));
    }
}