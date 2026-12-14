using System.Runtime.InteropServices;

namespace LeonidaNet.Core.Gpu;

/// <summary>DXGI_ADAPTER_DESC (v0) — содержит Description[128], но не содержит Flags.</summary>
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct DXGI_ADAPTER_DESC
{
    public uint VendorId;
    public uint DeviceId;
    public uint SubSysId;
    public uint Revision;
    public nuint DedicatedVideoMemory; // SIZE_T
    public nuint DedicatedSystemMemory;
    public nuint SharedSystemMemory;
    public ulong AdapterLuid;          // LUID = LowPart(uint) + HighPart(int) = 8 байт
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
    public string Description;
}

/// <summary>DXGI_ADAPTER_DESC1 — содержит Flags и DedicatedVideoMemory, но не содержит Description.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct DXGI_ADAPTER_DESC1
{
    public uint VendorId;
    public uint DeviceId;
    public uint SubSysId;
    public uint Revision;
    public nuint DedicatedVideoMemory; // SIZE_T
    public nuint DedicatedSystemMemory;
    public nuint SharedSystemMemory;
    public ulong AdapterLuid;
    public uint Flags;
}

/// <summary>
/// Raw-интероп DXGI: CreateDXGIFactory1 + ручной вызов vtable-слотов.
/// ComImport-интерфейсы намеренно не используются: мы зависим только от подтверждённого
/// IID IDXGIFactory1 (ROADMAP §1.2), а не от памяти о IID адаптер-интерфейсов.
/// </summary>
internal static class DxgiInterop
{
    /// <summary>IID IDXGIFactory1 (подтверждён в ROADMAP §1.2).</summary>
    internal static readonly Guid II_IDXGIFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");

    [DllImport("dxgi.dll", EntryPoint = "CreateDXGIFactory1")]
    internal static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);

    // — Делегаты для vtable-слотов (COM-методы вызываются через StdCall) —

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int EnumAdapters1Fn(IntPtr self, uint index, out IntPtr adapter);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int GetDesc1Fn(IntPtr self, out DXGI_ADAPTER_DESC1 desc);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int GetDescFn(IntPtr self, out DXGI_ADAPTER_DESC desc);

    // — Номера vtable-слотов —
    // IDXGIFactory1: IUnknown(0–2) + IDXGIFactory(3–9: MakeWindowAssociation, GetWindowAssociation,
    //   CreateSwapChain, CreateSwapChainForHwnd, CreateSwapChainForCoreWindow, GetDeviceSharedHandle, EnumAdapters)
    //   + EnumAdapters1(10).
    // IDXGIAdapter1: IDXGIObject(3–6: SetPrivateData, SetPrivateDataInterface, GetPrivateData, GetParent)
    //   + IDXGIAdapter(7–8: EnumOutputs, GetDesc) + GetDesc1(9).
    internal const int SlotEnumAdapters1 = 10;
    internal const int SlotGetDesc1 = 9;
    internal const int SlotGetDesc = 8;

    /// <summary>Делегат для функции COM-объекта по номеру vtable-слота.</summary>
    internal static TSlot GetSlot<TSlot>(IntPtr comObject, int slot)
        where TSlot : Delegate
    {
        IntPtr vtable = Marshal.ReadIntPtr(comObject);
        return Marshal.GetDelegateForFunctionPointer<TSlot>(
            Marshal.ReadIntPtr(vtable, slot * IntPtr.Size));
    }
}