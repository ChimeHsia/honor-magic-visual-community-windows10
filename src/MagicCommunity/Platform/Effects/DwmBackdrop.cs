namespace MagicCommunity.Platform.Effects;

public static class DwmBackdrop
{
    public static EffectResult TryApplySystemBackdrop(nint hwnd, int? buildOverride = null)
    {
        if ((buildOverride ?? Environment.OSVersion.Version.Build) < 22000)
            return new(EffectOutcome.Unavailable, 0, "DWMWA_SYSTEMBACKDROP_TYPE unavailable below build 22000; no OS call.");
        // Use MAINWINDOW (2). This is an attempt, not a support assertion for 22000:
        // the public enum is documented from 22621; older builds may reject attribute 38.
        // https://learn.microsoft.com/windows/win32/api/dwmapi/ne-dwmapi-dwm_systembackdrop_type
        return EffectNative.SetDwm(hwnd, 38, 2, "DWMWA_SYSTEMBACKDROP_TYPE (DWMSBT_MAINWINDOW)");
    }
}
