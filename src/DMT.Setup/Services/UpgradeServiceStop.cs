using System.Diagnostics;
using System.IO;
using System.ServiceProcess;
using Microsoft.Win32;

namespace DMT.Setup.Services;

public static partial class LocalServiceDeployment
{
    private static Dictionary<string,string> CaptureStartModes(IEnumerable<string> names)
    {
        var result=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(var name in names)
        {
            using var service=new ServiceController(name);
            using var key=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\"+name);
            result[name]=service.StartType switch
            {
                ServiceStartMode.Automatic => Convert.ToInt32(key?.GetValue("DelayedAutoStart",0))==1?"delayed-auto":"auto",
                ServiceStartMode.Manual => "demand",
                ServiceStartMode.Disabled => "disabled",
                _ => throw new IOException("unsupported_owned_service_start_type:"+name)
            };
        }
        return result;
    }
    private static Task SetStartModeAsync(string name,string mode,CancellationToken token) =>
        ScAsync(["config",name,"start=",mode],token);

    private static async Task RestoreStartModesAsync(IReadOnlyDictionary<string,string> modes,bool allowStart,CancellationToken token)
    {
        foreach(var (name,mode) in modes)
            await SetStartModeAsync(name,allowStart && mode=="disabled"?"demand":mode,token);
    }

    public static async Task WaitForFilesReleasedAsync(IEnumerable<string> files,CancellationToken token,TimeSpan? timeout=null)
    {
        var until=Stopwatch.StartNew();var targets=files.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        while(true)
        {
            token.ThrowIfCancellationRequested();
            string? blocked=null;Exception? failure=null;
            foreach(var file in targets)
            {
                if(!File.Exists(file))continue;
                try { using var probe=new FileStream(file,FileMode.Open,FileAccess.ReadWrite,FileShare.None); }
                catch(Exception error) when(error is IOException or UnauthorizedAccessException){blocked=file;failure=error;break;}
            }
            if(blocked==null)return;
            if(until.Elapsed>=(timeout??TimeSpan.FromSeconds(20)))throw new IOException("owned_file_still_in_use:"+blocked,failure);
            await Task.Delay(250,token);
        }
    }
}
