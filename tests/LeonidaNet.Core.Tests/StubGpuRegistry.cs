namespace LeonidaNet.Core.Tests;

using LeonidaNet.Core.Gpu;

/// <summary>In-memory заглушка IRegistryStore (тесты без доступа к реальному реестру).</summary>
public sealed class StubRegistryStore : IRegistryStore
{
    private readonly Dictionary<string, Dictionary<string, string>> _values = new(StringComparer.OrdinalIgnoreCase);

    public void Seed(string path, string valueName, string value)
    {
        string key = Normalize(path);
        if (!_values.TryGetValue(key, out var dict))
        {
            dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            _values[key] = dict;
        }
        dict[valueName] = value;
    }

    public IReadOnlyList<string> GetSubKeyNames(string path) =>
        _values.Keys
            .Where(k => k.StartsWith(Normalize(path) + "\\", StringComparison.OrdinalIgnoreCase))
            .Select(k =>
            {
                string remainder = k[(Normalize(path).Length + 1)..];
                int separator = remainder.IndexOf('\\');
                return separator >= 0 ? remainder[..separator] : remainder;
            })
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    public IReadOnlyList<string> GetValueNames(string path) =>
        _values.TryGetValue(Normalize(path), out var dict)
            ? dict.Keys.ToList()
            : new List<string>();

    public string? ReadValue(string path, string valueName) =>
        _values.TryGetValue(Normalize(path), out var dict) && dict.TryGetValue(valueName, out var value)
            ? value
            : null;

    public void WriteString(string path, string valueName, string value) => Seed(path, valueName, value);

    public void DeleteKey(string path) => _values.Remove(Normalize(path));

    private static string Normalize(string path) => path.Replace('/', '\\').TrimEnd('\\');
}

/// <summary>Заглушка IGpuEnumerator с фиксированным результатом или исключением.</summary>
public sealed class StubGpuEnumerator : IGpuEnumerator
{
    private readonly IReadOnlyList<GpuAdapter>? _result;
    private readonly Exception? _exception;

    public StubGpuEnumerator(IReadOnlyList<GpuAdapter> result) => _result = result;

    public StubGpuEnumerator(Exception exception) => _exception = exception;

    public IReadOnlyList<GpuAdapter> Enumerate()
    {
        if (_exception is not null)
            throw _exception;
        return _result ?? Array.Empty<GpuAdapter>();
    }
}