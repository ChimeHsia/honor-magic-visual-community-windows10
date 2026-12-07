namespace MagicCommunity.Platform.Effects;

/// <summary>Experimental region simulation, not a system corner preference. Use on the owning
/// window thread and dispose BEFORE destroying the HWND. No flag/OS strategy lives here.
/// Call Reapply after WM_SIZE / WM_DPICHANGED; this class does not install a window hook.</summary>
public sealed class RoundedCornerRegion(nint hwnd) : IDisposable
{
    private const string Experimental = "experimental region simulation; ";
    private nint original;
    private bool captured, disposed;
    private double radiusDips = 8;
    public int LastRadiusPixels { get; private set; }
    public uint LastDpi { get; private set; }
    public EffectResult? LastRestoreResult { get; private set; }

    /// <param name="dpiOverride">Probe input only. Production callers should use window DPI.</param>
    public EffectResult Apply(double radiusDips = 8, uint? dpiOverride = null)
    {
        try {
            if (disposed) return new(EffectOutcome.Failed, unchecked((int)0x8007139F), Experimental + "lease disposed; no OS call.");
            if (!EffectNative.IsWindow(hwnd)) return InvalidWindow();
            var capture = Capture();
            if (capture is not null) return capture;
            if (!EffectNative.GetWindowRect(hwnd, out var rect))
                return Fallback(EffectResult.LastError("GetWindowRect failed"));
            int width = checked(rect.Right - rect.Left), height = checked(rect.Bottom - rect.Top);
            uint dpi = dpiOverride ?? EffectNative.GetDpiForWindow(hwnd);
            if (width <= 0 || height <= 0 || dpi == 0 || !double.IsFinite(radiusDips) || radiusDips <= 0)
                return Fallback(new(EffectOutcome.Failed, unchecked((int)0x80070057), "invalid size, radius or DPI"));
            int radius = (int)Math.Max(1, Math.Min(Math.Ceiling(radiusDips * dpi / 96.0), Math.Min(width, height) / 2.0));
            nint expected = EffectNative.CreateRoundRectRgn(0, 0, width, height, checked(radius * 2), checked(radius * 2));
            if (expected == 0) return Fallback(EffectResult.LastError("CreateRoundRectRgn failed"));
            EffectResult result;
            try { result = AssignAndVerify(expected); }
            finally { EffectNative.DeleteObject(expected); }
            if (result.Outcome != EffectOutcome.Applied) return Fallback(result);
            this.radiusDips = radiusDips; LastDpi = dpi; LastRadiusPixels = radius;
            return new(EffectOutcome.Applied, 0, Experimental + $"SetWindowRgn accepted and GetWindowRgn/EqualRgn matched; DPI={dpi}, radiusPixels={radius}; synthesized S_OK; pixels unobserved.");
        }
        catch (Exception error) { return Fallback(EffectResult.Exception(error, "Apply region")); }
    }

    public EffectResult Reapply(uint? dpiOverride = null) => Apply(radiusDips, dpiOverride);
    public EffectResult SetEnabled(bool enabled, double radiusDips = 8, uint? dpiOverride = null) =>
        enabled ? Apply(radiusDips, dpiOverride) : Restore();

    public EffectResult Restore()
    {
        try {
            if (!captured) return LastRestoreResult = new(EffectOutcome.Applied, 0, Experimental + "no region owned; no OS call.");
            if (!EffectNative.IsWindow(hwnd)) return LastRestoreResult = InvalidWindow();
            var result = original == 0 ? ClearAndVerify() : AssignAndVerify(original);
            if (result.Outcome != EffectOutcome.Applied) return LastRestoreResult = Fallback(result);
            ReleaseSnapshot();
            return LastRestoreResult = new(EffectOutcome.Applied, 0, Experimental + "original region restored and GetWindowRgn validated; synthesized S_OK.");
        }
        catch (Exception error) { return LastRestoreResult = Fallback(EffectResult.Exception(error, "Restore region")); }
    }

    private EffectResult? Capture()
    {
        if (captured) return null;
        nint copy = EffectNative.CreateRectRgn(0, 0, 0, 0);
        if (copy == 0) return EffectResult.LastError(Experimental + "snapshot allocation failed; region untouched");
        try {
            // GetWindowRgn returns ERROR both for no explicit region and for an error.
            // On a live HWND with no reported error, retain the no-region (default rectangle)
            // state. An error with a Win32 code is refused rather than overwriting a snapshot.
            System.Runtime.InteropServices.Marshal.SetLastPInvokeError(0);
            int kind = EffectNative.GetWindowRgn(hwnd, copy);
            int error = System.Runtime.InteropServices.Marshal.GetLastPInvokeError();
            if (!EffectNative.IsWindow(hwnd)) return InvalidWindow();
            if (kind == 0 && error != 0)
                return new(EffectOutcome.Failed, EffectResult.Win32HResult(error), Experimental + "GetWindowRgn snapshot failed; region untouched.");
            if (kind != 0) { original = copy; copy = 0; }
            captured = true;
            return null;
        }
        finally { if (copy != 0) EffectNative.DeleteObject(copy); }
    }

    private EffectResult AssignAndVerify(nint expected)
    {
        nint transfer = EffectNative.CreateRectRgn(0, 0, 0, 0);
        if (transfer == 0) return EffectResult.LastError("region copy allocation failed");
        try {
            if (CombineRgn(transfer, expected, 0, 5 /* RGN_COPY */) == 0)
                return EffectResult.LastError("CombineRgn failed");
            if (EffectNative.SetWindowRgn(hwnd, transfer, true) == 0)
                return EffectResult.LastError("SetWindowRgn failed");
            // Successful SetWindowRgn transfers ownership; NEVER delete/use this HRGN again.
            transfer = 0;
        }
        finally { if (transfer != 0) EffectNative.DeleteObject(transfer); }
        nint actual = EffectNative.CreateRectRgn(0, 0, 0, 0);
        if (actual == 0) return EffectResult.LastError("verification allocation failed");
        try {
            if (EffectNative.GetWindowRgn(hwnd, actual) != 0 && EffectNative.EqualRgn(actual, expected))
                return new(EffectOutcome.Applied, 0, "region readback matched; synthesized S_OK");
            return new(EffectOutcome.Failed, unchecked((int)0x80004005), "GetWindowRgn/EqualRgn readback mismatch; synthesized E_FAIL");
        }
        finally { EffectNative.DeleteObject(actual); }
    }

    private EffectResult ClearAndVerify()
    {
        if (EffectNative.SetWindowRgn(hwnd, 0, true) == 0) return EffectResult.LastError("rectangular fallback SetWindowRgn(NULL) failed");
        nint check = EffectNative.CreateRectRgn(0, 0, 0, 0);
        if (check == 0) return EffectResult.LastError("rectangular verification allocation failed");
        try {
            System.Runtime.InteropServices.Marshal.SetLastPInvokeError(0);
            int kind = EffectNative.GetWindowRgn(hwnd, check);
            int error = System.Runtime.InteropServices.Marshal.GetLastPInvokeError();
            return kind == 0 && error == 0 && EffectNative.IsWindow(hwnd)
                ? new(EffectOutcome.Applied, 0, "default rectangle restored; GetWindowRgn reports no explicit region; synthesized S_OK")
                : new(EffectOutcome.Failed, EffectResult.Win32HResult(error), "rectangular readback failed; synthesized HRESULT");
        }
        finally { EffectNative.DeleteObject(check); }
    }

    private EffectResult Fallback(EffectResult failure)
    {
        try {
            var fallback = ClearAndVerify();
            return failure with { Note = Experimental + failure.Note + $"; rectangularFallback={fallback.Outcome}, HRESULT=0x{fallback.HResult:X8}: {fallback.Note}" };
        }
        catch (Exception error) {
            return failure with { Note = Experimental + failure.Note + "; rectangular fallback failed: " + error.GetType().Name + $" (0x{error.HResult:X8}); rectangle NOT confirmed." };
        }
    }

    private static EffectResult InvalidWindow() => new(EffectOutcome.Failed, unchecked((int)0x80070578), Experimental + "invalid HWND; synthesized HRESULT_FROM_WIN32(ERROR_INVALID_WINDOW_HANDLE).");
    private void ReleaseSnapshot() { if (original != 0) EffectNative.DeleteObject(original); original = 0; captured = false; }
    public void Dispose()
    {
        if (disposed) return;
        LastRestoreResult = Restore();
        ReleaseSnapshot(); disposed = true;
        GC.SuppressFinalize(this);
    }

    [System.Runtime.InteropServices.DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern int CombineRgn(nint destination, nint first, nint second, int mode);
}
