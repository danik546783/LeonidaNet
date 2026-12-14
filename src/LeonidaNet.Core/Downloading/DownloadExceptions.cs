namespace LeonidaNet.Core.Downloading;

/// <summary>Ошибка сети/скачивания сборки (ROADMAP §0 п.3): сеть, HTTP, формат ответа GitHub API.</summary>
public class DownloadException : Exception
{
    public DownloadException(string message) : base(message)
    {
    }

    public DownloadException(string message, Exception inner) : base(message, inner)
    {
    }
}

/// <summary>
/// SHA-256 скачанного файла не совпал с ожидаемым — сборка НЕ устанавливается,
/// временный файл удаляется (карантин по ROADMAP §3.4 Strict Co-Op Only).
/// </summary>
public sealed class ChecksumMismatchException : DownloadException
{
    /// <summary>Путь временного файла, которому не совпал хеш.</summary>
    public string FilePath { get; }

    /// <summary>Ожидаемый SHA-256 (нижний регистр).</summary>
    public string ExpectedSha256 { get; }

    /// <summary>Фактический SHA-256 скачанного файла (нижний регистр).</summary>
    public string ActualSha256 { get; }

    public ChecksumMismatchException(string filePath, string expectedSha256, string actualSha256)
        : base($"SHA-256 не совпал для '{Path.GetFileName(filePath)}': ожидалось {expectedSha256}, " +
               $"получено {actualSha256}. Временный файл удалён — сборка не установлена (ROADMAP §3.4).")
    {
        FilePath = filePath;
        ExpectedSha256 = expectedSha256;
        ActualSha256 = actualSha256;
    }
}