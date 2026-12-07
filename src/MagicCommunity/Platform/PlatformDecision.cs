using System.Text.Json.Serialization;

namespace MagicCommunity.Platform;

public sealed record PlatformRequest(string Capability,bool ExperimentalOptIn=false);
[JsonPolymorphic(TypeDiscriminatorPropertyName="action")]
[JsonDerivedType(typeof(PlatformAction.Native),"native")]
[JsonDerivedType(typeof(PlatformAction.Fallback),"fallback")]
[JsonDerivedType(typeof(PlatformAction.ExperimentalOptIn),"experimental_opt_in")]
[JsonDerivedType(typeof(PlatformAction.Unsupported),"unsupported")]
public abstract record PlatformAction
{
    public sealed record Native : PlatformAction;
    public sealed record Fallback(string SchemeId) : PlatformAction;
    public sealed record ExperimentalOptIn(string FlagId,PlatformAction OnFailure) : PlatformAction;
    public sealed record Unsupported(string Reason) : PlatformAction;
}

public static class PlatformDecision
{
    // The report supplies time, evidence and registry. No clock, files, registry or global state.
    public static PlatformAction Resolve(CapabilityReport report,PlatformRequest request)
    {
        var row=report.Capabilities.SingleOrDefault(r=>r.Id==request.Capability&&r.Tier==report.Tier);
        if(row is null)return new PlatformAction.Unsupported("matrix_row_missing");
        var fallback=row.Fallback is null?null:report.FallbackSchemes.SingleOrDefault(s=>s.Id==row.Fallback&&s.Capabilities.Contains(row.Id,StringComparer.Ordinal));
        if(row.Fallback is not null&&fallback is null)return new PlatformAction.Unsupported("fallback_unregistered");
        if(row.Confidence==CapabilityConfidence.Assumed)return new PlatformAction.Unsupported("confidence_assumed");
        var evidence=report.Evidence.SingleOrDefault(e=>e.Id==row.Id);
        if(row.ReviewBy<report.EvaluatedOn)return new PlatformAction.Unsupported("matrix_review_expired");
        bool implemented=row.State is CapabilityState.Implemented or CapabilityState.Sampled or CapabilityState.Verified;
        if(row.Confidence==CapabilityConfidence.Verified&&row.State==CapabilityState.Verified)
        {
            if(evidence?.Available==true)return new PlatformAction.Native();
            return SafeFallback(row,fallback)?new PlatformAction.Fallback(fallback!.Id):new PlatformAction.Unsupported("capability_unavailable_or_unobserved");
        }
        var escape=report.Overrides.SingleOrDefault(o=>o.Id==row.Id);
        bool optIn=request.ExperimentalOptIn||escape is not null;
        if(!report.PreviewChannel||!optIn)return new PlatformAction.Unsupported("experimental_opt_in_required");
        if(escape is not null&&(escape.Expires<report.EvaluatedOn||string.IsNullOrWhiteSpace(escape.FlagId)))return new PlatformAction.Unsupported("override_expired_or_invalid");
        if(!implemented)return new PlatformAction.Unsupported("capability_unimplemented");
        if(!SafeFallback(row,fallback))return new PlatformAction.Unsupported("safe_fallback_required");
        if(evidence?.Available==false)return new PlatformAction.Unsupported("experimental_attempt_failed");
        return new PlatformAction.ExperimentalOptIn(escape?.FlagId??("caps."+row.Id),new PlatformAction.Fallback(fallback!.Id));
    }
    private static bool SafeFallback(CapabilityRow row,FallbackScheme? scheme)=>scheme is not null&&(row.Kind==CapabilityKind.Cosmetic||scheme.FunctionalVerified);

    // Record the outcome as a new snapshot; failure cannot mutate or promote the old evidence.
    public static (CapabilityReport Report,PlatformAction Action,CapabilityAttempt Attempt) CompleteExperimental(
        CapabilityReport report,PlatformRequest request,bool succeeded)
    {
        if(Resolve(report,request) is not PlatformAction.ExperimentalOptIn action)throw new ArgumentException("No safe experimental action was authorized.");
        var updated=new CapabilityReport(report.Os,report.Tier,report.Capabilities,report.FallbackSchemes,
            report.Evidence.Where(e=>e.Id!=request.Capability).Append(new(request.Capability,succeeded,"experimental_attempt (not certification)")),
            report.Overrides,report.PreviewChannel,report.EvaluatedOn);
        var result=succeeded?(PlatformAction)action:action.OnFailure;
        return (updated,result,new(request.Capability,report.Os.Build,report.Os.Ubr,true,succeeded?"succeeded":"failed",(result as PlatformAction.Fallback)?.SchemeId));
    }
}
