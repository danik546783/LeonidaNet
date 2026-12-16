using LeonidaNet.Core.GameFolder;

namespace LeonidaNet.Core.Tests;

/// <summary>
/// GameFileIntegrity: SDL3.dll + непустые .rpf перед «▶ ИГРАТЬ» (недокопированная
/// игра не должна доходить до vodka.exe). Сценарии на изолированных temp-каталогах.
/// </summary>
public class GameFileIntegrityTests
{
    private static string MakeFile(string dir, string name, int bytes = 64)
    {
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, name);
        File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    [Fact]
    public void ValidFolder_Sdl3AndRpf_Ok()
    {
        using var tmp = new TempDir();
        MakeFile(tmp.Root, "SDL3.dll");
        MakeFile(tmp.Root, "game.rpf");

        GameFileCheck check = GameFileIntegrity.ValidateFolder(tmp.Root);

        Assert.Equal(GameFileIssue.None, check.Issue);
        Assert.Null(check.IssueFile);
    }

    [Fact]
    public void RpfInSubfolder_Counts()
    {
        using var tmp = new TempDir();
        MakeFile(tmp.Root, "SDL3.dll");
        MakeFile(Path.Combine(tmp.Root, "sub"), "data.rpf", 128);

        Assert.Equal(GameFileIssue.None, GameFileIntegrity.ValidateFolder(tmp.Root).Issue);
    }

    [Fact]
    public void MissingSdl3_Reported()
    {
        using var tmp = new TempDir();
        MakeFile(tmp.Root, "game.rpf");

        GameFileCheck check = GameFileIntegrity.ValidateFolder(tmp.Root);

        Assert.Equal(GameFileIssue.MissingSdl3, check.Issue);
        Assert.Equal("SDL3.dll", check.IssueFile);
    }

    [Fact]
    public void NoRpf_Archives_Reported()
    {
        using var tmp = new TempDir();
        MakeFile(tmp.Root, "SDL3.dll");
        MakeFile(tmp.Root, "readme.txt");

        GameFileCheck check = GameFileIntegrity.ValidateFolder(tmp.Root);

        Assert.Equal(GameFileIssue.NoRpf, check.Issue);
    }

    [Fact]
    public void ZeroLengthRpf_CorruptReported()
    {
        using var tmp = new TempDir();
        MakeFile(tmp.Root, "SDL3.dll");
        MakeFile(tmp.Root, "broken.rpf", bytes: 0); // оборванный перенос = нулевой файл
        MakeFile(tmp.Root, "ok.rpf");

        GameFileCheck check = GameFileIntegrity.ValidateFolder(tmp.Root);

        Assert.Equal(GameFileIssue.CorruptRpf, check.Issue);
        Assert.Equal("broken.rpf", check.IssueFile);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyFolder_MissingSdl3(string? folder)
    {
        Assert.Equal(GameFileIssue.MissingSdl3, GameFileIntegrity.ValidateFolder(folder).Issue);
    }

    [Fact]
    public void NonexistentFolder_MissingSdl3()
    {
        using var tmp = new TempDir();
        string missing = Path.Combine(tmp.Root, "no-such-dir");

        Assert.Equal(GameFileIssue.MissingSdl3, GameFileIntegrity.ValidateFolder(missing).Issue);
    }
}