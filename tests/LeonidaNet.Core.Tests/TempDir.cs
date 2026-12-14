namespace LeonidaNet.Core.Tests;

/// <summary>Изолированная временная директория с автоочисткой (IDisposable).</summary>
internal sealed class TempDir : IDisposable
{
    public string Root { get; } =
        Path.Combine(Path.GetTempPath(), "leonidanet-tests-" + Guid.NewGuid().ToString("N"));

    public TempDir() => Directory.CreateDirectory(Root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // Best effort: тест не должен падать из-за невозможности очистки.
        }
    }
}