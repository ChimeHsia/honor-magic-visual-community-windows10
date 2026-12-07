using System.Collections.Immutable;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using MagicCommunity.Platform.Effects;
using Microsoft.Win32;

namespace MagicCommunity.Platform;

internal sealed record DwmAttributeObservation(int Attribute,int Value,string Outcome,int HResult,string HResultHex,string Note);
internal sealed record InstalledRuntime(string Hive,string RegistryView,string RegistryKey,string Version,string Location,
    string Architecture,string ArchitectureSource,bool ExecutableExists);
internal sealed record HostCandidate(string Source,string InstallDirectory,string Executable,bool ExecutableExists,string Architecture);

// All managed callback work stays inside this boundary. A disappearing HWND is expected.
internal sealed class TopologyCallbackState
{
    private readonly HashSet<nint> skipped=[];
    internal int SkippedWindows=>skipped.Count;
    internal string? CallbackError {get;private set;}
    internal void Skip(nint hwnd)=>skipped.Add(hwnd);
    internal bool Invoke(nint hwnd,Func<bool> action)
    {
        try{return action();}
        catch(Exception error)
        {
            Skip(hwnd);CallbackError??=$"HWND 0x{hwnd:X}: {error.GetType().Name}: {error.Message}";
            return true;
        }
    }
}

internal static class PlatformCapabilityCollector
{
    internal static long CollectionCount;
    internal static long IdentityCount;
    internal static (OsIdentity Os,WindowEffectSystemFingerprint Fingerprint) Identity()
    {
        Interlocked.Increment(ref IdentityCount);
        var (os,fingerprint)=WindowEffectProbeIdentity.Capture();
        return (new(os.Build,os.Ubr,fingerprint.Architecture),fingerprint);
    }
    internal static PlatformCapabilitySnapshot Collect(string root)
    {
        Interlocked.Increment(ref CollectionCount);
        var (os,fingerprint)=Identity();
        if(os.Build<17763||os.Build>=22000)throw new InvalidOperationException("This collector records Tier B single-host evidence only.");
        var at=DateTimeOffset.UtcNow;
        CapabilityObservation Observation(string id,bool? available,string scope,object details)=>new(id,available,
            available.HasValue?"sampled":"unimplemented",CapabilitySnapshotValidation.Source,available.HasValue?"sampled":"experimental",at,fingerprint.Id,scope,
            JsonSerializer.SerializeToElement(details,PlatformContract.Json));
        DwmAttributeObservation backdrop,dark20,dark19;
        using(var window=new OffscreenWindow())
        {
            backdrop=Attribute(window.Handle,38,2);
            dark20=Attribute(window.Handle,20,1);
            dark19=Attribute(window.Handle,19,1);
        }
        bool? Accepted(DwmAttributeObservation result)=>result.Outcome=="Applied"?true:result.Outcome=="Rejected"?false:null;
        var runtimes=ReadWebView2();
        var hosts=ReadHosts(root);
        var topology=ReadTopology();
        var observations=ImmutableArray.Create(
            Observation(CapabilityId.DwmBackdropAccepted,Accepted(backdrop),"Owned invisible HWND; raw DWM HRESULT, not pixels or Win10 fleet compatibility.",new{attributes=new[]{backdrop}}),
            Observation(CapabilityId.DwmDarkTitlebarAttr,Accepted(dark20),"Availability refers to attribute 20 used by current callers; attribute 19 recorded separately. API acceptance only.",new{attributes=new[]{dark20,dark19},currentCallerAttribute=20}),
            Observation(CapabilityId.TaskbarGuardHideRestoreRoundtrip,null,"Topology only. Hide/restore deliberately not executed; no behavioral evidence.",new{observed="window_classes_only",hideRestoreAttempted=false,topology.Layering,topology.RootCount}),
            Observation(CapabilityId.TrayCaptureSeesIcons,null,"Window classes only; no hooks, messages, icon reads or capture validation.",new{observed="window_classes_only",iconCaptureAttempted=false,topology.HandleCount,topology.MaxDepth}),
            Observation(CapabilityId.Webview2Available,runtimes.Any(r=>r.ExecutableExists&&Version.TryParse(r.Version,out var version)&&version.Major>0),"Registered installation and read-only PE architecture; no runtime process started or initialized.",new{runtimes,processStarted=false}),
            Observation(CapabilityId.SeelenHostStarts,null,"未启动验证; executable/dependency presence only, not host startup evidence.",new{candidates=hosts,webview2Versions=runtimes.Select(r=>r.Version).ToArray(),startupAttempted=false,
                searchedLocations=new[]{"root/runtime/desktop/install-state.json","root/runtime/desktop/host.current.json","HKLM/HKCU Uninstall (32/64-bit views)","HKCU AppModel Repository Packages (Seelen name)"},
                absenceScope="No claim about unregistered installations or other user profiles."}));
        return new(1,os,fingerprint,fingerprint.Id,at,observations,topology,
            "Read-only machine observation; only an owned hidden HWND is mutated and destroyed. No desktop/taskbar changes, Seelen launch or verified promotion.");
    }
    private static DwmAttributeObservation Attribute(nint hwnd,int attribute,int value)
    {
        // Reuse the raw primitive, deliberately bypassing the Win11 availability guard to observe rejection.
        var result=EffectNative.SetDwm(hwnd,attribute,value,"Read-only capability probe on owned invisible HWND");
        return new(attribute,value,result.Outcome.ToString(),result.HResult,$"0x{result.HResult:X8}",result.Note);
    }
    private static ImmutableArray<InstalledRuntime> ReadWebView2()
    {
        var rows=ImmutableArray.CreateBuilder<InstalledRuntime>();
        foreach(var hive in new[]{RegistryHive.LocalMachine,RegistryHive.CurrentUser})
        foreach(var view in new[]{RegistryView.Registry64,RegistryView.Registry32})
        {
            using var registry=RegistryKey.OpenBaseKey(hive,view);
            using var clients=registry.OpenSubKey(@"SOFTWARE\Microsoft\EdgeUpdate\Clients");
            if(clients is null)continue;
            foreach(string id in clients.GetSubKeyNames().Order(StringComparer.Ordinal))
            {
                using var client=clients.OpenSubKey(id);if(client is null)continue;
                if(!(client.GetValue("name")?.ToString()??"").Contains("WebView2",StringComparison.OrdinalIgnoreCase))continue;
                string version=client.GetValue("pv")?.ToString()??"",location=client.GetValue("location")?.ToString()??"";
                string executable=Path.IsPathRooted(location)&&Version.TryParse(version,out _)?Path.Combine(location,version,"msedgewebview2.exe"):"";
                bool exists=executable.Length>0&&File.Exists(executable);
                rows.Add(new(hive.ToString(),view.ToString(),clients.Name+"\\"+id,version,location,
                    exists?ReadArchitecture(executable):"unknown","PE machine header; registry view is not runtime architecture",exists));
            }
        }
        return rows.ToImmutable();
    }
    private static ImmutableArray<HostCandidate> ReadHosts(string root)
    {
        var candidates=new SortedDictionary<string,HostCandidate>(StringComparer.OrdinalIgnoreCase);
        void Add(string source,string? directory,string? executable=null)
        {
            if(string.IsNullOrWhiteSpace(directory)||!Path.IsPathRooted(directory))return;
            executable??=Path.Combine(directory,"seelen-ui.exe");bool exists=File.Exists(executable);
            candidates[executable]=new(source,directory,executable,exists,exists?ReadArchitecture(executable):"unknown");
        }
        foreach(var (file,field,isExecutable) in new[]{("install-state.json","installLocation",false),("host.current.json","executable",true)})
        {
            string path=Path.Combine(root,"runtime/desktop",file);if(!File.Exists(path))continue;
            using var document=JsonDocument.Parse(File.ReadAllBytes(path));
            if(document.RootElement.TryGetProperty(field,out var value)&&value.ValueKind==JsonValueKind.String)
            {string? target=value.GetString();Add(path,isExecutable?Path.GetDirectoryName(target):target,isExecutable?target:null);}
        }
        foreach(var hive in new[]{RegistryHive.LocalMachine,RegistryHive.CurrentUser})
        foreach(var view in new[]{RegistryView.Registry64,RegistryView.Registry32})
        {
            using var registry=RegistryKey.OpenBaseKey(hive,view);
            using var uninstall=registry.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
            if(uninstall is null)continue;
            foreach(string id in uninstall.GetSubKeyNames().Order(StringComparer.Ordinal))
            {
                using var entry=uninstall.OpenSubKey(id);if(entry is null)continue;
                if((entry.GetValue("DisplayName")?.ToString()??"").Contains("Seelen",StringComparison.OrdinalIgnoreCase))
                    Add(entry.Name,entry.GetValue("InstallLocation")?.ToString());
            }
        }
        using(var registry=Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages"))
        {
            if(registry is not null)foreach(string name in registry.GetSubKeyNames().Where(n=>n.Contains("Seelen",StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal))
            {using var package=registry.OpenSubKey(name);Add(package?.Name??name,package?.GetValue("PackageRootFolder")?.ToString());}
        }
        return candidates.Values.ToImmutableArray();
    }
    private static string ReadArchitecture(string path)
    {
        using var stream=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        using var reader=new BinaryReader(stream);
        if(stream.Length<64||reader.ReadUInt16()!=0x5a4d)return "unknown";
        stream.Position=0x3c;uint pe=reader.ReadUInt32();if(pe>stream.Length-6)return "unknown";
        stream.Position=pe;if(reader.ReadUInt32()!=0x4550)return "unknown";
        return reader.ReadUInt16() switch{0x8664=>"x64",0x14c=>"x86",0xaa64=>"arm64",_=>"unknown"};
    }
    private static TaskbarTopology ReadTopology()
    {
        var nodes=new Dictionary<nint,(nint Parent,string Class)>();
        var roots=new List<nint>();bool truncated=false;var callbacks=new TopologyCallbackState();
        EnumProc top=(hwnd,_)=>callbacks.Invoke(hwnd,()=>{
            string? name=TryClassName(hwnd);
            if(name is null){callbacks.Skip(hwnd);return true;}
            if(name is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
            {if(nodes.TryAdd(hwnd,(0,name)))roots.Add(hwnd);}
            return true;
        });
        bool enumerated;int? enumerationError;
        try{enumerated=EnumWindows(top,0);enumerationError=enumerated?null:Marshal.GetLastPInvokeError();}
        finally{GC.KeepAlive(top);}
        string currentDesktop=DesktopName(GetThreadDesktop(GetCurrentThreadId())),enumerationDesktop=currentDesktop;
        int? currentDesktopError=enumerationError,inputDesktopError=null;
        string status=enumerated?"enumerated":"not_observed_EnumWindows_failed";
        nint inputDesktop=0;
        try
        {
            if(roots.Count==0)
            {
                // The execution thread may live on an isolated desktop in the same session.
                // Open only READOBJECTS|ENUMERATE access; never SwitchDesktop/SetThreadDesktop.
                inputDesktop=OpenInputDesktop(0,false,0x0041);
                inputDesktopError=inputDesktop==0?Marshal.GetLastPInvokeError():null;
                if(inputDesktop!=0)
                {
                    enumerationDesktop=DesktopName(inputDesktop);
                    try{enumerated=EnumDesktopWindows(inputDesktop,top,0);enumerationError=enumerated?null:Marshal.GetLastPInvokeError();}
                    finally{GC.KeepAlive(top);}
                    status=enumerated?"enumerated_input_desktop":"not_observed_EnumDesktopWindows_failed";
                }
            }
            foreach(nint root in roots)
            {
                EnumProc child=(hwnd,_)=>callbacks.Invoke(hwnd,()=>{
                    if(nodes.Count>=10000){truncated=true;return false;}
                    string? name=TryClassName(hwnd);nint parent=GetParent(hwnd);
                    if(name is null||parent==0){callbacks.Skip(hwnd);return true;}
                    nodes[hwnd]=(parent,name);return true;
                });
                // EnumChildWindows may return zero even after a successful empty enumeration.
                try{EnumChildWindows(root,child,0);}
                finally{GC.KeepAlive(child);}
            }
            var rows=ImmutableArray.CreateBuilder<TopologyWindow>();
            foreach(var pair in nodes.OrderBy(n=>n.Key))
            {
                int depth=0;nint parent=pair.Value.Parent;var seen=new HashSet<nint>{pair.Key};
                while(parent!=0&&nodes.TryGetValue(parent,out var ancestor)&&seen.Add(parent)){depth++;parent=ancestor.Parent;}
                rows.Add(new($"0x{pair.Key:X}",pair.Value.Parent==0?null:$"0x{pair.Value.Parent:X}",pair.Value.Class,depth));
            }
            string[] relevant={"Shell_TrayWnd","Shell_SecondaryTrayWnd","TrayNotifyWnd","SysPager","ToolbarWindow32"};
            var counts=relevant.ToImmutableDictionary(name=>name,name=>rows.Count(r=>r.ClassName==name),StringComparer.Ordinal);
            int max=rows.Where(r=>relevant.Contains(r.ClassName,StringComparer.Ordinal)).Select(r=>r.Depth).DefaultIfEmpty(0).Max();
            return new(roots.Count==0?"not_observed":roots.Count==1?"single_layer":"multi_layer",
                "single_layer means one top-level shell taskbar root; multi_layer means multiple roots. Descendant nesting is reported separately as max_depth, not taskbar layer count. No hide/restore or icon/capture proof.",
                roots.Count,rows.Count,max,counts,rows.ToImmutable(),truncated,status,enumerationError,
                callbacks.SkippedWindows,callbacks.CallbackError,currentDesktop,enumerationDesktop,currentDesktopError,inputDesktopError);
        }
        finally{if(inputDesktop!=0)CloseDesktop(inputDesktop);}
    }
    private static string? TryClassName(nint hwnd)
    {
        var buffer=new StringBuilder(256);
        return GetClassNameW(hwnd,buffer,buffer.Capacity)==0?null:buffer.ToString();
    }
    private static string DesktopName(nint desktop)
    {
        var buffer=new StringBuilder(256);
        return GetUserObjectInformationW(desktop,2,buffer,(uint)buffer.Capacity*2,out _)?buffer.ToString():"unknown";
    }
    private sealed class OffscreenWindow : IDisposable
    {
        internal nint Handle {get;}
        internal OffscreenWindow()
        {
            Handle=CreateWindowExW(0x08000080,"STATIC","Magic.ReadOnlyPlatformProbe",0x00cf0000,-32000,-32000,240,180,0,0,0,0);
            if(Handle==0)throw new Win32Exception(Marshal.GetLastPInvokeError(),"Owned invisible probe HWND creation failed.");
        }
        public void Dispose(){if(!DestroyWindow(Handle))throw new Win32Exception(Marshal.GetLastPInvokeError(),"Probe HWND cleanup failed.");}
    }
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    [return:MarshalAs(UnmanagedType.Bool)]private delegate bool EnumProc(nint hwnd,nint state);
    [DllImport("user32.dll",ExactSpelling=true,CharSet=CharSet.Unicode,SetLastError=true)]private static extern nint CreateWindowExW(uint exStyle,string className,string title,uint style,int x,int y,int width,int height,nint parent,nint menu,nint instance,nint parameter);
    [DllImport("user32.dll",ExactSpelling=true,SetLastError=true)][return:MarshalAs(UnmanagedType.Bool)]private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll",ExactSpelling=true,SetLastError=true)][return:MarshalAs(UnmanagedType.Bool)]private static extern bool EnumWindows(EnumProc callback,nint state);
    [DllImport("user32.dll",ExactSpelling=true)][return:MarshalAs(UnmanagedType.Bool)]private static extern bool EnumChildWindows(nint parent,EnumProc callback,nint state);
    [DllImport("user32.dll",ExactSpelling=true)]private static extern nint GetParent(nint hwnd);
    [DllImport("user32.dll",ExactSpelling=true,SetLastError=true)]private static extern nint OpenInputDesktop(uint flags,[MarshalAs(UnmanagedType.Bool)]bool inherit,uint access);
    [DllImport("user32.dll",ExactSpelling=true,SetLastError=true)][return:MarshalAs(UnmanagedType.Bool)]private static extern bool EnumDesktopWindows(nint desktop,EnumProc callback,nint state);
    [DllImport("user32.dll",ExactSpelling=true)][return:MarshalAs(UnmanagedType.Bool)]private static extern bool CloseDesktop(nint desktop);
    [DllImport("user32.dll",ExactSpelling=true)]private static extern nint GetThreadDesktop(uint thread);
    [DllImport("kernel32.dll",ExactSpelling=true)]private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll",ExactSpelling=true,CharSet=CharSet.Unicode,SetLastError=true)][return:MarshalAs(UnmanagedType.Bool)]private static extern bool GetUserObjectInformationW(nint handle,int index,StringBuilder text,uint length,out uint needed);
    [DllImport("user32.dll",ExactSpelling=true,CharSet=CharSet.Unicode,SetLastError=true)]private static extern int GetClassNameW(nint hwnd,StringBuilder text,int count);
}
