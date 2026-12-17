using System.IO.Compression;
using LeonidaNet.Core.Downloading;

namespace LeonidaNet.Core.Tests;

/// <summary>
/// Этап 3: стресс/повреждение — SafeArchive не должен падать жёстко на битых
/// архивах (случайные байты, усечённый zip, пустой файл, отсутствующий файл) и
/// должен бросать предсказуемое перехватываемое исключение. Также проверяем
/// конкурентную распаковка одного архива в разные цели (гоночные потоки).
/// </summary>
public class CorruptArchiveTests
{
    [Fact]
    public void ExtractToDirectory_RandomBytes_ThrowsCatchable()
    {
        using var tmp = new TempDir();
        var zipPath = Path.Combine(tmp.Root, "random.zip");
        var rnd = new Random(42);
        var bytes = new byte[4096];
        rnd.NextBytes(bytes);
        File.WriteAllBytes(zipPath, bytes);
        var target = Path.Combine(tmp.Root, "target");

        // битый архив -> перехватываемое исключение (не жёсткий краш процесса)
        var ex = Record.Exception(() => SafeArchive.ExtractToDirectory(zipPath, target));
        Assert.NotNull(ex);
    }

    [Fact]
    public void ExtractToDirectory_TruncatedZip_ThrowsCatchable()
    {
        using var tmp = new TempDir();
        var zipPath = Path.Combine(tmp.Root, "trunc.zip");
        using (var ms = new MemoryStream())
        {
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
            {
                var e = zip.CreateEntry("a.txt");
                using var w = new StreamWriter(e.Open());
                w.Write("hello");
            }
            var full = ms.ToArray();
            // обрезаем вдвое — центральная директория повреждена
            File.WriteAllBytes(zipPath, full.AsSpan(0, full.Length / 2).ToArray());
        }
        var target = Path.Combine(tmp.Root, "target");

        var ex = Record.Exception(() => SafeArchive.ExtractToDirectory(zipPath, target));
        Assert.NotNull(ex);
    }

    [Fact]
    public void ExtractToDirectory_EmptyFile_ThrowsCatchable()
    {
        using var tmp = new TempDir();
        var zipPath = Path.Combine(tmp.Root, "empty.zip");
        File.WriteAllBytes(zipPath, Array.Empty<byte>());
        var target = Path.Combine(tmp.Root, "target");

        var ex = Record.Exception(() => SafeArchive.ExtractToDirectory(zipPath, target));
        Assert.NotNull(ex);
    }

    [Fact]
    public void ExtractToDirectory_MissingFile_Throws()
    {
        using var tmp = new TempDir();
        var zipPath = Path.Combine(tmp.Root, "missing.zip");
        var target = Path.Combine(tmp.Root, "target");

        // отсутствующий файл -> IOException/FileNotFoundException (перехватываемо)
        Assert.ThrowsAny<Exception>(() => SafeArchive.ExtractToDirectory(zipPath, target));
    }

    [Fact]
    public void ExtractToDirectory_ConcurrentSameArchive_NoCrash()
    {
        // гоночные потоки: 8 параллельных распаковок одного валидного архива
        // в разные целевые каталоги — чтение архива thread-safe, ошибок нет.
        using var tmp = new TempDir();
        var zipPath = Path.Combine(tmp.Root, "archive.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            for (var i = 0; i < 20; i++)
            {
                var e = zip.CreateEntry($"file_{i}.txt");
                using var w = new StreamWriter(e.Open());
                w.Write($"content {i}");
            }
        }

        var errors = new System.Collections.Concurrent.ConcurrentBag<Exception>();
        var threads = Enumerable.Range(0, 8).Select(i => new Thread(() =>
        {
            try
            {
                var target = Path.Combine(tmp.Root, "target_" + i);
                SafeArchive.ExtractToDirectory(zipPath, target);
            }
            catch (Exception ex)
            {
                errors.Add(ex);
            }
        })).ToArray();

        foreach (var t in threads) t.Start();
        foreach (var t in threads) t.Join();

        Assert.Empty(errors);
        // каждая цель содержит распакованные файлы
        Assert.True(File.Exists(Path.Combine(tmp.Root, "target_0", "file_0.txt")));
        Assert.Equal("content 19",
            File.ReadAllText(Path.Combine(tmp.Root, "target_7", "file_19.txt")));
    }
}