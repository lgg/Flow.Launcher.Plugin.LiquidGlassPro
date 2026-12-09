using System.Runtime.InteropServices;

namespace Flow.Launcher.Plugin.LiquidGlassPro.Native;

// ABI definitions from dxgi.h and d3d9.h. Vortice owns the COM references;
// this helper only invokes the documented interface slots on borrowed pointers.
internal static unsafe class AdapterIdentity
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Luid
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DxgiAdapterDesc
    {
        public fixed char Description[128];
        public uint VendorId, DeviceId, SubSysId, Revision;
        public nuint DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public Luid AdapterLuid;
    }

    internal static uint FindD3D9Ordinal(nint dxgiAdapter, nint direct3D9Ex)
    {
        if (dxgiAdapter == 0 || direct3D9Ex == 0)
            throw new ArgumentException("Adapter interfaces are unavailable.");
        var dxgi = *(nint**)dxgiAdapter;
        var d3d9 = *(nint**)direct3D9Ex;
        // IDXGIAdapter::GetDesc; IDirect3D9::GetAdapterCount;
        // IDirect3D9Ex::GetAdapterLUID (after CreateDeviceEx).
        var getDesc = (delegate* unmanaged[Stdcall]<nint, DxgiAdapterDesc*, int>)dxgi[8];
        var getCount = (delegate* unmanaged[Stdcall]<nint, uint>)d3d9[4];
        var getLuid = (delegate* unmanaged[Stdcall]<nint, uint, Luid*, int>)d3d9[21];
        DxgiAdapterDesc desc = default;
        Marshal.ThrowExceptionForHR(getDesc(dxgiAdapter, &desc));
        uint count = getCount(direct3D9Ex);
        for (uint i = 0; i < count; i++)
        {
            Luid candidate = default;
            if (getLuid(direct3D9Ex, i, &candidate) >= 0 &&
                candidate.LowPart == desc.AdapterLuid.LowPart &&
                candidate.HighPart == desc.AdapterLuid.HighPart)
                return i;
        }
        throw new NotSupportedException($"No D3D9Ex adapter matches DXGI LUID {desc.AdapterLuid.HighPart:X8}:{desc.AdapterLuid.LowPart:X8}; shared-surface rendering is unavailable.");
    }
}
