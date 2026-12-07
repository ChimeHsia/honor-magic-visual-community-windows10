using System.Runtime.InteropServices;
using System.Text.Json.Serialization;

namespace MagicCommunity.Platform.Effects;

[JsonConverter(typeof(JsonStringEnumConverter<AccentState>))]
public enum AccentState { BlurBehind = 3, AcrylicBlurBehind = 4 }

public sealed record AccentEffectResult(
    EffectOutcome Outcome, int HResult, string Note,
    AccentState RequestedState, AccentState? AcceptedState, AccentState? EffectiveState)
    : EffectResult(Outcome, HResult, Note);

// Local marker only: this does not register or verify the ABI in any capability ledger.
[AttributeUsage(AttributeTargets.Method)]
internal sealed class PrivateAbiAttribute(string id) : Attribute
{
    public string Id { get; } = id;
}

/// <summary>EXPERIMENTAL PRIVATE ABI. Caller must obtain explicit experimental authorization
/// through PlatformDecision before calling. No feature flag or strategy is evaluated here.</summary>
public static class AccentPolicyBlur
{
    private const string Risk = "experimental private ABI user32.window-composition.accent-policy; " +
        "undocumented layout/state values may change or silently stop working; " +
        "BOOL API has no native HRESULT; HRESULT synthesized; visual effective state is unobserved";

    public static AccentEffectResult TryApply(nint hwnd, AccentState state, uint gradientColorAbgr = 0xCC202020)
    {
        nint buffer = 0;
        try {
            if (state is not (AccentState.BlurBehind or AccentState.AcrylicBlurBehind))
                return new(EffectOutcome.Rejected, unchecked((int)0x80070057), Risk + "; invalid state, no OS call.", state, null, null);
            var policy = new AccentPolicy { State = (int)state, GradientColor = gradientColorAbgr };
            buffer = Marshal.AllocHGlobal(Marshal.SizeOf<AccentPolicy>());
            Marshal.StructureToPtr(policy, buffer, false);
            var data = new CompositionAttributeData { Attribute = 19, Data = buffer, Size = (nuint)Marshal.SizeOf<AccentPolicy>() };
            Marshal.SetLastPInvokeError(0);
            bool accepted = SetWindowCompositionAttribute(hwnd, ref data);
            int error = Marshal.GetLastPInvokeError();
            return new(accepted ? EffectOutcome.Applied : EffectOutcome.Rejected,
                accepted ? 0 : EffectResult.Win32HResult(error), Risk + $"; Win32Error={error}; accepted value is not a visual readback.",
                state, accepted ? state : null, null);
        }
        catch (Exception error) {
            var result = EffectResult.Exception(error, Risk);
            return new(result.Outcome, result.HResult, result.Note, state, null, null);
        }
        finally { if (buffer != 0) Marshal.FreeHGlobal(buffer); }
    }

    // PRIVATE ABI, x64 layout: 16-byte accent policy and 24-byte composition data.
    // WCA_ACCENT_POLICY=19, states 3/4 are not public SDK contracts. Wrong layouts can
    // corrupt memory; successful BOOL does not certify blur/acrylic rendering or Win10 support.
    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy { public int State, Flags; public uint GradientColor; public int AnimationId; }
    [StructLayout(LayoutKind.Sequential)]
    private struct CompositionAttributeData { public int Attribute; public nint Data; public nuint Size; }

    [PrivateAbi("user32.window-composition.accent-policy")]
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowCompositionAttribute(nint hwnd, ref CompositionAttributeData data);
}
