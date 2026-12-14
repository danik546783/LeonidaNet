namespace LeonidaNet.Core.Gpu;

/// <summary>Ошибка перебора графических адаптеров (DXGI недоступен и т.п.).</summary>
public class GpuDetectionException : Exception
{
    public GpuDetectionException(string message) : base(message)
    {
    }

    public GpuDetectionException(string message, Exception inner) : base(message, inner)
    {
    }
}

/// <summary>Перебор графических адаптеров (DXGI или реестр-fallback).</summary>
public interface IGpuEnumerator
{
    /// <summary>Перечислить адаптеры (software-адаптеры типа Microsoft Basic Render отфильтрованы).</summary>
    IReadOnlyList<GpuAdapter> Enumerate();
}