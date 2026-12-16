using System.IO.Compression;
using LeonidaNet.Core.Downloading;

namespace LeonidaNet.Core.Tests;

/// <summary>
/// Тесты Zip Slip (AGENTS §4): распаковка архива не должна уметь писать за пределы целевого каталога.
/// Проверяем как SafeArchive.ExtractToDirectory (防御 в лончере), так и IsInside/ResolveInside.
/// </summary>
public class ZipSlipTests
{
    private static string MakeZip(string root, params (string name, string content)[] entries)
    {
        var zipPath = Path.Combine(root, "archive.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            foreach (var (name, content) in entries)
            {
                var entry = zip.CreateEntry(name);
                using var w = new StreamWriter(entry.Open());
                w.Write(content);
            }
        return zipPath;
    }

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("../../evil.txt")]
    [InlineData("..\\evil.txt")]
    [InlineData("subdir/../../evil.txt")]
    [InlineData("/etc/evil.txt")]
    [InlineData("C:\\Windows\\evil.txt")]
    public void ExtractToDirectory_RejectsPathTraversal(string badEntry)
    {
        using var tmp = new TempDir();
        var zipPath = MakeZip(tmp.Root, ("ok.txt", "fine"), (badEntry, "evil"));
        var target = Path.Combine(tmp.Root, "target");

        var ex = Assert.Throws<InvalidDataException>(() => SafeArchive.ExtractToDirectory(zipPath, target));
        Assert.Contains("Zip Slip", ex.Message);
        // Файл за пределами target не должен существовать.
        Assert.False(File.Exists(Path.Combine(tmp.Root, "evil.txt")));
    }

    [Fact]
    public void ExtractToDirectory_ExtractsLegitimateNestedPaths()
    {
        using var tmp = new TempDir();
        var zipPath = MakeZip(tmp.Root,
            ("readme.txt", "hello"),
            ("sub/nested/file.dll", "data"),
            ("sub/deep/", string.Empty));
        var target = Path.Combine(tmp.Root, "target");

        SafeArchive.ExtractToDirectory(zipPath, target);

        Assert.Equal("hello", File.ReadAllText(Path.Combine(target, "readme.txt")));
        Assert.Equal("data", File.ReadAllText(Path.Combine(target, "sub", "nested", "file.dll")));
        Assert.True(Directory.Exists(Path.Combine(target, "sub", "deep")));
    }

    [Fact]
    public void ExtractToDirectory_OverwritesOnSecondPass()
    {
        using var tmp = new TempDir();
        var target = Path.Combine(tmp.Root, "target");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "a.txt"), "old");

        var zipPath = MakeZip(tmp.Root, ("a.txt", "new"));
        SafeArchive.ExtractToDirectory(zipPath, target);

        Assert.Equal("new", File.ReadAllText(Path.Combine(target, "a.txt")));
    }

    [Theory]
    [InlineData("sub/file.dll", true)]
    [InlineData("file.dll", true)]
    [InlineData("../escape.dll", false)]
    [InlineData("..\\escape.dll", false)]
    [InlineData("sub/../../escape.dll", false)]
    public void IsInside_BoundaryChecks(string relative, bool expected)
    {
        var root = Path.Combine(Path.GetTempPath(), "root-" + Guid.NewGuid().ToString("N"));
        Assert.Equal(expected, SafeArchive.IsInside(root, Path.Combine(root, relative)));
    }

    [Fact]
    public void ResolveInside_RejectsTraversalAndReturnsSafePath()
    {
        var root = Path.Combine(Path.GetTempPath(), "game-" + Guid.NewGuid().ToString("N"));
        var safe = SafeArchive.ResolveInside(root, "dlss/dxgi.dll");
        Assert.StartsWith(Path.GetFullPath(root), safe, StringComparison.OrdinalIgnoreCase);

        Assert.Throws<InvalidDataException>(() => SafeArchive.ResolveInside(root, "../evil.dll"));
        Assert.Throws<InvalidDataException>(() => SafeArchive.ResolveInside(root, "..\\evil.dll"));
    }

    [Fact]
    public void ExtractToDirectory_EmptyOrNullArgs_Throw()
    {
        Assert.Throws<ArgumentException>(() => SafeArchive.ExtractToDirectory("", "/tmp"));
        Assert.Throws<ArgumentException>(() => SafeArchive.ExtractToDirectory("/tmp/a.zip", ""));
    }
}