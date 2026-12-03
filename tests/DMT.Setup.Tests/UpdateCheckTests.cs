using System.IO;
using DMT.Inventory;
using DMT.Web;
using Microsoft.Extensions.Logging.Abstractions;

static class UpdateCheckTests
{
    public static async Task RunAsync(string root,Action<bool,string> check)
    {
        var store=new OperationsStore(Path.Combine(root,"update-timeout"));
        store.Save(new OperationsSettings(Path.Combine(root,"unused.sqlite"),root));
        var attempted=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var service=new UpdateCheckService(store,NullLogger<UpdateCheckService>.Instance,(_,_)=>
        {attempted.TrySetResult();return Task.FromException<UpdateOffer?>(new TaskCanceledException("synthetic HTTP timeout"));});
        await service.StartAsync(CancellationToken.None);
        await attempted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var delay=Task.Delay(200);
        check(await Task.WhenAny(service.ExecuteTask!,delay)==delay,"update_http_timeout_does_not_stop_management_host");
        await service.StopAsync(CancellationToken.None);
    }
}
