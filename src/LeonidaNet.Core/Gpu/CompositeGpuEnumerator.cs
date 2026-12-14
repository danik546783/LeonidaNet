namespace LeonidaNet.Core.Gpu;

/// <summary>
/// Комбинированный перебор (ROADMAP §1.2): сначала DXGI (источник истины, только актуальные адаптеры),
/// при ошибке или пустом результате — реестр-fallback (может содержать удалённые карты, справочно).
/// </summary>
public sealed class CompositeGpuEnumerator : IGpuEnumerator
{
    private readonly IGpuEnumerator _primary;
    private readonly IGpuEnumerator _fallback;

    public CompositeGpuEnumerator(IGpuEnumerator primary, IGpuEnumerator fallback)
    {
        _primary = primary ?? throw new ArgumentNullException(nameof(primary));
        _fallback = fallback ?? throw new ArgumentNullException(nameof(fallback));
    }

    /// <summary>Дефолтная композиция: DXGI → реестр (WinRegistryStore).</summary>
    public static CompositeGpuEnumerator CreateDefault() =>
        new(new DXGIGpuEnumerator(), new RegistryGpuEnumerator(new WinRegistryStore()));

    public IReadOnlyList<GpuAdapter> Enumerate()
    {
        try
        {
            var primaryResult = _primary.Enumerate();
            if (primaryResult.Count > 0)
                return primaryResult;
        }
        catch (Exception)
        {
            // Любой сбой DXGI (GpuDetectionException, COM, P/Invoke, DllNotFound) —
            // уходим в реестр-fallback; UI обязан получить реальное имя карты.
        }

        try
        {
            return _fallback.Enumerate();
        }
        catch (Exception)
        {
            // Реестр тоже недоступен — пустой список вместо падения лаунчера.
            return Array.Empty<GpuAdapter>();
        }
    }
}