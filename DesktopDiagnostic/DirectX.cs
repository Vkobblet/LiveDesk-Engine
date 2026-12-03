using System.Runtime.InteropServices;

internal sealed unsafe class DirectX : IDisposable
{
    private nint api;
    private nint device;

    public DirectX(nint window, int width, int height, Action<string> log)
    {
        api = Direct3DCreate9(32);
        if (api == 0) throw new InvalidOperationException("Direct3DCreate9 вернул NULL.");
        try
        {
            var parameters = new PresentParameters
            {
                Width = (uint)width, Height = (uint)height, Count = 1, SwapEffect = 1,
                DeviceWindow = window, Windowed = 1, Interval = 0x80000000
            };
            var create = (delegate* unmanaged[Stdcall]<nint, uint, uint, nint, uint, PresentParameters*, nint*, int>)Methods(api)[16];
            nint created = 0;
            // HAL rasterization with software vertex processing. The test only clears the back buffer.
            int result = create(api, 0, 1, window, 0x20, &parameters, &created);
            device = created;
            log($"IDirect3D9::CreateDevice HAL HRESULT=0x{result:X8}");
            Check("CreateDevice", result);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Present(uint color)
    {
        var clear = (delegate* unmanaged[Stdcall]<nint, uint, nint, uint, uint, float, uint, int>)Methods(device)[43];
        Check("Clear", clear(device, 0, 0, 1, color, 1, 0));
        var present = (delegate* unmanaged[Stdcall]<nint, nint, nint, nint, nint, int>)Methods(device)[17];
        Check("Present", present(device, 0, 0, 0, 0));
    }

    public void Dispose()
    {
        Release(ref device);
        Release(ref api);
    }

    private static void Check(string operation, int result)
    {
        if (result < 0) throw new COMException($"Direct3D9 {operation}: HRESULT 0x{result:X8}", result);
    }

    private static nint* Methods(nint value) => *(nint**)value;

    private static void Release(ref nint value)
    {
        if (value == 0) return;
        var release = (delegate* unmanaged[Stdcall]<nint, uint>)Methods(value)[2];
        release(value);
        value = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PresentParameters
    {
        public uint Width, Height, Format, Count, MultiSampleType, MultiSampleQuality, SwapEffect;
        public nint DeviceWindow;
        public int Windowed, EnableAutoDepthStencil;
        public uint DepthStencilFormat, Flags, RefreshRate, Interval;
    }

    [DllImport("d3d9.dll")] private static extern nint Direct3DCreate9(uint sdkVersion);
}
