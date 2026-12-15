namespace LeonidaNet.Core.Tests;

using LeonidaNet.Core.GameFolder;

/// <summary>
/// Строгий детект готовых сборок LarpCity/Vodka в папке + отклонение чужих портов
/// (Victory/sixmoon) и пустых папок (§ «подключение уже установленной сборки»).
/// </summary>
public class InstalledBuildDetectorTests
{
    [Fact]
    public void Detect_LarpCityBinExe_ReturnsLarpCity()
    {
        var probe = new FakeGameFolderProbe()
            .AddDirectory(@"C:\Games\LarpCity")
            .AddFile(@"C:\Games\LarpCity\bin\larp.exe");

        InstalledBuildReport report = InstalledBuildDetector.Detect(@"C:\Games\LarpCity", probe);

        Assert.True(report.IsReady);
        Assert.Equal(InstalledBuildKind.LarpCity, report.Kind);
        Assert.Equal(BuildRejectReason.None, report.RejectReason);
        Assert.Equal(@"C:\Games\LarpCity\bin\larp.exe", report.ExePath);
    }

    [Fact]
    public void Detect_LarpCityRootExe_ReturnsLarpCity()
    {
        var probe = new FakeGameFolderProbe()
            .AddDirectory(@"C:\Games\Larp")
            .AddFile(@"C:\Games\Larp\larp.exe");

        InstalledBuildReport report = InstalledBuildDetector.Detect(@"C:\Games\Larp", probe);

        Assert.True(report.IsReady);
        Assert.Equal(InstalledBuildKind.LarpCity, report.Kind);
    }

    [Fact]
    public void Detect_VodkaExe_ReturnsVodka()
    {
        var probe = new FakeGameFolderProbe()
            .AddDirectory(@"C:\Games\Vodka")
            .AddFile(@"C:\Games\Vodka\vodka.exe");

        InstalledBuildReport report = InstalledBuildDetector.Detect(@"C:\Games\Vodka", probe);

        Assert.True(report.IsReady);
        Assert.Equal(InstalledBuildKind.Vodka, report.Kind);
    }

    [Fact]
    public void Detect_VodkaBinExe_ReturnsVodka()
    {
        var probe = new FakeGameFolderProbe()
            .AddDirectory(@"C:\Games\VodkaBuild")
            .AddFile(@"C:\Games\VodkaBuild\bin\vodka.exe");

        InstalledBuildReport report = InstalledBuildDetector.Detect(@"C:\Games\VodkaBuild", probe);

        Assert.True(report.IsReady);
        Assert.Equal(InstalledBuildKind.Vodka, report.Kind);
    }

    [Fact]
    public void Detect_VictoryPort_IsRejectedAsForeign()
    {
        var probe = new FakeGameFolderProbe()
            .AddDirectory(@"C:\Games\Victory")
            .AddFile(@"C:\Games\Victory\victory.exe");

        InstalledBuildReport report = InstalledBuildDetector.Detect(@"C:\Games\Victory", probe);

        Assert.False(report.IsReady);
        Assert.Equal(InstalledBuildKind.None, report.Kind);
        Assert.Equal(BuildRejectReason.ForeignPort, report.RejectReason);
    }

    [Fact]
    public void Detect_SixmoonPort_IsRejectedAsForeign()
    {
        var probe = new FakeGameFolderProbe()
            .AddDirectory(@"C:\Games\Sixmoon")
            .AddFile(@"C:\Games\Sixmoon\sixmoon.exe");

        InstalledBuildReport report = InstalledBuildDetector.Detect(@"C:\Games\Sixmoon", probe);

        Assert.False(report.IsReady);
        Assert.Equal(BuildRejectReason.ForeignPort, report.RejectReason);
    }

    [Fact]
    public void Detect_EmptyFolder_IsRejected()
    {
        var probe = new FakeGameFolderProbe()
            .AddDirectory(@"C:\Games\Empty");

        InstalledBuildReport report = InstalledBuildDetector.Detect(@"C:\Games\Empty", probe);

        Assert.False(report.IsReady);
        Assert.Equal(BuildRejectReason.EmptyFolder, report.RejectReason);
    }

    [Fact]
    public void Detect_MissingFolder_IsRejected()
    {
        var probe = new FakeGameFolderProbe();

        InstalledBuildReport report = InstalledBuildDetector.Detect(@"C:\Games\NoSuchFolder", probe);

        Assert.False(report.IsReady);
        Assert.Equal(BuildRejectReason.EmptyFolder, report.RejectReason);
    }

    [Fact]
    public void Detect_UnrelatedFolder_NoBuildExe()
    {
        var probe = new FakeGameFolderProbe()
            .AddDirectory(@"C:\Games\Random")
            .AddDirectory(@"C:\Games\Random\data");

        InstalledBuildReport report = InstalledBuildDetector.Detect(@"C:\Games\Random", probe);

        Assert.False(report.IsReady);
        Assert.Equal(BuildRejectReason.NoBuildExe, report.RejectReason);
    }

    [Fact]
    public void Detect_BothBuildsPresent_LarpCityTakesPriority()
    {
        var probe = new FakeGameFolderProbe()
            .AddDirectory(@"C:\Games\Mixed")
            .AddFile(@"C:\Games\Mixed\vodka.exe")
            .AddFile(@"C:\Games\Mixed\bin\larp.exe");

        InstalledBuildReport report = InstalledBuildDetector.Detect(@"C:\Games\Mixed", probe);

        Assert.True(report.IsReady);
        Assert.Equal(InstalledBuildKind.LarpCity, report.Kind);
    }

    [Fact]
    public void Detect_LeonidaNetLayout_VodkaFirst()
    {
        // Стандартный layout: <папка игры>\_LeonidaNet\Vodka\vodka.exe.
        var probe = new FakeGameFolderProbe()
            .AddDirectory(@"C:\Games\GTA6")
            .AddDirectory(@"C:\Games\GTA6\_LeonidaNet")
            .AddDirectory(@"C:\Games\GTA6\_LeonidaNet\Vodka")
            .AddFile(@"C:\Games\GTA6\_LeonidaNet\Vodka\vodka.exe");

        InstalledBuildReport report = InstalledBuildDetector.Detect(@"C:\Games\GTA6", probe);

        Assert.True(report.IsReady);
        Assert.Equal(InstalledBuildKind.Vodka, report.Kind);
        Assert.Equal(@"C:\Games\GTA6\_LeonidaNet\Vodka\vodka.exe", report.ExePath);
    }

    [Fact]
    public void Detect_LeonidaNetLayout_LarpCityBin()
    {
        var probe = new FakeGameFolderProbe()
            .AddDirectory(@"C:\Games\GTA6")
            .AddDirectory(@"C:\Games\GTA6\_LeonidaNet")
            .AddDirectory(@"C:\Games\GTA6\_LeonidaNet\LarpCity")
            .AddDirectory(@"C:\Games\GTA6\_LeonidaNet\LarpCity\bin")
            .AddFile(@"C:\Games\GTA6\_LeonidaNet\LarpCity\bin\larp.exe");

        InstalledBuildReport report = InstalledBuildDetector.Detect(@"C:\Games\GTA6", probe);

        Assert.True(report.IsReady);
        Assert.Equal(InstalledBuildKind.LarpCity, report.Kind);
    }

    [Fact]
    public void Detect_NullFolder_Throws()
    {
        Assert.ThrowsAny<ArgumentException>(() => InstalledBuildDetector.Detect("  "));
    }
}