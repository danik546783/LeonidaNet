using LeonidaNet.Core.GameFolder;

namespace LeonidaNet.Core.Tests;

/// <summary>
/// GameFileIntegrity: перед «▶ ИГРАТЬ» проверяются ТОЛЬКО оригинальные файлы самой GTA 6
/// (game_scarlett_master.exe + непустые .rpf). SDL3.dll/runtime-компоненты НЕ проверяются —
/// при их отсутствии лаунчер молча доустанавливает их (фикс бага: SDL3.dll улетал в карантин,
/// и красный Toast о его отсутствии блокировал запуск). Сценарии на изолированных temp-каталогах.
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
    public void ValidFolder_ExeAndRpf_Ok_WithoutSdl3()
    {
        using var tmp = new TempDir();
        MakeFile(tmp.Root, DirectLaunchSpec.GameExeName);
        MakeFile(tmp.Root, "game.rpf");
        // SDL3.dll намеренно отсутствует — runtime-компоненты ставятся молча, это не ошибка.

        GameFileCheck check = GameFileIntegrity.ValidateFolder(tmp.Root);

        Assert.Equal(GameFileIssue.None, check.Issue);
        Assert.Null(check.IssueFile);
    }

    [Fact]
    public void Sdl3Present_AlsoOk()
    {
        using var tmp = new TempDir();
        MakeFile(tmp.Root, DirectLaunchSpec.GameExeName);
        MakeFile(tmp.Root, "SDL3.dll");
        MakeFile(tmp.Root, "game.rpf");

        Assert.Equal(GameFileIssue.None, GameFileIntegrity.ValidateFolder(tmp.Root).Issue);
    }

    [Fact]
    public void RpfInSubfolder_Counts()
    {
        using var tmp = new TempDir();
        MakeFile(tmp.Root, DirectLaunchSpec.GameExeName);
        MakeFile(Path.Combine(tmp.Root, "sub"), "data.rpf", 128);

        Assert.Equal(GameFileIssue.None, GameFileIntegrity.ValidateFolder(tmp.Root).Issue);
    }

    [Fact]
    public void MissingGameExe_Reported()
    {
        using var tmp = new TempDir();
        MakeFile(tmp.Root, "game.rpf"); // .rpf есть, а game_scarlett_master.exe — нет

        GameFileCheck check = GameFileIntegrity.ValidateFolder(tmp.Root);

        Assert.Equal(GameFileIssue.MissingGameExe, check.Issue);
        Assert.Equal(DirectLaunchSpec.GameExeName, check.IssueFile);
    }

    [Fact]
    public void NoRpf_Archives_Reported()
    {
        using var tmp = new TempDir();
        MakeFile(tmp.Root, DirectLaunchSpec.GameExeName);
        MakeFile(tmp.Root, "readme.txt");

        GameFileCheck check = GameFileIntegrity.ValidateFolder(tmp.Root);

        Assert.Equal(GameFileIssue.NoRpf, check.Issue);
    }

    [Fact]
    public void ZeroLengthRpf_CorruptReported()
    {
        using var tmp = new TempDir();
        MakeFile(tmp.Root, DirectLaunchSpec.GameExeName);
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
    public void EmptyFolder_MissingGameExe(string? folder)
    {
        Assert.Equal(GameFileIssue.MissingGameExe, GameFileIntegrity.ValidateFolder(folder).Issue);
    }

    [Fact]
    public void NonexistentFolder_MissingGameExe()
    {
        using var tmp = new TempDir();
        string missing = Path.Combine(tmp.Root, "no-such-dir");

        Assert.Equal(GameFileIssue.MissingGameExe, GameFileIntegrity.ValidateFolder(missing).Issue);
    }
}