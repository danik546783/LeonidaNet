using System.Runtime.InteropServices;

namespace LeonidaNet.Core.Gpu;

/// <summary>
/// DXGI-перебор адаптеров (ROADMAP §1.2, §3.1 п.1): CreateDXGIFactory1 → EnumAdapters1 → GetDesc1,
/// software-адаптеры (DXGI_ADAPTER_FLAG_SOFTWARE, напр. Microsoft Basic Render) отфильтровываются.
/// Реализована через raw P/Invoke + ручной вызов vtable-слотов (см. DxgiInterop) — без ComImport-интерфейсов.
/// </summary>
public sealed class DXGIGpuEnumerator : IGpuEnumerator
{
    private const uint DXGI_ADAPTER_FLAG_SOFTWARE = 0x1;

    public IReadOnlyList<GpuAdapter> Enumerate()
    {
        IntPtr factory = CreateFactory();
        try
        {
            var result = new List<GpuAdapter>();
            var enumAdapters1 = DxgiInterop.GetSlot<DxgiInterop.EnumAdapters1Fn>(factory, DxgiInterop.SlotEnumAdapters1);

            for (uint index = 0; ; index++)
            {
                int hr = enumAdapters1(factory, index, out IntPtr adapter);
                if (hr != 0)
                    break; // конец списка (DXGI_ERROR_NOT_FOUND)

                try
                {
                    var adapterInfo = TryReadAdapter(adapter);
                    if (adapterInfo is not null)
                        result.Add(adapterInfo);
                }
                finally
                {
                    Marshal.Release(adapter);
                }
            }
            return result;
        }
        finally
        {
            Marshal.Release(factory);
        }
    }

    private static IntPtr CreateFactory()
    {
        // Локальная копия static readonly поля: его нельзя передавать как ref (CS0199).
        Guid guidIID = DxgiInterop.II_IDXGIFactory1;
        try
        {
            int hr = DxgiInterop.CreateDXGIFactory1(ref guidIID, out IntPtr factory);
            if (hr != 0)
                throw new GpuDetectionException(
                    $"CreateDXGIFactory1 вернул HRESULT 0x{hr:X8} — DXGI недоступен.");
            return factory;
        }
        catch (DllNotFoundException e)
        {
            throw new GpuDetectionException("dxgi.dll не найден — DXGI-перебор недоступен.", e);
        }
        catch (EntryPointNotFoundException e)
        {
            throw new GpuDetectionException("Экспорт CreateDXGIFactory1 не найден в dxgi.dll.", e);
        }
    }

    /// <summary>
    /// Читать DESC1 (+ название из DESC v0). Null — software-адаптер (фильтр ROADMAP §3.1 п.1)
    /// или ошибка чтения описания.
    /// </summary>
    private static GpuAdapter? TryReadAdapter(IntPtr adapter)
    {
        var getDesc1 = DxgiInterop.GetSlot<DxgiInterop.GetDesc1Fn>(adapter, DxgiInterop.SlotGetDesc1);
        if (getDesc1(adapter, out DXGI_ADAPTER_DESC1 desc1) != 0)
            return null;
        if ((desc1.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) != 0)
            return null;

        // В DXGI_ADAPTER_DESC1 нет поля Description — название берём из GetDesc (v0, тот же объект).
        string description = $"Vendor 0x{desc1.VendorId:X4}, Device 0x{desc1.DeviceId:X4}";
        var getDesc = DxgiInterop.GetSlot<DxgiInterop.GetDescFn>(adapter, DxgiInterop.SlotGetDesc);
        if (getDesc(adapter, out DXGI_ADAPTER_DESC desc0) == 0
            && !string.IsNullOrWhiteSpace(desc0.Description))
        {
            description = desc0.Description.TrimEnd('\0');
        }

        return new GpuAdapter(
            desc1.VendorId,
            desc1.DeviceId,
            description,
            desc1.DedicatedVideoMemory,
            desc1.AdapterLuid,
            GpuAdapterSource.Dxgi);
    }
}