using LeonidaNet.Core.Downloading;

namespace LeonidaNet.Core.Tests;

public class Sha256SumsTests
{
    private static readonly string HashA = new('a', 64);
    private static readonly string HashB = new('b', 64);

    [Fact]
    public void Parse_StandardBinaryMarkers_AndPaths()
    {
        var content = string.Join('\n', new[]
        {
            $"{HashA}  Menyoo-DX12-1.0.0.zip",
            $"{HashB} *binary-tool.exe",
            $"{HashA}  ./assets/saves/jason_house_save.zip",
            "# комментарий или мусор — пропускается",
            "короткий-хеш  bad.zip",
        });

        var lines = Sha256Sums.Parse(content);

        Assert.Equal(3, lines.Count);
        Assert.Equal(HashA, lines[0].HexHash);
        Assert.Equal("Menyoo-DX12-1.0.0.zip", lines[0].FileName);
        Assert.Equal(HashB, lines[1].HexHash);
        Assert.Equal("binary-tool.exe", lines[1].FileName);
        // Путь (в т.ч. Unix-разделители) срезан до имени файла.
        Assert.Equal("jason_house_save.zip", lines[2].FileName);
    }

    [Fact]
    public void Parse_UppercaseHash_NormalizedToLower()
    {
        var lines = Sha256Sums.Parse($"{HashA.ToUpperInvariant()}  file.zip");

        Assert.Single(lines);
        Assert.Equal(HashA, lines[0].HexHash);
    }

    [Fact]
    public void Find_ByBaseName_CaseInsensitive()
    {
        var lines = Sha256Sums.Parse($"{HashA}  Some-File.ZIP");

        var found = Sha256Sums.Find(lines, @"dir\some-file.zip");

        Assert.NotNull(found);
        Assert.Equal(HashA, found!.HexHash);
        Assert.Null(Sha256Sums.Find(lines, "missing.zip"));
    }

    [Fact]
    public void Parse_EmptyContent_ReturnsEmpty()
    {
        Assert.Empty(Sha256Sums.Parse(""));
        Assert.Empty(Sha256Sums.Parse("\n \n"));
    }
}