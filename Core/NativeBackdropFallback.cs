using System;
using System.Windows;
using System.Windows.Media;
using Flow.Launcher.Plugin.LiquidGlassPro.Native;

namespace Flow.Launcher.Plugin.LiquidGlassPro.Core;

internal sealed class NativeBackdropFallback
{
    private IntPtr _hwnd;
    private int _ownedMode, _previousDwm = Win32Interop.DWMSBT_NONE;
    private uint _color;
    private bool _attempted;
    public string Mode { get; private set; } = "None";
    public string Detail { get; private set; } = "";

    // A native API accepting a request does not prove that the layered WPF
    // window actually displays the material. Keep a translucent WPF tint.
    public void Apply(IntPtr hwnd, Color tint, byte alpha)
    {
        uint abgr = ((uint)alpha << 24) | ((uint)tint.B << 16) | ((uint)tint.G << 8) | tint.R;
        if (_attempted && hwnd == _hwnd && _color == abgr) return;
        Clear();
        _attempted = true;
        _hwnd = hwnd;
        _color = abgr;
        Mode = "WPF translucent tint";
        Detail = "Native material unavailable or not requested.";
        if (hwnd == IntPtr.Zero || SystemParameters.HighContrast) return;
        if (Win32Interop.IsLayered(hwnd))
        {
            Detail = "Native Acrylic disabled on layered WPF windows to avoid rectangular spill.";
            return;
        }

        if (RenderingPolicy.SupportsSystemBackdrop(Environment.OSVersion.Version.Build, Win32Interop.IsLayered(hwnd)))
        {
            if (Win32Interop.DwmGetWindowAttribute(hwnd, Win32Interop.DWMWA_SYSTEMBACKDROP_TYPE, out int previous, sizeof(int)) == 0)
                _previousDwm = previous;
            int value = Win32Interop.DWMSBT_TRANSIENTWINDOW;
            var margins = new Win32Interop.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            int frame = Win32Interop.DwmExtendFrameIntoClientArea(hwnd, ref margins);
            int hr = frame == 0 ? Win32Interop.DwmSetWindowAttribute(hwnd, Win32Interop.DWMWA_SYSTEMBACKDROP_TYPE, ref value, sizeof(int)) : frame;
            if (hr == 0)
            {
                _ownedMode = 1;
                Mode = "Windows 11 DWM Acrylic requested";
                Detail = "Native API accepted (visual result not verified).";
                return;
            }
            Detail = $"DWM backdrop failed: 0x{hr:X8}.";
            if (frame == 0) { margins = default; Win32Interop.DwmExtendFrameIntoClientArea(hwnd, ref margins); }
        }

        // Windows 10 compatibility (and layered Windows 11 windows): best-effort
        // accent policy, not the Windows 11-only DWMWA_SYSTEMBACKDROP_TYPE.
        if (RenderingPolicy.SupportsLegacyAcrylic(Environment.OSVersion.Version.Build) && Win32Interop.TrySetAccent(hwnd, 4, abgr))
        {
            _ownedMode = 2;
            Mode = "Legacy Acrylic requested";
            Detail = "Accent API accepted; composition on layered WPF windows is driver/OS dependent.";
        }
        else if (OperatingSystem.IsWindowsVersionAtLeast(10) && Win32Interop.TrySetAccent(hwnd, 3, 0))
        {
            _ownedMode = 2;
            Mode = "Legacy blur requested";
            Detail = "Accent API accepted; visual blur is not guaranteed.";
        }
        else Detail += " Legacy accent request unavailable or rejected.";
    }

    public void Clear()
    {
        if (_hwnd != IntPtr.Zero)
        {
            if (_ownedMode == 2) Win32Interop.TrySetAccent(_hwnd, 0, 0);
            if (_ownedMode == 1)
            {
                Win32Interop.DwmSetWindowAttribute(_hwnd, Win32Interop.DWMWA_SYSTEMBACKDROP_TYPE, ref _previousDwm, sizeof(int));
                if (_previousDwm == Win32Interop.DWMSBT_NONE)
                {
                    var margins = new Win32Interop.MARGINS();
                    Win32Interop.DwmExtendFrameIntoClientArea(_hwnd, ref margins);
                }
            }
        }
        _hwnd = IntPtr.Zero;
        _ownedMode = 0;
        _previousDwm = Win32Interop.DWMSBT_NONE;
        _attempted = false;
        Mode = "None";
        Detail = "";
    }
}
