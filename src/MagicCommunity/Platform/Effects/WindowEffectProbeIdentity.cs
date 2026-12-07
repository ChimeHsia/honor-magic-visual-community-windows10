using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace MagicCommunity.Platform.Effects;

internal sealed record WindowEffectOsIdentity(int Build, int Ubr, string Edition);

internal sealed record WindowEffectSystemFingerprint(
    string Id, WindowEffectOsIdentity OsIdentity, string Architecture,
    string ConfiguredMachineShell, string ConfiguredUserShell,
    string ShellReplacementAssessment, string LoadedNonMicrosoftSignedModulesAssessment);

// Probe metadata only: it does not set capability confidence or choose application behavior.
internal static class WindowEffectProbeIdentity
{
    private const string VersionKey = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
    private const string MachineShellKey = VersionKey + @"\Winlogon";
    private const string UserShellKey = @"HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon";

    internal static (WindowEffectOsIdentity OsIdentity, WindowEffectSystemFingerprint Fingerprint) Capture()
    {
        var os = new WindowEffectOsIdentity(Environment.OSVersion.Version.Build,
            Registry.GetValue(VersionKey, "UBR", -1) is int ubr ? ubr : -1,
            Registry.GetValue(VersionKey, "EditionID", "unknown")?.ToString() ?? "unknown");
        string architecture = RuntimeInformation.ProcessArchitecture.ToString();
        string machineShell = Registry.GetValue(MachineShellKey, "Shell", "unknown")?.ToString() ?? "unknown";
        string userShell = Registry.GetValue(UserShellKey, "Shell", "not configured")?.ToString() ?? "not configured";
        // Host name is hashed, never emitted. This is a single-host sampling key, not proof
        // that the active shell or every loaded module is authentic/unmodified.
        string key = string.Join("|", Environment.MachineName, os.Build, os.Ubr, os.Edition,
            architecture, machineShell, userShell);
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant();
        return (os, new(hash, os, architecture, machineShell, userShell,
            "Configuration recorded; live shell replacement status not assessed.",
            "Not assessed; no Authenticode inventory of loaded modules. This fingerprint cannot authorize verified confidence."));
    }
}
