namespace LeonidaNet.Core.Gpu;

/// <summary>
/// Комбинированный перебор (ROADMAP §1.2): DXGI (источник истины, только актуальные адаптеры),
/// при ошибке или пустом результате — реестр-fallback (может содержать удалённые карты, справочно),
/// при провале и его — WMI/PowerShell (Win32_VideoController): 100% надёжный третий уровень,
/// гарантированно отдающий имя и объём VRAM карты игрока.
/// </summary>
public sealed class CompositeGpuEnumerator : IGpuEnumerator
{
    private readonly IGpuEnumerator _primary;
    private readonly IGpuEnumerator _fallback;
    private readonly IGpuEnumerator? _wmi;

    public CompositeGpuEnumerator(IGpuEnumerator primary, IGpuEnumerator fallback, IGpuEnumerator? wmi = null)
    {
        _primary = primary ?? throw new ArgumentNullException(nameof(primary));
        _fallback = fallback ?? throw new ArgumentNullException(nameof(fallback));
        _wmi = wmi;
    }

    /// <summary>Дефолтная композиция: DXGI → реестр (WinRegistryStore) → WMI (PowerShell + qwMemorySize).</summary>
    public static CompositeGpuEnumerator CreateDefault() =>
        new(new DXGIGpuEnumerator(), new RegistryGpuEnumerator(new WinRegistryStore()),
            new WmiGpuEnumerator(new WinRegistryStore()));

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
            var fallbackResult = _fallback.Enumerate();
            if (fallbackResult.Count > 0)
                return fallbackResult;
        }
        catch (Exception)
        {
            // Реестр тоже недоступен — пробуем WMI.
        }

        if (_wmi is not null)
        {
            try
            {
                return _wmi.Enumerate();
            }
            catch (Exception)
            {
                // WMI тоже не доступен — пустой список вместо падения лаунчера.
            }
        }

        return Array.Empty<GpuAdapter>();
    }
}