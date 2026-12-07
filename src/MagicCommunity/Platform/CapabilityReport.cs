using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace MagicCommunity.Platform;

public enum PlatformTier { A, B, C }
public enum CapabilityKind { Cosmetic, Functional }
public enum CapabilityState { Unimplemented, Stub, Implemented, Sampled, Verified }
public enum CapabilityConfidence { Verified, Experimental, Assumed }

// Null fingerprint flags mean unobserved, not a clean shell/signature result.
public sealed record OsIdentity
{
    public int Build {get;}
    public int Ubr {get;}
    public string Architecture {get;}
    public bool? ShellReplaced {get;}
    public bool? UnsignedModulesLoaded {get;}
    public string Fingerprint {get;}
    [JsonConstructor]
    public OsIdentity(int build,int ubr,string architecture,bool? shellReplaced=null,bool? unsignedModulesLoaded=null)
    {
        if(build<0||ubr<0||string.IsNullOrWhiteSpace(architecture))throw new ArgumentException("Invalid OS identity.");
        Build=build;Ubr=ubr;Architecture=architecture.Trim().ToLowerInvariant();ShellReplaced=shellReplaced;UnsignedModulesLoaded=unsignedModulesLoaded;
        string Flag(bool? value)=>value.HasValue?(value.Value?"true":"false"):"unknown";
        string canonical=string.Join("|",build.ToString(CultureInfo.InvariantCulture),ubr.ToString(CultureInfo.InvariantCulture),Architecture,Flag(shellReplaced),Flag(unsignedModulesLoaded));
        Fingerprint=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
    }
}

public sealed record CapabilityRow(string Id,CapabilityKind Kind,PlatformTier Tier,CapabilityState State,
    CapabilityConfidence Confidence,string Source,string? Fallback,DateOnly ReviewBy,string? Reason=null);
public sealed record FallbackScheme(string Id,ImmutableArray<string> Capabilities,string Source,bool FunctionalVerified=false);
public sealed record CapabilityEvidence(string Id,bool? Available,string Source);
public sealed record CapabilityOverride(string Id,string FlagId,DateOnly Expires);
public sealed record CapabilityAttempt(string Capability,int Build,int Ubr,bool Attempted,string Result,string? FallbackUsed);

public sealed record CapabilityReport
{
    public OsIdentity Os {get;}
    public PlatformTier Tier {get;}
    public string TierSource=>"provisional build bucket; not capability certification";
    public ImmutableArray<CapabilityRow> Capabilities {get;}
    public ImmutableArray<FallbackScheme> FallbackSchemes {get;}
    public ImmutableArray<CapabilityEvidence> Evidence {get;}
    public ImmutableArray<CapabilityOverride> Overrides {get;}
    public bool PreviewChannel {get;}
    public DateOnly EvaluatedOn {get;}
    public string Scope=>"Contract snapshot only; OS behavior not probed; legacy call paths unchanged.";
    public CapabilityReport(OsIdentity os,PlatformTier tier,IEnumerable<CapabilityRow> capabilities,
        IEnumerable<FallbackScheme> fallbackSchemes,IEnumerable<CapabilityEvidence>? evidence=null,
        IEnumerable<CapabilityOverride>? overrides=null,bool previewChannel=false,DateOnly evaluatedOn=default)
    {
        Os=os;Tier=tier;Capabilities=capabilities.ToImmutableArray();FallbackSchemes=fallbackSchemes.ToImmutableArray();
        Evidence=(evidence??[]).ToImmutableArray();Overrides=(overrides??[]).ToImmutableArray();PreviewChannel=previewChannel;EvaluatedOn=evaluatedOn;
        if(Capabilities.Any(r=>r.Tier!=tier)||Capabilities.Select(r=>r.Id).Distinct(StringComparer.Ordinal).Count()!=Capabilities.Length)
            throw new ArgumentException("Report requires unique rows for its tier.");
        if(Evidence.Select(r=>r.Id).Distinct(StringComparer.Ordinal).Count()!=Evidence.Length||Overrides.Select(r=>r.Id).Distinct(StringComparer.Ordinal).Count()!=Overrides.Length||
            FallbackSchemes.Select(r=>r.Id).Distinct(StringComparer.Ordinal).Count()!=FallbackSchemes.Length)throw new ArgumentException("Duplicate report entries.");
    }
}
