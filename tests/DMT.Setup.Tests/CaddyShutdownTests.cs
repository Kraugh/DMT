using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using DMT.Setup.Services;
using DMT.Web;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

internal static class CaddyShutdownTests
{
    private sealed class Recorder : ILogger<CaddyService>
    {
        public int Critical;
        public IDisposable? BeginScope<TState>(TState state) where TState:notnull => null;
        public bool IsEnabled(LogLevel level)=>true;
        public void Log<TState>(LogLevel level,EventId id,TState state,Exception? error,Func<TState,Exception?,string> formatter)
        { if(level==LogLevel.Critical)Interlocked.Increment(ref Critical); }
    }
    public static async Task RunAsync(string caddy,string root,Action<bool,string> check)
    {
        var folder=Path.Combine(root,"caddy-shutdown");Directory.CreateDirectory(folder);
        var executable=Path.Combine(folder,"caddy.exe");File.Copy(Path.GetFullPath(caddy),executable);
        for(var attempt=0;attempt<3;attempt++)
        {
            var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();var port=((IPEndPoint)listener.LocalEndpoint).Port;listener.Stop();
            var config=Path.Combine(folder,"Caddyfile");File.WriteAllText(config,$"{{\n admin off\n}}\nhttp://127.0.0.1:{port} {{\n respond \"ready\"\n}}\n");
            var settings=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{
                ["Dmt:CaddyExecutable"]=executable,["Dmt:CaddyConfig"]=config,["Dmt:CaddyStorage"]=folder}).Build();
            var log=new Recorder();using var service=new CaddyService(settings,log);
            await service.StartAsync(CancellationToken.None);
            try
            {
                using var client=new HttpClient{Timeout=TimeSpan.FromSeconds(1)};
                var until=DateTime.UtcNow.AddSeconds(10);bool ready=false;
                while(DateTime.UtcNow<until)
                {
                    try{if(await client.GetStringAsync($"http://127.0.0.1:{port}")=="ready"){ready=true;break;}}
                    catch(HttpRequestException){}catch(TaskCanceledException){}
                    await Task.Delay(50);
                }
                check(ready,"shutdown_fixture_caddy_ready_"+attempt);
                if(attempt==0)
                {
                    try {await LocalServiceDeployment.WaitForFilesReleasedAsync([executable],CancellationToken.None,TimeSpan.FromMilliseconds(50));throw new Exception("running_executable_not_detected");}
                    catch(IOException e){check(e.Message.StartsWith("owned_file_still_in_use:"),"upgrade_detects_running_executable_before_copy");}
                }
            }
            finally {using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10));await service.StopAsync(deadline.Token);}
            check(service.ExecuteTask is{IsCompletedSuccessfully:true}&&log.Critical==0,"intentional_stop_is_not_caddy_failure_"+attempt);
            await LocalServiceDeployment.WaitForFilesReleasedAsync([executable],CancellationToken.None,TimeSpan.FromSeconds(5));
            check(true,"caddy_file_released_after_stop_"+attempt);
        }
    }
}
