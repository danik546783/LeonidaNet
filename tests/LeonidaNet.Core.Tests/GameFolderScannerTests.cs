namespace LeonidaNet.Core.Tests;

using LeonidaNet.Core.GameFolder;

/// <summary>In-memory файловая система для тестов сканера/корректора пути (§3.2).</summary>
public sealed class FakeGameFolderProbe : IGameFolderProbe
{
    private readonly HashSet<string> _directories = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _files = new(StringComparer.OrdinalIgnoreCase);

    public List<string> Drives { get; } = new();

    public FakeGameFolderProbe AddDirectory(string path)
    {
        _directories.Add(Normalize(path));
        // Родительские каталоги тоже существуют.
        string? parent = System.IO.Directory.GetParent(Normalize(path))?.FullName;
        while (parent is not null && _directories.Add(parent))
            parent = System.IO.Directory.GetParent(parent)?.FullName;
        return this;
    }

    public FakeGameFolderProbe AddFile(string path)
    {
        _files.Add(Normalize(path));
        AddDirectory(System.IO.Path.GetDirectoryName(path)!);
        return this;
    }

    public FakeGameFolderProbe AddDrive(string root)
    {
        Drives.Add(root);
        return this;
    }

    public IReadOnlyList<string> GetDriveRoots() => Drives.ToList();

    public bool DirectoryExists(string path) => _directories.Contains(Normalize(path));

    public bool FileExists(string path) => _files.Contains(Normalize(path));

    public IReadOnlyList<string> EnumerateSubDirectories(string path) =>
        _directories
            .Where(d => System.IO.Directory.GetParent(d)?.FullName == Normalize(path))
            .OrderBy(d => d, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static string Normalize(string path) => System.IO.Path.GetFullPath(path);
}

public class GameFolderScannerTests
{
    [Fact]
    public void Scan_FindsCandidateOneLevelDeepWithFileMarker()
    {
        var probe = new FakeGameFolderProbe()
            .AddDrive(@"C:\")
            .AddFile(@"C:\Games\VodkaCity\game-dir.txt")
            .AddFile(@"C:\Games\Other\readme.txt");

        var result = new GameFolderScanner(probe).Scan();

        Assert.Contains(@"C:\Games\VodkaCity", result);
        Assert.DoesNotContain(@"C:\Games\Other", result);
    }

    [Fact]
    public void Scan_FindsCandidateWithBinVodkaMarkerAndOptionsIni()
    {
        var probe = new FakeGameFolderProbe()
            .AddDrive(@"C:\")
            .AddDrive(@"D:\")
            .AddFile(@"C:\Games\Runner\bin\vodka.exe")
            .AddFile(@"D:\Vodka\series-s.cmd");

        var result = new GameFolderScanner(probe).Scan();

        Assert.Contains(@"C:\Games\Runner", result);
        Assert.Contains(@"D:\Vodka", result);
    }

    [Fact]
    public void Scan_NoMarkers_EmptyResult()
    {
        var probe = new FakeGameFolderProbe()
            .AddDrive(@"C:\")
            .AddFile(@"C:\Games\Empty\notes.txt");

        Assert.Empty(new GameFolderScanner(probe).Scan());
    }

    [Fact]
    public void Scan_RootItselfIsCandidate()
    {
        var probe = new FakeGameFolderProbe()
            .AddDrive(@"E:\")
            .AddFile(@"E:\options.ini");

        Assert.Contains(@"E:\", new GameFolderScanner(probe).Scan());
    }

    [Fact]
    public void FindMarkerIn_ReturnsRelativeMarkerPath()
    {
        var probe = new FakeGameFolderProbe()
            .AddFile(@"C:\Game\options.ini");

        var scanner = new GameFolderScanner(probe);

        Assert.Equal("options.ini", scanner.FindMarkerIn(@"C:\Game"));
        Assert.Null(scanner.FindMarkerIn(@"C:\Empty"));
    }
}

public class GamePathCorrectorTests
{
    [Fact]
    public void Correct_MarkersInFolder_None()
    {
        var probe = new FakeGameFolderProbe().AddFile(@"C:\Game\game-dir.txt");
        var corrector = new GamePathCorrector(probe);

        var result = corrector.Correct(@"C:\Game");

        Assert.Equal(GamePathCorrectionDirection.None, result.Direction);
        Assert.Null(result.CorrectedPath);
    }

    [Fact]
    public void Correct_MarkersOneLevelUp_SuggestsUp()
    {
        var probe = new FakeGameFolderProbe()
            .AddFile(@"C:\Game\game-dir.txt")
            .AddDirectory(@"C:\Game\sub");

        var result = new GamePathCorrector(probe).Correct(@"C:\Game\sub");

        Assert.Equal(GamePathCorrectionDirection.Up, result.Direction);
        Assert.Equal(@"C:\Game", result.CorrectedPath);
        Assert.Contains("выше", result.Suggestion);
    }

    [Fact]
    public void Correct_MarkersInNestedFolder_SuggestsDown()
    {
        var probe = new FakeGameFolderProbe()
            .AddFile(@"C:\Game\VodkaBuild\series-s.cmd");

        var result = new GamePathCorrector(probe).Correct(@"C:\Game");

        Assert.Equal(GamePathCorrectionDirection.Down, result.Direction);
        Assert.Equal(@"C:\Game\VodkaBuild", result.CorrectedPath);
    }

    [Fact]
    public void Correct_NoMarkers_SuggestsManualSelect()
    {
        var probe = new FakeGameFolderProbe().AddDirectory(@"C:\Random");

        var result = new GamePathCorrector(probe).Correct(@"C:\Random");

        Assert.Equal(GamePathCorrectionDirection.None, result.Direction);
        Assert.Contains("game_scarlett_master.exe", result.Suggestion);
    }
}