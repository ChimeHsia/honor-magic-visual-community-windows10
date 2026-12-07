using System.Runtime.InteropServices;
using System.Text.Json.Serialization;

namespace MagicCommunity.Platform.Effects;

[JsonConverter(typeof(JsonStringEnumConverter<EffectOutcome>))]
public enum EffectOutcome { Applied, Rejected, Failed, Unavailable }

/// <summary>Applied means the API accepted the operation, not that pixels were observed.
/// HResult is the native HRESULT for DWM, or an explicitly noted conversion for BOOL APIs.
/// Unavailable with HResult == 0 means no native effect call was made.</summary>
public record EffectResult(EffectOutcome Outcome, int HResult, string Note)
{
    internal static EffectResult Exception(Exception error, string operation) => new(
        error is DllNotFoundException or EntryPointNotFoundException ? EffectOutcome.Unavailable : EffectOutcome.Failed,
        error.HResult, $"{operation}: {error.GetType().Name}: {error.Message}");

    internal static int Win32HResult(int error) => error > 0
        ? unchecked((int)(0x80070000u | ((uint)error & 0xffff))) : unchecked((int)0x80004005);

    internal static EffectResult LastError(string note) => new(EffectOutcome.Failed,
        Win32HResult(Marshal.GetLastPInvokeError()), note + "; HRESULT synthesized from Win32 error (E_FAIL if none).");
}
