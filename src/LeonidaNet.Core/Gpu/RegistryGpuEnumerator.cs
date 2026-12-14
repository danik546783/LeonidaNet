using System.Text.RegularExpressions;

namespace LeonidaNet.Core.Gpu;

/// <summary>
/// Реестр-fallback перечня GPU (ROADMAP §1.2): HKLM\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-...},
/// вложенные ключи 0000+, значения DriverDesc + MatchingDeviceId (PCI\VEN_xxxx&amp;DEV_xxxx).
/// Важно: реестр хранит и удалённые карты — это fallback при недоступном DXGI, только для справочных celей;
/// для гибридных ноутбуков доверять DXGI.
/// </summary>
public sealed class RegistryGpuEnumerator : IGpuEnumerator
{
    /// <summary>Class-ключ дисплейных адаптеров (GUID {4d36e968-e325-11ce-bfc1-08002be10318}).</summary>
    public const string DisplayClassKey =
        @"HKLM\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";

    /// <summary>PCI\VEN_10DE&amp;DEV_2504 —.vendor и device из MatchingDeviceId.</summary>
    private static readonly Regex MatchingDeviceIdRegex = new(
        @"VEN_([0-9A-F]{4})&DEV_([0-9A-F]{4})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly IRegistryStore _store;

    public RegistryGpuEnumerator(IRegistryStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    public IReadOnlyList<GpuAdapter> Enumerate()
    {
        var result = new List<GpuAdapter>();
        foreach (string subKeyName in _store.GetSubKeyNames(DisplayClassKey))
        {
            string subKeyPath = DisplayClassKey + "\\" + subKeyName;
            string? description = _store.ReadValue(subKeyPath, "DriverDesc");
            string? matchingDeviceId = _store.ReadValue(subKeyPath, "MatchingDeviceId");
            if (string.IsNullOrWhiteSpace(description) || string.IsNullOrWhiteSpace(matchingDeviceId))
                continue;

            var match = MatchingDeviceIdRegex.Match(matchingDeviceId);
            if (!match.Success)
                continue; // не PCI-дисплейный адаптер (виртуальные устройства и т.п.)

            uint vendorId = Convert.ToUInt32(match.Groups[1].Value, 16);
            uint deviceId = Convert.ToUInt32(match.Groups[2].Value, 16);
            result.Add(new GpuAdapter(
                vendorId,
                deviceId,
                description.Trim(),
                DedicatedVideoMemory: 0, // объём VRAM реестр не хранит
                AdapterLuid: 0,
                GpuAdapterSource.Registry));
        }
        return result;
    }
}