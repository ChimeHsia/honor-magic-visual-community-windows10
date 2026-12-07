using System.Collections.Immutable;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using MagicCommunity.Platform.Effects;

namespace MagicCommunity.Platform;

internal static class PlatformProbeTests
{
    internal static PlatformCapabilitySnapshot SyntheticSnapshot(OsIdentity os,PlatformContract contract,DateTimeOffset at)
    {
        var identity=new WindowEffectOsIdentity(os.Build,os.Ubr,"synthetic fixture");
        var fingerprint=new WindowEffectSystemFingerprint(new string('a',64),identity,os.Architecture,"fixture","fixture","unknown","unknown");
        var rows=contract.Rows.Where(r=>r.Tier==PlatformTier.B).Select(r=>new CapabilityObservation(r.Id,
            r.Kind==CapabilityKind.Cosmetic||r.Id==CapabilityId.Webview2Available?true:null,
            r.Kind==CapabilityKind.Cosmetic||r.Id==CapabilityId.Webview2Available?"sampled":"unimplemented",CapabilitySnapshotValidation.Source,
            r.Kind==CapabilityKind.Cosmetic||r.Id==CapabilityId.Webview2Available?"sampled":"experimental",at,fingerprint.Id,"Synthetic only",JsonSerializer.SerializeToElement(new{}))).ToImmutableArray();
        return new(1,os,fingerprint,fingerprint.Id,at,rows,new("not_observed","fixture",0,0,0,ImmutableDictionary<string,int>.Empty,[],false),"synthetic fixture only");
    }
    internal static object Run(string root)
    {
        var checks=new List<object>();
        void Expect(bool condition,string reason){if(!condition)throw new InvalidDataException(reason);}
        void Check(string name,Action action){action();checks.Add(new{name,pass=true});}
        Check("callback-exception-is-recorded-and-enumeration-continues",()=>{
            var state=new TopologyCallbackState();bool visited=false;
            Expect(state.Invoke(1,()=>{state.Skip(1);return true;}),"Disappearing HWND stopped enumeration");
            Expect(state.Invoke(2,()=>throw new InvalidOperationException("injected callback failure")),"Callback exception escaped");
            Expect(state.Invoke(3,()=>{visited=true;return true;})&&visited,"Later window was not visited");
            Expect(state.SkippedWindows==2&&state.CallbackError?.Contains("injected callback failure")==true,"Callback diagnostics missing");
        });
        var contract=PlatformContract.Embedded();var now=DateTimeOffset.UtcNow;
        var first=PlatformCapabilityCollector.Collect(root);var second=PlatformCapabilityCollector.Collect(root);
        string Json(PlatformCapabilitySnapshot snapshot)=>JsonSerializer.Serialize(snapshot,PlatformContract.Json);
        // Timestamps, opaque HWND values and external window counts may vary. Shape is deterministic.
        string Shape(JsonElement element)=>element.ValueKind switch{
            JsonValueKind.Object=>"{"+string.Join(",",element.EnumerateObject().Select(p=>p.Name+":"+Shape(p.Value)).Order(StringComparer.Ordinal))+"}",
            JsonValueKind.Array=>"["+string.Join(",",element.EnumerateArray().Select(Shape).Distinct().Order(StringComparer.Ordinal))+"]",
            _=>element.ValueKind.ToString()};
        Check("two-real-collections-have-identical-schema-and-capability-order",()=>{
            Expect(first.Fingerprint==second.Fingerprint&&first.OsIdentity==second.OsIdentity,"Identity changed during sampling");
            Expect(first.Capabilities.Select(r=>r.Id).SequenceEqual(second.Capabilities.Select(r=>r.Id)),"Capability order changed");
            Expect(Shape(JsonSerializer.SerializeToElement(first,PlatformContract.Json))==Shape(JsonSerializer.SerializeToElement(second,PlatformContract.Json)),"Snapshot structure changed");
            _=CapabilitySnapshotValidation.Read(Json(first),first.OsIdentity,first.Fingerprint,contract,DateTimeOffset.UtcNow);
            _=CapabilitySnapshotValidation.Read(Json(second),second.OsIdentity,second.Fingerprint,contract,DateTimeOffset.UtcNow);
        });
        Check("snapshot-and-matrix-use-one-authoritative-fingerprint",()=>{
            using var snapshot=JsonDocument.Parse(Json(first));
            Expect(!snapshot.RootElement.GetProperty("os_identity").TryGetProperty("fingerprint",out _),"Second OS fingerprint was emitted");
            Expect(first.Fingerprint==first.SystemFingerprint.Id&&first.Capabilities.All(row=>row.Fingerprint==first.SystemFingerprint.Id),"Snapshot references differ from authority");
            using var recorded=JsonDocument.Parse(File.ReadAllText(Path.Combine(root,"capabilities.json")));
            string? authority=recorded.RootElement.GetProperty("system_fingerprint").GetProperty("id").GetString();
            Expect(contract.Rows.Where(row=>row.Evidence is not null).All(row=>row.Evidence!.Fingerprint==authority),"Matrix evidence differs from recorded authority");
        });
        Check("raw-DWM-attributes-preserve-HRESULT-and-never-claim-pixels",()=>{
            foreach(var row in first.Capabilities.Where(r=>r.Id is CapabilityId.DwmBackdropAccepted or CapabilityId.DwmDarkTitlebarAttr))
            foreach(var value in row.Details.GetProperty("attributes").EnumerateArray())
            {
                int hr=value.GetProperty("h_result").GetInt32();string outcome=value.GetProperty("outcome").GetString()!;
                Expect(value.GetProperty("h_result_hex").GetString()==$"0x{hr:X8}","HRESULT hex mismatch");
                Expect(outcome is "Applied" or "Rejected"||row.Available is null,"Failed primitive became behavioral evidence");
                if(outcome=="Applied")Expect(hr>=0,"Accepted negative HRESULT");
                if(outcome=="Rejected")Expect(hr<0,"Lost rejection HRESULT");
            }
            var dark=first.Capabilities.Single(r=>r.Id==CapabilityId.DwmDarkTitlebarAttr);
            Expect(dark.Details.GetProperty("attributes").EnumerateArray().Select(a=>a.GetProperty("attribute").GetInt32()).SequenceEqual(new[]{20,19}),"Dark titlebar ABI not sampled both ways");
        });
        Check("topology-and-host-presence-are-not-behavior-evidence",()=>{
            foreach(string id in new[]{CapabilityId.TaskbarGuardHideRestoreRoundtrip,CapabilityId.TrayCaptureSeesIcons,CapabilityId.SeelenHostStarts})
                Expect(first.Capabilities.Single(r=>r.Id==id) is {Available:null,State:"unimplemented",Confidence:"experimental"},"Read-only observation certified unexecuted behavior");
            Expect(!first.Topology.Truncated,"Topology exceeds bound; no complete topology assertion possible");
            Expect(first.Topology.HandleCount==first.Topology.Windows.Length,"Topology handle count differs");
            Expect(first.Topology.Windows.All(n=>n.Parent is null||first.Topology.Windows.Any(p=>p.Handle==n.Parent)),"Lost parent hierarchy");
        });
        var fixture=SyntheticSnapshot(first.OsIdentity,contract,now);
        void Reject(PlatformCapabilitySnapshot input,string expectedFingerprint,DateTimeOffset time)
        {
            long collector=Interlocked.Read(ref PlatformCapabilityCollector.CollectionCount),identity=Interlocked.Read(ref PlatformCapabilityCollector.IdentityCount),dwm=Interlocked.Read(ref EffectNative.DwmSetCallCount);
            bool rejected=false;try{_=PlatformProbe.ReadEvidence(Json(input),input.OsIdentity,contract,expectedFingerprint,time);}catch(InvalidDataException){rejected=true;}
            Expect(rejected,"Invalid snapshot accepted");
            Expect(collector==Interlocked.Read(ref PlatformCapabilityCollector.CollectionCount)&&identity==Interlocked.Read(ref PlatformCapabilityCollector.IdentityCount)&&dwm==Interlocked.Read(ref EffectNative.DwmSetCallCount),"Rejected evidence called OS/collector");
        }
        Check("fingerprint-mismatch-rejected-without-OS",()=>Reject(fixture,"different-fingerprint",now));
        Check("conflicting-os-and-system-fingerprints-rejected-without-OS",()=>{
            var node=JsonNode.Parse(Json(fixture))!;
            node["os_identity"]!["fingerprint"]=new string('b',64);
            long before=Interlocked.Read(ref PlatformCapabilityCollector.CollectionCount),identity=Interlocked.Read(ref PlatformCapabilityCollector.IdentityCount),dwm=Interlocked.Read(ref EffectNative.DwmSetCallCount);
            string? error=null;try{_=PlatformProbe.ReadEvidence(node.ToJsonString(),fixture.OsIdentity,contract,fixture.Fingerprint,now);}catch(InvalidDataException rejected){error=rejected.Message;}
            Expect(error?.Contains("fingerprint")==true,"Conflicting fingerprint did not produce a clear error");
            Expect(before==Interlocked.Read(ref PlatformCapabilityCollector.CollectionCount)&&identity==Interlocked.Read(ref PlatformCapabilityCollector.IdentityCount)&&dwm==Interlocked.Read(ref EffectNative.DwmSetCallCount),"Fingerprint rejection called OS");
        });
        Check("expired-over-30-days-rejected-without-OS",()=>Reject(fixture,fixture.Fingerprint,now.AddDays(30).AddTicks(1)));
        Check("future-date-rejected-without-OS",()=>Reject(fixture,fixture.Fingerprint,now.AddMinutes(-6)));
        Check("missing-timestamp-rejected-without-OS",()=>Reject(fixture with{CollectedAt=default},fixture.Fingerprint,now));
        Check("observation-provenance-rejected-without-OS",()=>Reject(fixture with{Capabilities=fixture.Capabilities.SetItem(0,fixture.Capabilities[0] with{Fingerprint="other"})},fixture.Fingerprint,now));
        Check("30-day-boundary-accepted-and-import-cannot-promote",()=>{
            var evidence=PlatformProbe.ReadEvidence(Json(fixture),fixture.OsIdentity,contract,fixture.Fingerprint,now.AddDays(30));
            Expect(evidence.Length==3&&evidence.All(e=>e.Confidence=="sampled"&&e.Source==CapabilitySnapshotValidation.Source),"Evidence provenance lost");
            var report=new CapabilityReport(fixture.OsIdentity,PlatformTier.B,contract.Rows.Where(r=>r.Tier==PlatformTier.B),contract.FallbackSchemes,evidence,evaluatedOn:DateOnly.FromDateTime(now.UtcDateTime));
            foreach(var row in report.Capabilities)Expect(PlatformDecision.Resolve(report,new(row.Id)) is not PlatformAction.Native,"Single sample selected Native");
        });
        Check("Local-imports-current-snapshot-without-running-probe",()=>{
            string path=Path.Combine(root,"artifacts/platform-probe-test",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(path);
            StateStore.AtomicWrite(Path.Combine(path,"capabilities.json"),Json(first),null);
            long before=Interlocked.Read(ref PlatformCapabilityCollector.CollectionCount);
            var imported=PlatformProbe.Local(path);
            Expect(imported.Evidence.Length==first.Capabilities.Count(r=>r.Available.HasValue),"Local lost observation evidence");
            Expect(before==Interlocked.Read(ref PlatformCapabilityCollector.CollectionCount),"Local automatically probed");
            var invalid=first with{Fingerprint="wrong-host"};StateStore.AtomicWrite(Path.Combine(path,"capabilities.json"),Json(invalid),null);
            bool failed=false;try{_=PlatformProbe.Local(path);}catch(InvalidDataException){failed=true;}
            Expect(failed&&before==Interlocked.Read(ref PlatformCapabilityCollector.CollectionCount),"Local silently regenerated invalid evidence");
        });
        return new{allPass=true,checks,system_fingerprint=first.SystemFingerprint,collected_at=first.CollectedAt,
            first,second,scope="Two real read-only collections; single host sampling, not Tier B compatibility certification."};
    }
}
