using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace MagicCommunity.Platform.Effects;

/// <summary>Owned offscreen HWND contract probes. No visual or cross-OS certification.</summary>
public static class NativeWindowEffectTests
{
    public static int RunCommand(string root, string[] args)
    {
        int at = Array.IndexOf(args, "--report");
        if (!args.Contains("--window-effects-test") || at < 0 || at + 1 >= args.Length)
            throw new ArgumentException("Expected --window-effects-test --report <json>");
        var report = JsonSerializer.SerializeToElement(Run(root), StateStore.Json);
        StateStore.AtomicWrite(Path.GetFullPath(args[at + 1]), report.GetRawText(), null);
        return report.GetProperty("allPass").GetBoolean() ? 0 : 1;
    }

    public static object Run(string root)
    {
        var (identity, fingerprint) = WindowEffectProbeIdentity.Capture();
        var checks = new List<object>();
        var observations = new List<object>();
        bool allPass = true;
        void Expect(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        void Check(string name, Action action)
        {
            try { action(); checks.Add(new { name, pass = true, skipped = false, OsIdentity = identity, system_fingerprint = fingerprint, confidence = "sampled" }); }
            catch (Exception error) { allPass = false; checks.Add(new { name, pass = false, skipped = false, OsIdentity = identity, system_fingerprint = fingerprint, confidence = "sampled", error = error.ToString() }); }
        }
        void Skip(string name, string reason) => checks.Add(new { name, pass = true, skipped = true,
            reason, OsIdentity = identity, system_fingerprint = fingerprint, confidence = (string?)null });
        void Observe(string name, EffectResult result) => observations.Add(new { name,
            result = JsonSerializer.SerializeToElement(result, result.GetType(), StateStore.Json),
            hResultHex = $"0x{result.HResult:X8}", OsIdentity = identity, system_fingerprint = fingerprint,
            confidence = "sampled", confidenceScope = "Single-host API response or region readback only; not visual verification, fleet compatibility or capability promotion." });
        void Applied(string name, EffectResult result) { Observe(name, result); Expect(result.Outcome == EffectOutcome.Applied, $"Expected Applied; got {result.Outcome}, 0x{result.HResult:X8}: {result.Note}"); }

        Check("probe-identity-is-present", () => Expect(identity.Build > 0 && identity.Ubr >= 0 && identity.Edition != "unknown" && fingerprint.Id.Length == 64, "OS identity/fingerprint incomplete"));
        Check("native-dark-titlebar-host-contract", () => {
            using var window = new ProbeWindow();
            var result = DwmWindowAttributes.TryApplyDarkMode(window.Handle);
            Applied("native-dark-titlebar", result);
            Expect(result.Note.Contains($"attribute={(identity.Build >= 18985 ? 20 : 19)},"), "Wrong host dark-mode attribute number");
        });
        foreach (var name in new[] { "native-backdrop", "native-corner-attribute" }) {
            if (identity.Build < 22000) {
                Check(name + "-host-Unavailable-without-DWM", () => {
                    using var window = new ProbeWindow();
                    long before = Interlocked.Read(ref EffectNative.DwmSetCallCount);
                    var result = name == "native-backdrop" ? DwmBackdrop.TryApplySystemBackdrop(window.Handle)
                        : DwmWindowAttributes.TryApplyRoundedCorners(window.Handle);
                    Observe(name, result);
                    Expect(result.Outcome == EffectOutcome.Unavailable && result.HResult == 0,
                        "Pre-22000 host must return Unavailable/0");
                    Expect(before == Interlocked.Read(ref EffectNative.DwmSetCallCount) && EffectNative.IsWindow(window.Handle),
                        "Unavailable host branch touched DWM or destroyed the HWND");
                });
                Skip(name + "-Win11-Applied", $"Host build {identity.Build} is below 22000; the Win11 branch was not executed and has no sampled evidence.");
            }
            else Check(name + "-Win11-Applied", () => {
                using var window = new ProbeWindow();
                var result = name == "native-backdrop" ? DwmBackdrop.TryApplySystemBackdrop(window.Handle)
                    : DwmWindowAttributes.TryApplyRoundedCorners(window.Handle);
                Applied(name, result);
            });
        }

        Check("19045-overrides-do-not-call-DWM", () => {
            using var window = new ProbeWindow();
            long before = Interlocked.Read(ref EffectNative.DwmSetCallCount);
            foreach (var entry in new[] {
                ("override-backdrop", DwmBackdrop.TryApplySystemBackdrop(window.Handle, 19045)),
                ("override-corner", DwmWindowAttributes.TryApplyRoundedCorners(window.Handle, 19045)),
                ("override-backdrop-null-HWND", DwmBackdrop.TryApplySystemBackdrop(0, 19045)),
                ("override-corner-null-HWND", DwmWindowAttributes.TryApplyRoundedCorners(0, 19045)) }) {
                Observe(entry.Item1, entry.Item2);
                Expect(entry.Item2.Outcome == EffectOutcome.Unavailable && entry.Item2.HResult == 0, "Override must bypass the OS with Unavailable/0");
            }
            Expect(before == Interlocked.Read(ref EffectNative.DwmSetCallCount), "DWM was called despite override");
            Expect(EffectNative.IsWindow(window.Handle), "Owned HWND no longer alive");
        });

        Check("dark-mode-attribute-number-contract", () => {
            using var window = new ProbeWindow();
            var legacy = DwmWindowAttributes.TryApplyDarkMode(window.Handle, false, 18984);
            var modern = DwmWindowAttributes.TryApplyDarkMode(window.Handle, false, 18985);
            Observe("dark-mode-18984-ABI-attempt", legacy); Observe("dark-mode-18985-ABI-attempt", modern);
            Expect(legacy.Note.Contains("attribute=19,") && modern.Note.Contains("attribute=20,"), "Wrong attribute number at 18985 boundary");
        });

        foreach (uint dpi in new uint[] { 96, 192 })
            Check("region-roundtrip-resize-dpi-" + dpi, () => {
                using var window = new ProbeWindow();
                SetInitialRegion(window.Handle, EffectNative.CreateRectRgn(0, 0, 240, 180));
                using var region = new RoundedCornerRegion(window.Handle);
                Applied("region-apply-" + dpi, region.Apply(8, dpi));
                Expect(region.LastRadiusPixels == 8 * dpi / 96, "DPI input did not scale radius");
                Inspect(window.Handle, (handle, kind) => {
                    Expect(kind == 3, "Rounded region must be COMPLEXREGION");
                    Expect(!EffectNative.PtInRegion(handle, 0, 0) && EffectNative.PtInRegion(handle, 120, 90), "Rounded shape must exclude corner and retain center");
                    Expect(EffectNative.PtInRegion(handle, 3, 3) == (dpi == 96), "DPI-scaled corner geometry not observed");
                });
                Expect(SetWindowPos(window.Handle, 0, -32000, -32000, 360, 240, 0x14), "Resize failed");
                Applied("region-resize-" + dpi, region.Reapply(dpi));
                Inspect(window.Handle, (handle, kind) => Expect(kind == 3 && EffectNative.PtInRegion(handle, 300, 120), "Region did not expand after resize"));
                Applied("region-disable-" + dpi, region.SetEnabled(false));
                Inspect(window.Handle, (handle, kind) => {
                    nint expected = EffectNative.CreateRectRgn(0, 0, 240, 180);
                    try { Expect(kind == 2 && EffectNative.EqualRgn(handle, expected), "Disable failed to restore original rectangle"); }
                    finally { EffectNative.DeleteObject(expected); }
                });
            });

        Check("default-region-window-DPI-and-disposal", () => {
            using var window = new ProbeWindow();
            Inspect(window.Handle, (_, kind) => Expect(kind == 0, "Probe must start with no explicit region"));
            var region = new RoundedCornerRegion(window.Handle);
            try {
                Applied("region-window-DPI", region.Apply());
                Expect(region.LastDpi == EffectNative.GetDpiForWindow(window.Handle) && region.LastDpi != 0, "Window DPI not used");
            }
            finally { region.Dispose(); }
            Applied("region-dispose-restore-default", region.LastRestoreResult!);
            Inspect(window.Handle, (_, kind) => Expect(kind == 0 && EffectNative.IsWindow(window.Handle), "Default rectangle not restored"));
        });

        Check("original-complex-region-preserved", () => {
            using var window = new ProbeWindow();
            SetInitialRegion(window.Handle, EffectNative.CreateRoundRectRgn(0, 0, 230, 170, 44, 44));
            using var region = new RoundedCornerRegion(window.Handle);
            Applied("region-replace-complex", region.Apply(8, 96));
            Applied("region-restore-complex", region.Restore());
            Inspect(window.Handle, (handle, kind) => {
                nint expected = EffectNative.CreateRoundRectRgn(0, 0, 230, 170, 44, 44);
                try { Expect(kind == 3 && EffectNative.EqualRgn(handle, expected), "Original complex region lost"); }
                finally { EffectNative.DeleteObject(expected); }
            });
        });

        Check("region-failure-falls-back-to-rectangle", () => {
            using var window = new ProbeWindow();
            using var region = new RoundedCornerRegion(window.Handle);
            Applied("region-before-invalid-radius", region.Apply(8, 96));
            var result = region.Apply(double.NaN, 96); Observe("region-invalid-radius", result);
            Expect(result.Outcome == EffectOutcome.Failed && result.HResult != 0, "Invalid radius must fail honestly");
            Inspect(window.Handle, (_, kind) => Expect(kind == 0 && EffectNative.IsWindow(window.Handle), "Failure left a clipped region"));
            Applied("region-restore-after-failure", region.Restore());
        });

        Check("invalid-HWND-preserves-DWM-rejection-HRESULT", () => {
            var result = DwmWindowAttributes.TryApplyDarkMode(0);
            Observe("dark-invalid-HWND", result);
            Expect(result.Outcome == EffectOutcome.Rejected && result.HResult < 0, "DWM rejection HRESULT lost");
        });

        foreach (var state in new[] { AccentState.BlurBehind, AccentState.AcrylicBlurBehind })
            Check("accent-structured-result-" + state, () => {
                using var window = new ProbeWindow();
                foreach (nint handle in new[] { window.Handle, (nint)0 }) {
                    var result = AccentPolicyBlur.TryApply(handle, state);
                    Observe("accent-" + state + (handle == 0 ? "-invalid-HWND" : ""), result);
                    Expect(result.Outcome is EffectOutcome.Applied or EffectOutcome.Rejected or EffectOutcome.Failed, "Expected structured acceptance or rejection/failure");
                    Expect(result.RequestedState == state && result.EffectiveState is null && result.Note.Contains("private ABI"), "Private ABI uncertainty lost");
                    Expect(result.Outcome == EffectOutcome.Applied ? result.HResult == 0 && result.AcceptedState == state : result.HResult != 0 && result.AcceptedState is null,
                        "BOOL conversion or accepted-state contract invalid");
                }
            });

        return new {
            schemaVersion = 1, at = DateTimeOffset.UtcNow, root = Path.GetFullPath(root),
            system = new { osVersion = Environment.OSVersion.Version.ToString(), architecture = RuntimeInformation.ProcessArchitecture.ToString(), runtime = Environment.Version.ToString(), interactive = Environment.UserInteractive },
            OsIdentity = identity, system_fingerprint = fingerprint, confidence = "sampled",
            allPass, checks, observations,
            notSampled = new[] {
                "Unexecuted OS/build branches, including Win11 Applied assertions when skipped.",
                "Accent blur/acrylic pixels: BOOL acceptance only; EffectiveState remains null.",
                "DWM material/titlebar/corner pixels and physical monitor DPI transitions.",
                "Native allocation/SetWindowRgn failure injection and concurrent HWND destruction; invalid-radius fallback alone was exercised.",
                "Live shell replacement and loaded-module Authenticode inventory; fingerprint records these gaps explicitly."
            },
            scope = "Offscreen HWND API/region contracts on the recorded host only. Confidence sampled describes observations, not capability promotion. Win11 assertions conditionally skip below 22000. No visual, Win10 fleet or private-ABI certification. DPI overrides are synthetic inputs, not physical monitor moves. Applied never establishes verified confidence."
        };
    }

    private static void Inspect(nint hwnd, Action<nint, int> inspect)
    {
        nint region = EffectNative.CreateRectRgn(0, 0, 0, 0);
        if (region == 0) throw new InvalidOperationException("Probe region allocation failed");
        try { inspect(region, EffectNative.GetWindowRgn(hwnd, region)); }
        finally { EffectNative.DeleteObject(region); }
    }

    private static void SetInitialRegion(nint hwnd, nint region)
    {
        if (region == 0) throw new InvalidOperationException("Initial region allocation failed");
        if (EffectNative.SetWindowRgn(hwnd, region, false) != 0) return; // OS owns it now.
        EffectNative.DeleteObject(region);
        throw new InvalidOperationException("Initial SetWindowRgn failed");
    }

    private sealed class ProbeWindow : IDisposable
    {
        internal nint Handle { get; }
        internal ProbeWindow()
        {
            Handle = CreateWindowExW(0, "STATIC", "Magic.WindowEffects.ContractProbe", 0x00CF0000,
                -32000, -32000, 240, 180, 0, 0, 0, 0);
            if (Handle == 0) throw new InvalidOperationException($"CreateWindowExW failed: {Marshal.GetLastPInvokeError()}");
        }
        public void Dispose() { if (!DestroyWindow(Handle)) throw new InvalidOperationException("Probe HWND cleanup failed"); }
    }

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowExW(uint exStyle, string className, string title, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
}
