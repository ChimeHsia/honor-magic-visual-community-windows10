using System.Collections.Immutable;
using System.IO;
using System.Text.Json;
using MagicCommunity.Platform.Effects;

namespace MagicCommunity.Platform;

internal sealed record CapabilityObservation(string Id,bool? Available,string State,string Source,string Confidence,
    DateTimeOffset CollectedAt,string Fingerprint,string Scope,JsonElement Details);
internal sealed record PlatformCapabilitySnapshot(int SchemaVersion,OsIdentity OsIdentity,
    WindowEffectSystemFingerprint SystemFingerprint,string Fingerprint,DateTimeOffset CollectedAt,
    ImmutableArray<CapabilityObservation> Capabilities,TaskbarTopology Topology,string Scope);
internal sealed record TopologyWindow(string Handle,string? Parent,string ClassName,int Depth);
internal sealed record TaskbarTopology(string Layering,string LayeringDefinition,int RootCount,int HandleCount,
    int MaxDepth,ImmutableDictionary<string,int> ClassCounts,ImmutableArray<TopologyWindow> Windows,bool Truncated,
    string EnumerationStatus="enumerated",int? EnumerationError=null,int SkippedWindows=0,string? CallbackError=null,
    string? CurrentDesktop=null,string? EnumerationDesktop=null,int? CurrentDesktopEnumerationError=null,int? InputDesktopError=null);

internal static class CapabilitySnapshotValidation
{
    internal const string Source="tier-b-single-fingerprint";
    // Pure validation. Callers supply identity and time; rejection never enters a collector.
    internal static PlatformCapabilitySnapshot Read(string json,OsIdentity expected,string expectedFingerprint,
        PlatformContract contract,DateTimeOffset now)
    {
        using(var document=JsonDocument.Parse(json))
        {
            if(document.RootElement.TryGetProperty("os_identity",out var identity)&&identity.TryGetProperty("fingerprint",out _))
                throw new InvalidDataException("os_identity.fingerprint is obsolete; use the single system_fingerprint.id identity and matching references.");
        }
        PlatformCapabilitySnapshot snapshot;
        try{snapshot=JsonSerializer.Deserialize<PlatformCapabilitySnapshot>(json,PlatformContract.Json)??throw new InvalidDataException("Missing capability snapshot.");}
        catch(JsonException error){throw new InvalidDataException("Invalid capabilities.json schema.",error);}
        if(snapshot.SchemaVersion!=1||snapshot.OsIdentity is null||snapshot.SystemFingerprint is null||snapshot.SystemFingerprint.OsIdentity is null||snapshot.Topology is null||
            snapshot.OsIdentity.Build<17763||snapshot.OsIdentity.Build>=22000)
            throw new InvalidDataException("Missing capability snapshot identity or topology.");
        string authority=snapshot.SystemFingerprint.Id;
        if(expectedFingerprint.Length!=64||expectedFingerprint.Any(c=>!char.IsAsciiHexDigit(c))||authority!=expectedFingerprint||snapshot.Fingerprint!=authority||
            snapshot.OsIdentity!=expected||snapshot.SystemFingerprint.OsIdentity.Build!=expected.Build||
            snapshot.SystemFingerprint.OsIdentity.Ubr!=expected.Ubr||!snapshot.SystemFingerprint.Architecture.Equals(expected.Architecture,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("capabilities.json fingerprint or OS identity mismatch.");
        if(snapshot.CollectedAt==default||now-snapshot.CollectedAt>TimeSpan.FromDays(30)||snapshot.CollectedAt>now.AddMinutes(5))
            throw new InvalidDataException("capabilities.json expired (>30 days), missing date or future dated.");
        var ids=contract.Rows.Select(r=>r.Id).ToHashSet(StringComparer.Ordinal);
        if(snapshot.Capabilities.IsDefault||snapshot.Capabilities.Length!=ids.Count||!ids.SetEquals(snapshot.Capabilities.Select(r=>r.Id))||
            snapshot.Capabilities.Select(r=>r.Id).Distinct(StringComparer.Ordinal).Count()!=snapshot.Capabilities.Length)
            throw new InvalidDataException("Missing, duplicate or unknown capability observations.");
        foreach(var row in snapshot.Capabilities)
        {
            if(row.Source!=Source||row.Fingerprint!=authority||row.CollectedAt!=snapshot.CollectedAt||string.IsNullOrWhiteSpace(row.Scope)||row.Details.ValueKind!=JsonValueKind.Object)
                throw new InvalidDataException("Invalid capability observation provenance.");
            if(row.Available.HasValue?(row.State!="sampled"||row.Confidence!="sampled"):(row.State!="unimplemented"||row.Confidence!="experimental"))
                throw new InvalidDataException("Unobserved assertion cannot carry sampled evidence.");
            // Topology and file existence cannot establish these behavioral assertions.
            if(row.Id is CapabilityId.TaskbarGuardHideRestoreRoundtrip or CapabilityId.TrayCaptureSeesIcons or CapabilityId.SeelenHostStarts&&row.Available.HasValue)
                throw new InvalidDataException("Behavioral assertion was not safely probed.");
        }
        return snapshot;
    }
    internal static ImmutableArray<CapabilityEvidence> Evidence(PlatformCapabilitySnapshot snapshot)=>snapshot.Capabilities
        .Where(row=>row.Available.HasValue).Select(row=>new CapabilityEvidence(row.Id,row.Available,row.Source,row.Confidence,row.CollectedAt,row.Fingerprint)).ToImmutableArray();
}
