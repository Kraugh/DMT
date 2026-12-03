using System.Net;
using System.IO;
using System.Net.Http;
using System.Text;
using DMT.Setup.Services;

internal static class InstallationReadinessTests
{
    private sealed class Handler(Func<HttpRequestMessage,HttpResponseMessage> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)
        { cancellationToken.ThrowIfCancellationRequested(); return Task.FromResult(response(request)); }
    }
    private static HttpResponseMessage Reply(string instance="fixture", string version="test")
    {
        var response=new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("{\"version\":\""+version+"\"}",Encoding.UTF8,"application/json")};
        response.Headers.Add("X-DMT-Instance",instance);return response;
    }
    public static async Task RunAsync(Action<bool,string> check)
    {
        var address=new Uri("https://localhost:8443");int calls=0;
        using(var client=new HttpClient(new Handler(request=>
        {
            calls++;
            if(calls==1)throw new HttpRequestException("synthetic_connection_refused");
            if(calls==3)return new HttpResponseMessage(HttpStatusCode.BadGateway);
            return Reply();
        })))
            await LocalServiceDeployment.WaitForReadyAsync(client,address,"fixture","test",CancellationToken.None,TimeSpan.FromSeconds(5));
        check(calls==5,"readiness_retries_caddy_startup_and_backend_delay");
        foreach(var mismatch in new[]{"instance","version"})
        {
            using var client=new HttpClient(new Handler(_=>mismatch=="instance"?Reply("other"):Reply(version:"old")));
            try { await LocalServiceDeployment.WaitForReadyAsync(client,address,"fixture","test",CancellationToken.None);throw new Exception("mismatch_not_rejected"); }
            catch(IOException e){check(e.Message=="installed_health_"+mismatch+"_mismatch","readiness_rejects_"+mismatch);}
        }
        using(var client=new HttpClient(new Handler(_=>new(HttpStatusCode.BadGateway))))
        {
            try {await LocalServiceDeployment.WaitForReadyAsync(client,address,"fixture","test",CancellationToken.None,TimeSpan.FromMilliseconds(50));throw new Exception("timeout_not_enforced");}
            catch(IOException e){check(e.Message=="installed_https_readiness_timeout","readiness_bounded_timeout");}
        }
        using(var client=new HttpClient(new Handler(_=>Reply())))
        {
            using var cancelled=new CancellationTokenSource();cancelled.Cancel();
            try{await LocalServiceDeployment.WaitForReadyAsync(client,address,"fixture","test",cancelled.Token);throw new Exception("cancellation_not_enforced");}
            catch(OperationCanceledException){check(true,"readiness_preserves_caller_cancellation");}
        }
    }
}
