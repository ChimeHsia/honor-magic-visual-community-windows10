using System.Collections.Immutable;
using System.IO;
using System.Text.Json;

namespace MagicCommunity.Platform;

public static class PlatformProbe
{
    // Local only reads identity plus an existing snapshot; it never starts the collector implicitly.
    // capabilities.json follows platform/capabilities.schema.json and expires after 30 days.
    // caps.override.json: {"caps":{"override":[{"id":"...","flag_id":"...","expires":"2027-01-01"}]}}
    // Preview eligibility comes from the compiled version, never from these input files.
    public static CapabilityReport Local(string? root=null,bool previewChannel=false)
    {
        var (os,fingerprint)=PlatformCapabilityCollector.Identity();
        var contract=PlatformContract.Embedded();var date=DateOnly.FromDateTime(DateTime.UtcNow);
        contract.ValidateDebt(PlatformContract.EmbeddedText("debt.json"),date);
        var tier=os.Build>=22000?PlatformTier.A:os.Build>=17763?PlatformTier.B:PlatformTier.C;
        var evidence=ImmutableArray<CapabilityEvidence>.Empty;
        if(root is not null&&File.Exists(Path.Combine(root,"capabilities.json")))
            evidence=ReadEvidence(File.ReadAllText(Path.Combine(root,"capabilities.json")),os,contract,fingerprint.Id,DateTimeOffset.UtcNow);
        var overrides=ImmutableArray<CapabilityOverride>.Empty;
        if(root is not null&&File.Exists(Path.Combine(root,"caps.override.json")))
            overrides=ReadOverrides(File.ReadAllText(Path.Combine(root,"caps.override.json")),previewChannel,contract,date);
        // File evidence is observational: it cannot upgrade matrix confidence or select a new tier.
        return new(os,tier,contract.Rows.Where(r=>r.Tier==tier),contract.FallbackSchemes,evidence,overrides,previewChannel,date);
    }
    public static ImmutableArray<CapabilityEvidence> ReadEvidence(string json,OsIdentity expected,PlatformContract contract,
        string expectedSystemFingerprint,DateTimeOffset now)=>CapabilitySnapshotValidation.Evidence(
            CapabilitySnapshotValidation.Read(json,expected,expectedSystemFingerprint,contract,now));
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
