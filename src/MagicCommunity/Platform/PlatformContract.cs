using System.Collections.Immutable;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MagicCommunity.Platform;

public sealed record PlatformContract(int SchemaVersion,ImmutableArray<FallbackScheme> FallbackSchemes,ImmutableArray<CapabilityRow> Rows)
{
    public static JsonSerializerOptions Json
    {
        get
        {
            var options=new JsonSerializerOptions {PropertyNamingPolicy=JsonNamingPolicy.SnakeCaseLower,WriteIndented=true,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow};
            options.Converters.Add(new JsonStringEnumConverter<PlatformTier>(allowIntegerValues:false));
            options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower,allowIntegerValues:false));
            return options;
        }
    }
    public static PlatformContract Parse(string json)
    {
        var contract=JsonSerializer.Deserialize<PlatformContract>(json,Json)??throw new InvalidDataException("Missing platform contract.");
        contract.Validate();return contract;
    }
    public static PlatformContract Embedded()
    {
        using var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Platform.behavior-matrix.json")??throw new InvalidDataException("Missing embedded matrix.");
        using var reader=new StreamReader(stream);return Parse(reader.ReadToEnd());
    }
    public void Validate()
    {
        if(SchemaVersion!=1||Rows.IsDefaultOrEmpty||FallbackSchemes.IsDefault)throw new InvalidDataException("Invalid platform contract version or arrays.");
        string[] ids=typeof(CapabilityId).GetFields(BindingFlags.Public|BindingFlags.Static).Select(f=>(string)f.GetRawConstantValue()!).ToArray();
        if(Rows.GroupBy(r=>(r.Id,r.Tier)).Any(g=>g.Count()!=1)||FallbackSchemes.GroupBy(s=>s.Id).Any(g=>g.Count()!=1))throw new InvalidDataException("Duplicate matrix row or fallback.");
        if(!ids.ToHashSet(StringComparer.Ordinal).SetEquals(Rows.Select(r=>r.Id)))throw new InvalidDataException("CapabilityId constants differ from matrix IDs.");
        foreach(string id in ids)foreach(var tier in Enum.GetValues<PlatformTier>())if(!Rows.Any(r=>r.Id==id&&r.Tier==tier))throw new InvalidDataException("Incomplete capability/tier matrix.");
        foreach(var scheme in FallbackSchemes)
            if(string.IsNullOrWhiteSpace(scheme.Id)||string.IsNullOrWhiteSpace(scheme.Source)||scheme.Capabilities.IsDefaultOrEmpty||scheme.Capabilities.Any(id=>!ids.Contains(id,StringComparer.Ordinal)))throw new InvalidDataException("Invalid fallback registration.");
        foreach(var row in Rows)
        {
            if(!Enum.IsDefined(row.Kind)||!Enum.IsDefined(row.Tier)||!Enum.IsDefined(row.State)||!Enum.IsDefined(row.Confidence)||string.IsNullOrWhiteSpace(row.Source)||row.ReviewBy==default)throw new InvalidDataException("Invalid matrix metadata.");
            if(row.State==CapabilityState.Stub&&string.IsNullOrWhiteSpace(row.Reason))throw new InvalidDataException("Stub requires reason.");
            if(row.Confidence==CapabilityConfidence.Assumed&&(row.State!=CapabilityState.Unimplemented||row.Fallback is not null))throw new InvalidDataException("Assumed requires unimplemented and null fallback.");
            if(row.State==CapabilityState.Verified&&row.Confidence!=CapabilityConfidence.Verified||row.Confidence==CapabilityConfidence.Verified&&row.State!=CapabilityState.Verified)throw new InvalidDataException("Verified state and confidence must agree.");
            if(row.Confidence==CapabilityConfidence.Sampled&&(row.State!=CapabilityState.Sampled||row.Tier!=PlatformTier.B||
                row.Evidence is not {Available:not null,Source:CapabilitySnapshotValidation.Source,Confidence:"sampled",CollectedAt:not null,Fingerprint:not null}||
                row.Evidence.Id!=row.Id||row.Evidence.Fingerprint.Length!=64))throw new InvalidDataException("Sampled matrix row requires explicit Tier B observation provenance.");
            if(row.Fallback is not null&&!FallbackSchemes.Any(s=>s.Id==row.Fallback&&s.Capabilities.Contains(row.Id,StringComparer.Ordinal)))throw new InvalidDataException("Unregistered fallback.");
        }
    }
    public void ValidateDebt(string json,DateOnly today)
    {
        using var document=JsonDocument.Parse(json);var root=document.RootElement;
        if(root.GetProperty("schema_version").GetInt32()!=1)throw new InvalidDataException("Invalid debt schema version.");
        var keys=new HashSet<string>(StringComparer.Ordinal);
        foreach(var entry in root.GetProperty("entries").EnumerateArray())
        {
            foreach(string field in new[]{"capability","tier","owner","ticket","reason","review_by","on_missing","acked_by"})
                if(!entry.TryGetProperty(field,out var value)||value.ValueKind!=JsonValueKind.String||string.IsNullOrWhiteSpace(value.GetString()))throw new InvalidDataException("Missing debt field: "+field);
            string id=entry.GetProperty("capability").GetString()!,tier=entry.GetProperty("tier").GetString()!,scheme=entry.GetProperty("on_missing").GetString()!;
            if(!keys.Add(id+"/"+tier)||!Rows.Any(r=>r.Id==id&&r.Tier.ToString()==tier)||!FallbackSchemes.Any(s=>s.Id==scheme&&s.Capabilities.Contains(id,StringComparer.Ordinal)))throw new InvalidDataException("Unregistered or duplicate debt coordinate/fallback.");
            if(!DateOnly.TryParseExact(entry.GetProperty("review_by").GetString(),"yyyy-MM-dd",out var review)||review<today)throw new InvalidDataException("Debt review expired or invalid.");
        }
    }
    public static string EmbeddedText(string name)
    {
        using var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Platform."+name)??throw new InvalidDataException("Missing embedded "+name);
        using var reader=new StreamReader(stream);return reader.ReadToEnd();
    }
}
