namespace LeonidaNet.Core.Gpu;

/// <summary>Источник сведений об адаптере (ROADMAP §1.2).</summary>
public enum GpuAdapterSource
{
    /// <summary>DXGI EnumAdapters1 — актуальные адаптеры, источник истины (в т.ч. для гибридных ноутбуков).</summary>
    Dxgi,

    /// <summary>Реестр-fallback — может содержать удалённые карты, только для справочных целей.</summary>
    Registry,

    /// <summary>WMI/PowerShell-фоллбэк (Win32_VideoController + HardwareInformation.qwMemorySize) — 100% надёжный третий уровень.</summary>
    Wmi,
}

/// <summary>Известные вендоры GPU (VendorId из DXGI_ADAPTER_DESC1 / MatchingDeviceId).</summary>
public static class GpuVendors
{
    public const uint NvidiaVendorId = 0x10DE;
    public const uint AmdVendorId = 0x1002;
    public const uint IntelVendorId = 0x8086;

    /// <summary>Платформа раннера в manifest.json ('nvidia'/'amd'); null = вендор не поддерживается раннерами.</summary>
    public const string NvidiaPlatform = "nvidia";
    public const string AmdPlatform = "amd";

    /// <summary>Платформа раннера для VendorId; null если вендор не поддерживается.</summary>
    public static string? ToPlatform(uint vendorId) => vendorId switch
    {
        NvidiaVendorId => NvidiaPlatform,
        AmdVendorId => AmdPlatform,
        _ => null,
    };

    /// <summary>Человекочитаемое имя вендора (для UI, ROADMAP §3.1 п.4).</summary>
    public static string DescribeVendor(uint vendorId) => vendorId switch
    {
        NvidiaVendorId => "NVIDIA",
        AmdVendorId => "AMD",
        IntelVendorId => "Intel",
        _ => $"Vendor 0x{vendorId:X4}",
    };
}

/// <summary>Один графический адаптер (результат DXGI- или реестр-перебора).</summary>
public sealed record GpuAdapter(
    uint VendorId,
    uint DeviceId,
    string Description,
    ulong DedicatedVideoMemory,
    ulong AdapterLuid,
    GpuAdapterSource Source)
{
    /// <summary>True для NVIDIA (VendorId 0x10DE): ROADMAP §3.1 п.2 — любая NVIDIA в системе → профиль NVIDIA (vodka.exe nvprofile).</summary>
    public bool IsNvidia => VendorId == GpuVendors.NvidiaVendorId;

    /// <summary>Платформа раннера ('nvidia'/'amd') или null, если вендор не поддерживается раннерами.</summary>
    public string? Platform => GpuVendors.ToPlatform(VendorId);

    /// <summary>Объём выделенной видеопамяти в ГиБ (округление до 0.1) — для UI.</summary>
    public double DedicatedVideoMemoryGb => Math.Round(DedicatedVideoMemory / 1073741824.0, 1);
}