using System.IO;
using System.Text.Json;

namespace MagicCommunity.Platform;

public static class PlatformProbeCommand
{
    public static int Run(string root,string[] args)
    {
        string? output=null;
        foreach(string flag in new[]{"--report","--output"})
        {int index=Array.IndexOf(args,flag);if(index>=0&&index+1<args.Length){output=Path.GetFullPath(args[index+1]);break;}}
        output??=Path.Combine(root,args.Contains("--platform-probe-test")?"artifacts/platform-probe-test/report.json":"capabilities.json");
        try
        {
            bool test=args.Contains("--platform-probe-test");
            object result=test?PlatformProbeTests.Run(root):PlatformCapabilityCollector.Collect(root);
            StateStore.AtomicWrite(output,JsonSerializer.Serialize(result,result.GetType(),test?StateStore.Json:PlatformContract.Json),null);
            return 0;
        }
        catch(Exception error)
        {
            // Never replace a valid capability snapshot with a failed probe or adopt stale evidence.
            string failure=args.Contains("--platform-probe-test")?output:output+".failure.json";
            StateStore.AtomicWrite(failure,JsonSerializer.Serialize(new{allPass=false,error=error.ToString()},StateStore.Json),null);
            return 1;
        }
    }
}
