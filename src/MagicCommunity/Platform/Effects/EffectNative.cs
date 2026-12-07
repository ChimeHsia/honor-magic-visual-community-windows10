using System.Runtime.InteropServices;

namespace MagicCommunity.Platform.Effects;

internal static class EffectNative
{
    // Diagnostic counter lets contract probes prove a build override bypassed DWM entirely.
    internal static long DwmSetCallCount;
    internal static EffectResult SetDwm(nint hwnd, int attribute, int value, string note)
    {
        try {
            Interlocked.Increment(ref DwmSetCallCount);
            int hr = DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int));
            return new(hr >= 0 ? EffectOutcome.Applied : EffectOutcome.Rejected, hr,
                $"{note}; attribute={attribute}, value={value}; API acceptance only, visual output not observed.");
        }
        catch (Exception error) { return EffectResult.Exception(error, note); }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Rect { internal int Left, Top, Right, Bottom; }

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool GetWindowRect(nint hwnd, out Rect rect);
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    internal static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    internal static extern int SetWindowRgn(nint hwnd, nint region, [MarshalAs(UnmanagedType.Bool)] bool redraw);
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    internal static extern int GetWindowRgn(nint hwnd, nint region);
    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    internal static extern nint CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    internal static extern nint CreateRoundRectRgn(int left, int top, int right, int bottom, int ellipseWidth, int ellipseHeight);
    [DllImport("gdi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool EqualRgn(nint first, nint second);
    [DllImport("gdi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool PtInRegion(nint region, int x, int y);
    [DllImport("gdi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool DeleteObject(nint value);
}
