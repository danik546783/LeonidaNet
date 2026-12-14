using LeonidaNet.Core.Saves;

namespace LeonidaNet.Core.Tests;

public class SaveInstallerTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    /// <summary>Создаёт валидный источник сейва: v0 с manifest (имя, display, 1 blob) и blob-файлом.</summary>
    private string CreateSourceSave(string name = "Jason House")
    {
        string source = Path.Combine(_temp.Root, "source");
        string v0 = Path.Combine(source, "v0");
        Directory.CreateDirectory(v0);
        File.WriteAllText(Path.Combine(v0, "0"), "blob-data");

        byte[] manifest = SaveManifestReader.Build([name, name, "0"]);
        File.WriteAllBytes(Path.Combine(v0, "manifest"), manifest);
        return source;
    }

    [Fact]
    public void Install_CopiesSaveAndWritesMarker()
    {
        string source = CreateSourceSave();
        string game = Path.Combine(_temp.Root, "game");
        string profile = Path.Combine(_temp.Root, "profile");
        Directory.CreateDirectory(game);
        Directory.CreateDirectory(profile);

        var result = new SaveInstaller().InstallFromDirectory(source, game, profile);

        Assert.True(result.Installed);
        Assert.Equal(1, result.FullSlotsFound);
        Assert.True(SaveInstaller.MarkerExists(profile));
        Assert.True(Directory.Exists(Path.Combine(game, SaveInstaller.SaveTargetRelativePath, "v0")));
    }

    [Fact]
    public void Install_SecondTime_SkippedByMarker()
    {
        string source = CreateSourceSave();
        string game = Path.Combine(_temp.Root, "game");
        string profile = Path.Combine(_temp.Root, "profile");
        Directory.CreateDirectory(game);
        Directory.CreateDirectory(profile);

        new SaveInstaller().InstallFromDirectory(source, game, profile);
        var second = new SaveInstaller().InstallFromDirectory(source, game, profile);

        Assert.True(second.SkippedByMarker);
        Assert.False(second.Installed);
    }

    [Fact]
    public void Install_AfterMarkerReset_Reinstalls()
    {
        string source = CreateSourceSave();
        string game = Path.Combine(_temp.Root, "game");
        string profile = Path.Combine(_temp.Root, "profile");
        Directory.CreateDirectory(game);
        Directory.CreateDirectory(profile);

        var installer = new SaveInstaller();
        installer.InstallFromDirectory(source, game, profile);
        SaveInstaller.ResetMarker(profile);
        Assert.False(SaveInstaller.MarkerExists(profile)); // сброс кнопкой «ПОЧИНИТЬ» (§3.3 п.5)
        var third = installer.InstallFromDirectory(source, game, profile);

        Assert.True(third.Installed);
        Assert.True(SaveInstaller.MarkerExists(profile)); // переустановка вернула маркер
    }

    [Fact]
    public void Install_BackupsExistingSavesBeforeOverwrite()
    {
        string source = CreateSourceSave();
        string game = Path.Combine(_temp.Root, "game");
        string profile = Path.Combine(_temp.Root, "profile");
        string target = Path.Combine(game, SaveInstaller.SaveTargetRelativePath);
        Directory.CreateDirectory(target);
        Directory.CreateDirectory(Path.Combine(target, "v0"));
        File.WriteAllText(Path.Combine(target, "v0", "marker-old.txt"), "old");

        var result = new SaveInstaller().InstallFromDirectory(source, game, profile);

        Assert.NotNull(result.BackupPath);
        Assert.True(File.Exists(Path.Combine(result.BackupPath!, "v0", "marker-old.txt")));
    }

    [Fact]
    public void Install_BrokenSlots_ThrowsSaveInstallException()
    {
        // Источник без валидного manifest → ни один слот не проходит проверку (§3.3 п.4).
        string source = Path.Combine(_temp.Root, "broken-source");
        Directory.CreateDirectory(Path.Combine(source, "v0"));
        File.WriteAllText(Path.Combine(source, "v0", "garbage.bin"), "x");

        string game = Path.Combine(_temp.Root, "game");
        string profile = Path.Combine(_temp.Root, "profile");
        Directory.CreateDirectory(game);
        Directory.CreateDirectory(profile);

        Assert.Throws<SaveInstallException>(
            () => new SaveInstaller().InstallFromDirectory(source, game, profile));
        Assert.False(SaveInstaller.MarkerExists(profile)); // маркер не ставится при провале
    }
}