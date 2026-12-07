using System.Collections.Immutable;
using System.IO;
using System.Reflection;
using System.Text.Json;

namespace MagicCommunity.Platform;

internal static class PlatformDecisionTests
{
    internal static object Run(string root)
    {
        var checks=new List<object>();
        void Expect(bool value,string reason){if(!value)throw new InvalidDataException(reason);}
        void Check(string name,Action test){test();checks.Add(new{name,pass=true});}
        var today=new DateOnly(2026,12,7);
        var contract=PlatformContract.Parse(File.ReadAllText(Path.Combine(root,"platform/behavior-matrix.json")));
        var json=PlatformContract.Json;
        CapabilityReport Fixture(int build,PlatformTier tier,IEnumerable<CapabilityRow>? rows=null,IEnumerable<FallbackScheme>? schemes=null,
            IEnumerable<CapabilityEvidence>? evidence=null,IEnumerable<CapabilityOverride>? overrides=null,bool preview=false)=>
            new(new(build,0,"x64"),tier,rows??contract.Rows.Where(r=>r.Tier==tier),schemes??contract.FallbackSchemes,evidence,overrides,preview,today);
        CapabilityRow Row()=>contract.Rows.First(r=>r.Id==CapabilityId.DwmBackdropAccepted&&r.Tier==PlatformTier.B);
        string Serialize<T>(T value)=>JsonSerializer.Serialize(value,json);
        void Rejected(Action action,string reason){bool failed=false;try{action();}catch(Exception ex)when(ex is InvalidDataException or JsonException or ArgumentException or InvalidOperationException){failed=true;}Expect(failed,reason);}
        Check("embedded-contract-matches-repository",()=>Expect(Serialize(contract)==Serialize(PlatformContract.Embedded()),"Packaged matrix differs from repository"));
        Check("capability-constants-exact",()=>Expect(typeof(CapabilityId).GetFields(BindingFlags.Public|BindingFlags.Static).Select(f=>(string)f.GetRawConstantValue()!).ToHashSet(StringComparer.Ordinal).SetEquals(contract.Rows.Select(r=>r.Id)),"Capability constant mismatch"));
        Check("debt-schema-and-registered-schemes",()=>{
            string ledger=File.ReadAllText(Path.Combine(root,"platform/debt.json"));contract.ValidateDebt(ledger,today);
            Expect(ledger==PlatformContract.EmbeddedText("debt.json"),"Packaged debt differs");
            using var schema=JsonDocument.Parse(File.ReadAllText(Path.Combine(root,"platform/debt.schema.json")));
            var fields=schema.RootElement.GetProperty("properties").GetProperty("entries").GetProperty("items");
            Expect(fields.GetProperty("required").EnumerateArray().Select(v=>v.GetString()).ToHashSet().SetEquals(new[]{"capability","tier","owner","ticket","reason","review_by","on_missing","acked_by"}),"Missing debt schema fields");
            Expect(fields.GetProperty("properties").GetProperty("on_missing").GetProperty("enum").EnumerateArray().Select(v=>v.GetString()!).ToHashSet().SetEquals(contract.FallbackSchemes.Select(s=>s.Id)),"Debt schema registry drift");
            string Entry(string scheme,string ack,string date)=>Serialize(new{schema_version=1,entries=new[]{new{capability=CapabilityId.DwmBackdropAccepted,tier="B",owner="fixture",ticket="fixture-only",reason="synthetic validation",review_by=date,on_missing=scheme,acked_by=ack}}});
            contract.ValidateDebt(Entry("neutral-window","fixture","2027-03-07"),today);
            Rejected(()=>contract.ValidateDebt(Entry("unknown","fixture","2027-03-07"),today),"Unknown debt scheme accepted");
            Rejected(()=>contract.ValidateDebt(Entry("neutral-window","","2027-03-07"),today),"Unacknowledged debt accepted");
            Rejected(()=>contract.ValidateDebt(Entry("neutral-window","fixture","2020-01-01"),today),"Expired debt accepted");
        });
        foreach(var row in contract.Rows)
        {
            Check("matrix/"+row.Id+"/"+row.Tier,()=>{
                var report=Fixture(row.Tier==PlatformTier.A?22621:row.Tier==PlatformTier.B?17763:14393,row.Tier);
                var action=PlatformDecision.Resolve(report,new(row.Id));
                Expect(row.Confidence!=CapabilityConfidence.Verified?action is PlatformAction.Unsupported:action is not PlatformAction.Native,"Unobserved row entered default native path");
                var preview=Fixture(report.Os.Build,row.Tier,overrides:[new(row.Id,"fixture."+row.Id,today.AddDays(1))],preview:true);
                var opted=PlatformDecision.Resolve(preview,new(row.Id));
                if(row.Confidence==CapabilityConfidence.Assumed)Expect(opted is PlatformAction.Unsupported {Reason:"confidence_assumed"},"Assumed row escaped");
                else if(row.Confidence is CapabilityConfidence.Experimental or CapabilityConfidence.Sampled&&row.Kind==CapabilityKind.Cosmetic&&row.Fallback is not null)
                    Expect(opted is PlatformAction.ExperimentalOptIn {OnFailure:PlatformAction.Fallback},"Cosmetic row lacks safe opt-in");
                else Expect(opted is not PlatformAction.Native,"Unverified native path");
            });
        }
        foreach(int build in new[]{17763,18363,19045,22621})
        {
            Check("fixture-build/"+build,()=>{
                var tier=build==22621?PlatformTier.A:PlatformTier.B;
                var report=Fixture(build,tier,evidence:contract.Rows.Where(r=>r.Tier==tier).Select(r=>new CapabilityEvidence(r.Id,null,"fixture only; no OS evidence")));
                Expect(report.Capabilities.Length==6,"Missing fixture capabilities");
                foreach(var row in report.Capabilities)Expect(PlatformDecision.Resolve(report,new(row.Id)) is PlatformAction.Unsupported,"Build number alone granted capability");
                Expect(report.Os.Build==build&&report.Tier==tier,"Fixture identity mismatch");
            });
        }
        Check("unknown-capability-and-missing-tier-row",()=>{
            Expect(PlatformDecision.Resolve(Fixture(17763,PlatformTier.B),new("unknown")) is PlatformAction.Unsupported {Reason:"matrix_row_missing"},"Unknown capability passed");
            Expect(PlatformDecision.Resolve(Fixture(17763,PlatformTier.B,rows:[]),new(CapabilityId.DwmBackdropAccepted)) is PlatformAction.Unsupported {Reason:"matrix_row_missing"},"Missing row passed");
        });
        Check("unregistered-fallback-fails-before-use",()=>{
            var row=Row() with{Fallback="unknown"};
            Expect(PlatformDecision.Resolve(Fixture(17763,PlatformTier.B,rows:[row]),new(row.Id,true)) is PlatformAction.Unsupported {Reason:"fallback_unregistered"},"Unknown fallback passed");
        });
        Check("all-confidence-state-combinations-never-promote-assumed",()=>{
            foreach(var confidence in Enum.GetValues<CapabilityConfidence>())foreach(var state in Enum.GetValues<CapabilityState>())foreach(bool opt in new[]{false,true})
            {
                var row=Row() with{Confidence=confidence,State=state};
                var report=Fixture(17763,PlatformTier.B,rows:[row],evidence:[new(row.Id,true,"synthetic verified fixture")],preview:true);
                var action=PlatformDecision.Resolve(report,new(row.Id,opt));
                if(confidence==CapabilityConfidence.Assumed)Expect(action is PlatformAction.Unsupported,"Assumed entered any path");
                if(action is PlatformAction.Native)Expect(confidence==CapabilityConfidence.Verified&&state==CapabilityState.Verified,"Native requires verified confidence/state");
                if(confidence!=CapabilityConfidence.Verified)Expect(action is PlatformAction.Unsupported or PlatformAction.ExperimentalOptIn,"Nonverified got Native/Fallback");
            }
        });
        Check("verified-native-and-fallback-are-fixture-only",()=>{
            var row=Row() with{State=CapabilityState.Verified,Confidence=CapabilityConfidence.Verified};
            foreach(bool available in new[]{false,true}){
                var action=PlatformDecision.Resolve(Fixture(17763,PlatformTier.B,rows:[row],evidence:[new(row.Id,available,"synthetic only")]),new(row.Id));
                Expect(available?action is PlatformAction.Native:action is PlatformAction.Fallback {SchemeId:"neutral-window"},"Verified fixture resolution failed");
            }
        });
        Check("override-preview-expiry-and-safe-failure",()=>{
            var row=Row();var overrides=new[]{new CapabilityOverride(row.Id,"preview.material",today.AddDays(1))};
            var report=Fixture(18363,PlatformTier.B,overrides:overrides,preview:true);
            string before=Serialize(report);
            Expect(PlatformDecision.Resolve(report,new(row.Id)) is PlatformAction.ExperimentalOptIn {FlagId:"preview.material"},"Override not experimental");
            var completed=PlatformDecision.CompleteExperimental(report,new(row.Id),false);
            Expect(completed.Action is PlatformAction.Fallback {SchemeId:"neutral-window"},"Failure lost neutral surface");
            Expect(completed.Attempt is {Attempted:true,Result:"failed",FallbackUsed:"neutral-window",Build:18363},"Outcome not recorded");
            Expect(PlatformDecision.Resolve(completed.Report,new(row.Id)) is PlatformAction.Unsupported {Reason:"experimental_attempt_failed"},"Failed attempt retried silently");
            Expect(Serialize(report)==before,"Attempt mutated original snapshot");
            Expect(PlatformDecision.Resolve(Fixture(18363,PlatformTier.B,overrides:overrides),new(row.Id)) is PlatformAction.Unsupported,"Stable override enabled");
            Expect(PlatformDecision.Resolve(Fixture(18363,PlatformTier.B,overrides:[overrides[0] with{Expires=today.AddDays(-1)}],preview:true),new(row.Id)) is PlatformAction.Unsupported {Reason:"override_expired_or_invalid"},"Expired override enabled");
            var success=PlatformDecision.CompleteExperimental(report,new(row.Id),true);
            Expect(PlatformDecision.Resolve(success.Report,new(row.Id)) is PlatformAction.ExperimentalOptIn,"Successful experiment certified native");
        });
        Check("functional-opt-in-needs-certified-fallback",()=>{
            var row=contract.Rows.First(r=>r.Id==CapabilityId.TaskbarGuardHideRestoreRoundtrip&&r.Tier==PlatformTier.B);
            var report=Fixture(17763,PlatformTier.B,preview:true);
            Expect(PlatformDecision.Resolve(report,new(row.Id,true)) is PlatformAction.Unsupported {Reason:"safe_fallback_required"},"Unsafe functional escape");
            var scheme=new FallbackScheme("synthetic-certified",[row.Id],"fixture only",true);
            var safe=Fixture(17763,PlatformTier.B,rows:[row with{Fallback=scheme.Id}],schemes:[scheme],preview:true);
            Expect(PlatformDecision.Resolve(safe,new(row.Id,true)) is PlatformAction.ExperimentalOptIn,"Certified fixture fallback rejected");
            Expect(PlatformDecision.CompleteExperimental(safe,new(row.Id,true),false).Action is PlatformAction.Fallback,"Functional failure lost certified fixture fallback");
        });
        Check("identity-value-stability-and-unknown-bias",()=>{
            var os=new OsIdentity(17763,123,"X64");
            Expect(os==new OsIdentity(17763,123,"x64"),"Unstable identity normalization");
            Expect(new[]{new OsIdentity(18363,123,"x64"),new OsIdentity(17763,124,"x64"),new OsIdentity(17763,123,"arm64"),new OsIdentity(17763,123,"x64",false),new OsIdentity(17763,123,"x64",null,false)}.All(x=>x!=os),"Identity omitted OS/bias fields");
            Expect(os.ShellReplaced is null&&os.UnsignedModulesLoaded is null,"Unknown bias claimed clean");
            Expect(!JsonSerializer.SerializeToElement(os,json).TryGetProperty("fingerprint",out _),"A second identity hash was emitted");
        });
        Check("evidence-import-cannot-certify-and-rejects-other-os",()=>{
            var report=Fixture(19045,PlatformTier.B);
            var now=new DateTimeOffset(2026,12,7,0,0,0,TimeSpan.Zero);
            var snapshot=PlatformProbeTests.SyntheticSnapshot(report.Os,contract,now);
            string Evidence(string fingerprint)=>Serialize(snapshot with{Fingerprint=fingerprint});
            var evidence=PlatformProbe.ReadEvidence(Evidence(snapshot.Fingerprint),report.Os,contract,snapshot.Fingerprint,now);
            Expect(PlatformDecision.Resolve(Fixture(19045,PlatformTier.B,evidence:evidence),new(Row().Id)) is PlatformAction.Unsupported,"Imported evidence certified native");
            Rejected(()=>PlatformProbe.ReadEvidence(Evidence("different-os"),report.Os,contract,snapshot.Fingerprint,now),"Wrong fingerprint accepted");
        });
        Check("override-file-validation",()=>{
            string input=Serialize(new{caps=new{@override=new[]{new CapabilityOverride(Row().Id,"preview.material",today.AddDays(1))}}});
            Expect(PlatformProbe.ReadOverrides(input,true,contract,today).Length==1,"Preview input rejected");
            Rejected(()=>PlatformProbe.ReadOverrides(input,false,contract,today),"Stable input accepted");
            Rejected(()=>PlatformProbe.ReadOverrides(input,true,contract,today.AddDays(2)),"Expired input accepted");
        });
        Check("matrix-invalid-stub-and-assumed-rejected",()=>{
            Rejected(()=> (contract with{Rows=contract.Rows.SetItem(0,contract.Rows[0] with{State=CapabilityState.Stub,Reason=null})}).Validate(),"Unexplained stub accepted");
            Rejected(()=> (contract with{Rows=contract.Rows.SetItem(0,contract.Rows[0] with{Confidence=CapabilityConfidence.Assumed})}).Validate(),"Assumed implemented accepted");
        });
        Check("immutable-input-and-deterministic-resolution",()=>{
            var rows=contract.Rows.Where(r=>r.Tier==PlatformTier.B).ToList();
            var report=Fixture(19045,PlatformTier.B,rows:rows,preview:true);
            string before=Serialize(report);rows.Clear();
            string[] expected=report.Capabilities.Select(row=>Serialize(PlatformDecision.Resolve(report,new(row.Id,true)))).ToArray();
            for(int i=0;i<100;i++)Expect(report.Capabilities.Select(row=>Serialize(PlatformDecision.Resolve(report,new(row.Id,true)))).SequenceEqual(expected),"Nondeterministic decision");
            Expect(Serialize(report)==before,"Caller mutation or Resolve changed report");
        });
        Check("startup-identity-report-only-no-behavior-execution",()=>{
            string fixture=Path.Combine(root,"artifacts/platform-decision-test",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(fixture);
            var local=PlatformStartup.Initialize(fixture,false);
            Expect(local.Os.Build>0&&local.Os.Architecture.Length>0&&local.Evidence.IsEmpty&&local.Overrides.IsEmpty,"Unexpected local evidence or overrides");
            using var output=JsonDocument.Parse(File.ReadAllText(Path.Combine(fixture,"capability-report.json")));
            Expect(output.RootElement.GetProperty("attempts").GetArrayLength()==0,"Default startup attempted capabilities");
            Expect(Directory.GetFiles(fixture).Select(Path.GetFileName).SequenceEqual(new[]{"capability-report.json"}),"Startup changed other fixture state");
            File.WriteAllText(Path.Combine(fixture,"caps.override.json"),"invalid");
            Rejected(()=>PlatformStartup.Initialize(fixture,false),"Invalid platform input silently swallowed");
        });
        return new{allPass=true,scope="Contract/static fixtures only; zero OS behavioral evidence; no desktop changes",matrixRows=contract.Rows.Length,
            stateDistribution=contract.Rows.GroupBy(r=>r.State).ToDictionary(g=>g.Key.ToString(),g=>g.Count()),fixtureBuilds=new[]{17763,18363,19045,22621},checks};
    }
}
