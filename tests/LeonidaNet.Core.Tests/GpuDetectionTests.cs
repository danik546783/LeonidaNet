namespace LeonidaNet.Core.Tests;

using LeonidaNet.Core.Gpu;

public class GpuVendorTests
{
    [Theory]
    [InlineData(0x10DE, GpuVendors.NvidiaPlatform)]
    [InlineData(0x1002, GpuVendors.AmdPlatform)]
    [InlineData(0x8086, null)]
    [InlineData(0x1234, null)]
    public void ToPlatform_MapsVendorId(uint vendorId, string? expected)
    {
        Assert.Equal(expected, GpuVendors.ToPlatform(vendorId));
    }

    [Fact]
    public void DescribeVendor_KnownVendors()
    {
        Assert.Equal("NVIDIA", GpuVendors.DescribeVendor(0x10DE));
        Assert.Equal("AMD", GpuVendors.DescribeVendor(0x1002));
        Assert.Equal("Intel", GpuVendors.DescribeVendor(0x8086));
        Assert.Equal("Vendor 0x1234", GpuVendors.DescribeVendor(0x1234));
    }

    [Fact]
    public void GpuAdapter_IsNvidiaAndPlatform()
    {
        var nvidia = new GpuAdapter(0x10DE, 0x2504, "NVIDIA GeForce RTX 3070", 8UL * 1024 * 1024 * 1024, 1, GpuAdapterSource.Dxgi);
        Assert.True(nvidia.IsNvidia);
        Assert.Equal("nvidia", nvidia.Platform);
        Assert.Equal(8.0, nvidia.DedicatedVideoMemoryGb);

        var amd = new GpuAdapter(0x1002, 0x73BF, "AMD Radeon RX 6800", 16UL * 1024 * 1024 * 1024, 2, GpuAdapterSource.Dxgi);
        Assert.False(amd.IsNvidia);
        Assert.Equal("amd", amd.Platform);
    }
}

public class GpuPlatformDetectorTests
{
    private static GpuAdapter Adapter(uint vendor, string name, ulong vram = 0) =>
        new(vendor, 0, name, vram, 0, GpuAdapterSource.Dxgi);

    [Fact]
    public void Detect_AnyNvidiaEvenAsSecondAdapter_ReturnsNvidia()
    {
        // ROADMAP §3.1 п.2: любая NVIDIA в системе (даже вторая dGPU ноутбука) → профиль NVIDIA (vodka.exe nvprofile).
        var adapters = new[]
        {
            Adapter(0x1002, "AMD Radeon RX 6800", 16UL * 1024 * 1024 * 1024),
            Adapter(0x8086, "Intel UHD Graphics", 0),
            Adapter(0x10DE, "NVIDIA GeForce RTX 3070", 8UL * 1024 * 1024 * 1024),
        };
        Assert.Equal("nvidia", GpuPlatformDetector.DetectPlatform(adapters));
    }

    [Fact]
    public void Detect_NoNvidiaButAmd_ReturnsAmd()
    {
        var adapters = new[] { Adapter(0x8086, "Intel UHD"), Adapter(0x1002, "AMD RX 6800") };
        Assert.Equal("amd", GpuPlatformDetector.DetectPlatform(adapters));
    }

    [Fact]
    public void Detect_OnlyUnsupportedVendors_ReturnsNull()
    {
        var adapters = new[] { Adapter(0x8086, "Intel UHD") };
        Assert.Null(GpuPlatformDetector.DetectPlatform(adapters));
    }

    [Fact]
    public void Detect_EmptyList_ReturnsNull()
    {
        Assert.Null(GpuPlatformDetector.DetectPlatform(Array.Empty<GpuAdapter>()));
    }

    [Fact]
    public void SelectPrimary_NvidiaPreferredOverAmd()
    {
        var adapters = new[]
        {
            Adapter(0x1002, "AMD RX 6800", 16UL * 1024 * 1024 * 1024),
            Adapter(0x10DE, "NVIDIA RTX 3070", 8UL * 1024 * 1024 * 1024),
        };
        Assert.Equal("NVIDIA RTX 3070", GpuPlatformDetector.SelectPrimary(adapters)!.Description);
    }

    [Fact]
    public void SelectPrimary_NoNvidia_LargestVramFirst()
    {
        var adapters = new[]
        {
            Adapter(0x1002, "AMD RX 6600", 8UL * 1024 * 1024 * 1024),
            Adapter(0x8086, "Intel UHD", 0),
            Adapter(0x1002, "AMD RX 6800", 16UL * 1024 * 1024 * 1024),
        };
        Assert.Equal("AMD RX 6800", GpuPlatformDetector.SelectPrimary(adapters)!.Description);
    }

    [Fact]
    public void SelectPrimary_Empty_ReturnsNull()
    {
        Assert.Null(GpuPlatformDetector.SelectPrimary(Array.Empty<GpuAdapter>()));
    }
}

public class RegistryGpuEnumeratorTests
{
    [Fact]
    public void Enumerate_ReadsDriverDescAndMatchingDeviceId()
    {
        var store = new StubRegistryStore();
        store.Seed(RegistryGpuEnumerator.DisplayClassKey + "\\0000", "DriverDesc", "NVIDIA GeForce RTX 3070");
        store.Seed(RegistryGpuEnumerator.DisplayClassKey + "\\0000", "MatchingDeviceId", @"PCI\VEN_10DE&DEV_2484&SUBSYS_123410DE");
        store.Seed(RegistryGpuEnumerator.DisplayClassKey + "\\0000", "HardwareInformation.qwMemorySize",
            (8UL * 1024 * 1024 * 1024).ToString());
        store.Seed(RegistryGpuEnumerator.DisplayClassKey + "\\0001", "DriverDesc", "AMD Radeon RX 6800");
        store.Seed(RegistryGpuEnumerator.DisplayClassKey + "\\0001", "MatchingDeviceId", @"PCI\VEN_1002&DEV_73BF");
        store.Seed(RegistryGpuEnumerator.DisplayClassKey + "\\0002", "DriverDesc", "Microsoft Basic Render Driver");
        // 0003: MatchingDeviceId отсутствует → пропускается.

        var result = new RegistryGpuEnumerator(store).Enumerate();

        Assert.Equal(2, result.Count);
        Assert.Equal("NVIDIA GeForce RTX 3070", result[0].Description);
        Assert.Equal(0x10DEu, result[0].VendorId);
        Assert.Equal(0x2484u, result[0].DeviceId);
        Assert.Equal(GpuAdapterSource.Registry, result[0].Source);
        // qwMemorySize из Class-ключа читается как полный VRAM.
        Assert.Equal(8UL * 1024 * 1024 * 1024, result[0].DedicatedVideoMemory);
        Assert.Equal("AMD Radeon RX 6800", result[1].Description);
        Assert.Equal(0UL, result[1].DedicatedVideoMemory); // qwMemorySize нет → 0 (справочно).
    }

    [Fact]
    public void Enumerate_NoDisplayClassKey_EmptyList()
    {
        var result = new RegistryGpuEnumerator(new StubRegistryStore()).Enumerate();
        Assert.Empty(result);
    }
}

public class UserGpuPreferencesTests
{
    [Fact]
    public void FormatAndParse_Roundtrip()
    {
        Assert.Equal("GpuPreference=2;", UserGpuPreferences.FormatValue(2));
        Assert.Equal(2, UserGpuPreferences.ParseValue("GpuPreference=2;"));
        Assert.Equal(1, UserGpuPreferences.ParseValue("GpuPreference=1;"));
    }

    [Fact]
    public void ParseValue_MalformedOrNull_ReturnsNull()
    {
        Assert.Null(UserGpuPreferences.ParseValue(null));
        Assert.Null(UserGpuPreferences.ParseValue(""));
        Assert.Null(UserGpuPreferences.ParseValue("мусор"));
    }

    [Fact]
    public void EnsureHighPerformance_WritesWhenMissing()
    {
        var store = new StubRegistryStore();
        Assert.True(UserGpuPreferences.EnsureHighPerformance(store, @"C:\game\GameDX12.exe"));
        Assert.Equal("GpuPreference=2;", store.ReadValue(UserGpuPreferences.KeyPath, @"C:\game\GameDX12.exe"));
    }

    [Fact]
    public void EnsureHighPerformance_ExistingValueNotOverwritten()
    {
        // ROADMAP §3.1 п.3: пользователь мог сам поменять — существующее значение не трогаем.
        var store = new StubRegistryStore();
        store.Seed(UserGpuPreferences.KeyPath, @"C:\game\GameDX12.exe", "GpuPreference=1;");
        Assert.False(UserGpuPreferences.EnsureHighPerformance(store, @"C:\game\GameDX12.exe"));
        Assert.Equal("GpuPreference=1;", store.ReadValue(UserGpuPreferences.KeyPath, @"C:\game\GameDX12.exe"));
    }

    [Fact]
    public void ReadAll_SkipsMalformedEntries()
    {
        var store = new StubRegistryStore();
        store.Seed(UserGpuPreferences.KeyPath, @"C:\a.exe", "GpuPreference=2;");
        store.Seed(UserGpuPreferences.KeyPath, @"C:\b.exe", "мусор");
        var all = UserGpuPreferences.ReadAll(store);
        Assert.Single(all);
        Assert.Equal(2, all[@"C:\a.exe"]);
    }
}

public class CompositeGpuEnumeratorTests
{
    [Fact]
    public void Enumerate_DxgiSuccess_UsedDirectly()
    {
        var dxgi = new StubGpuEnumerator(new[] { new GpuAdapter(0x10DE, 0, "N", 0, 0, GpuAdapterSource.Dxgi) });
        var registry = new StubGpuEnumerator(new[] { new GpuAdapter(0x8086, 0, "R", 0, 0, GpuAdapterSource.Registry) });
        var result = new CompositeGpuEnumerator(dxgi, registry).Enumerate();
        Assert.Single(result);
        Assert.Equal("N", result[0].Description);
    }

    [Fact]
    public void Enumerate_DxgiThrows_FallsBackToRegistry()
    {
        var dxgi = new StubGpuEnumerator(new GpuDetectionException("DXGI недоступен"));
        var registry = new StubGpuEnumerator(new[] { new GpuAdapter(0x1002, 0, "R", 0, 0, GpuAdapterSource.Registry) });
        var result = new CompositeGpuEnumerator(dxgi, registry).Enumerate();
        Assert.Single(result);
        Assert.Equal(GpuAdapterSource.Registry, result[0].Source);
    }

    [Fact]
    public void Enumerate_DxgiEmpty_FallsBackToRegistry()
    {
        var dxgi = new StubGpuEnumerator(Array.Empty<GpuAdapter>());
        var registry = new StubGpuEnumerator(new[] { new GpuAdapter(0x8086, 0, "R", 0, 0, GpuAdapterSource.Registry) });
        var result = new CompositeGpuEnumerator(dxgi, registry).Enumerate();
        Assert.Single(result);
        Assert.Equal(GpuAdapterSource.Registry, result[0].Source);
    }
}