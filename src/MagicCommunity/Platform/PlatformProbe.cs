using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace MagicCommunity.Platform;

public static class PlatformProbe
{
    // Identity collection only. No capability API calls, shell changes, module loads or behavioral probes.
    // capabilities.json: {"schema_version":1,"fingerprint":"...","capabilities":[{"id":"...","available":true,"source":"..."}]}
    // caps.override.json: {"caps":{"override":[{"id":"...","flag_id":"...","expires":"2027-01-01"}]}}
    // Preview eligibility comes from the compiled version, never from these input files.
    public static CapabilityReport Local(string? root=null,bool previewChannel=false)
    {
        using var version=Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion")??throw new InvalidDataException("Missing Windows identity.");
        int build=int.Parse(Convert.ToString(version.GetValue("CurrentBuildNumber"),CultureInfo.InvariantCulture)??throw new InvalidDataException("Missing Windows build."),CultureInfo.InvariantCulture);
        int ubr=Convert.ToInt32(version.GetValue("UBR")??throw new InvalidDataException("Missing Windows UBR."),CultureInfo.InvariantCulture);
        var os=new OsIdentity(build,ubr,RuntimeInformation.OSArchitecture.ToString());
        var contract=PlatformContract.Embedded();var date=DateOnly.FromDateTime(DateTime.UtcNow);
        contract.ValidateDebt(PlatformContract.EmbeddedText("debt.json"),date);
        var tier=build>=22000?PlatformTier.A:build>=17763?PlatformTier.B:PlatformTier.C;
        var evidence=ImmutableArray<CapabilityEvidence>.Empty;
        if(root is not null&&File.Exists(Path.Combine(root,"capabilities.json")))
            evidence=ReadEvidence(File.ReadAllText(Path.Combine(root,"capabilities.json")),os,contract);
        var overrides=ImmutableArray<CapabilityOverride>.Empty;
        if(root is not null&&File.Exists(Path.Combine(root,"caps.override.json")))
            overrides=ReadOverrides(File.ReadAllText(Path.Combine(root,"caps.override.json")),previewChannel,contract,date);
        // File evidence is observational: it cannot upgrade matrix confidence or select a new tier.
        return new(os,tier,contract.Rows.Where(r=>r.Tier==tier),contract.FallbackSchemes,evidence,overrides,previewChannel,date);
    }
    public static ImmutableArray<CapabilityEvidence> ReadEvidence(string json,OsIdentity expected,PlatformContract contract)
    {
        using var document=JsonDocument.Parse(json);var root=document.RootElement;
        if(root.GetProperty("schema_version").GetInt32()!=1||root.GetProperty("fingerprint").GetString()!=expected.Fingerprint)
            throw new InvalidDataException("capabilities.json must match this exact OS fingerprint.");
        var result=root.GetProperty("capabilities").Deserialize<ImmutableArray<CapabilityEvidence>>(PlatformContract.Json);
        if(result.IsDefault||result.Select(e=>e.Id).Distinct(StringComparer.Ordinal).Count()!=result.Length||result.Any(e=>!contract.Rows.Any(r=>r.Id==e.Id)||string.IsNullOrWhiteSpace(e.Source)))throw new InvalidDataException("Invalid capability evidence.");
        return result;
    }
    public static ImmutableArray<CapabilityOverride> ReadOverrides(string json,bool previewChannel,PlatformContract contract,DateOnly today)
    {
        using var document=JsonDocument.Parse(json);
        var result=document.RootElement.GetProperty("caps").GetProperty("override").Deserialize<ImmutableArray<CapabilityOverride>>(PlatformContract.Json);
        if(result.IsDefault)throw new InvalidDataException("caps.override must be an array.");
        if(!previewChannel&&result.Length>0)throw new InvalidDataException("caps.override is preview-only.");
        if(result.Select(o=>o.Id).Distinct(StringComparer.Ordinal).Count()!=result.Length||result.Any(o=>!contract.Rows.Any(r=>r.Id==o.Id)||string.IsNullOrWhiteSpace(o.FlagId)||o.Expires<today))throw new InvalidDataException("Invalid or expired caps.override.");
        return result;
    }
    public static void WriteOverrides(string root,IEnumerable<CapabilityOverride> overrides,bool previewChannel)
    {
        if(!previewChannel)throw new InvalidOperationException("caps.override is preview-only.");
        string json=JsonSerializer.Serialize(new{caps=new{@override=overrides.ToImmutableArray()}},PlatformContract.Json);
        _=ReadOverrides(json,previewChannel,PlatformContract.Embedded(),DateOnly.FromDateTime(DateTime.UtcNow));
        StateStore.AtomicWrite(Path.Combine(root,"caps.override.json"),json,null);
    }
}

public static class PlatformStartup
{
    // Called once by the primary UI process, before constructing its controller.
    // Errors propagate to Program's startup-failure handler; no local catch/fail-open.
    public static CapabilityReport Initialize(string root,bool previewChannel)
    {
        var report=PlatformProbe.Local(root,previewChannel);
        var decisions=report.Capabilities.Select(row=>new {capability=row.Id,action=PlatformDecision.Resolve(report,new(row.Id))}).ToArray();
        var attempts=decisions.Where(d=>report.Overrides.Any(o=>o.Id==d.capability)).Select(d=>new CapabilityAttempt(d.capability,report.Os.Build,report.Os.Ubr,false,
            d.action is PlatformAction.ExperimentalOptIn?"authorized_not_executed":"rejected",null)).ToArray();
        StateStore.AtomicWrite(Path.Combine(root,"capability-report.json"),JsonSerializer.Serialize(new{schemaVersion=1,report,decisions,attempts},PlatformContract.Json),null);
        return report;
    }
}
