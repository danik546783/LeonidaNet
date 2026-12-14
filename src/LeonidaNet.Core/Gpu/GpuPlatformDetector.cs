namespace LeonidaNet.Core.Gpu;

/// <summary>
/// Выбор ветки раннера (ROADMAP §3.1 п.2): если найдена хоть одна NVIDIA (VendorId 0x10DE,
/// даже вторая dGPU на ноутбуке) → 'nvidia' (ветка LarpCity); иначе при наличии AMD → 'amd' (Vodka);
/// иначе null (вендор не поддерживается раннерами — UI решает, что показывать).
/// </summary>
public static class GpuPlatformDetector
{
    public static string? DetectPlatform(IReadOnlyList<GpuAdapter> adapters)
    {
        ArgumentNullException.ThrowIfNull(adapters);
        if (adapters.Any(a => a.IsNvidia))
            return GpuVendors.NvidiaPlatform;
        if (adapters.Any(a => a.VendorId == GpuVendors.AmdVendorId))
            return GpuVendors.AmdPlatform;
        return null;
    }

    /// <summary>
    /// Основная карта для UI (ROADMAP §3.1 п.4): сначала NVIDIA (от неё зависит ветка),
    /// затем по убыванию объёма VRAM.
    /// </summary>
    public static GpuAdapter? SelectPrimary(IReadOnlyList<GpuAdapter> adapters)
    {
        ArgumentNullException.ThrowIfNull(adapters);
        return adapters
            .OrderByDescending(a => a.IsNvidia)
            .ThenByDescending(a => a.DedicatedVideoMemory)
            .FirstOrDefault();
    }
}