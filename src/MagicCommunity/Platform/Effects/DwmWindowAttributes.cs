namespace MagicCommunity.Platform.Effects;

/// <summary>Attribute primitives only. The caller owns capability/flag decisions.</summary>
public static class DwmWindowAttributes
{
    public static EffectResult TryApplyDarkMode(nint hwnd, bool enabled = true, int? buildOverride = null)
    {
        int build = buildOverride ?? Environment.OSVersion.Version.Build;
        // Legacy numeric ABI requested by the capability contract; no Win10 verification implied.
        return EffectNative.SetDwm(hwnd, build >= 18985 ? 20 : 19, enabled ? 1 : 0,
            "DWMWA_USE_IMMERSIVE_DARK_MODE");
    }

    public static EffectResult TryApplyRoundedCorners(nint hwnd, int? buildOverride = null)
    {
        // API availability guard, not a choice of rendering strategy. No simulated fallback here.
        if ((buildOverride ?? Environment.OSVersion.Version.Build) < 22000)
            return new(EffectOutcome.Unavailable, 0, "DWMWA_WINDOW_CORNER_PREFERENCE unavailable below build 22000; no OS call.");
        return EffectNative.SetDwm(hwnd, 33, 2, "DWMWA_WINDOW_CORNER_PREFERENCE (DWMWCP_ROUND)");
    }
}
