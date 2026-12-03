using System.Diagnostics;
using System.IO;
using System.Text.Json;
using DMT.Inventory;

static class WorkerIntegrationTests
{
    public static async Task RunAsync(string executable,string parent,Action<bool,string> check)
    {
        var root=Path.Combine(parent,"worker-host");var source=Path.Combine(root,"source");Directory.CreateDirectory(source);
        var operations=new OperationsStore(Path.Combine(root,"operations"));
        var database=Path.Combine(root,"inventory.sqlite");
        operations.Save(new OperationsSettings(database,source,AutomaticUpdateCheck:false));
        var payload=JsonSerializer.SerializeToUtf8Bytes(new{schemaVersion="1.0",snapshotId="worker-fixture",collectedAt=DateTimeOffset.UtcNow.ToString("O"),device=new{status="ok",data=new{systemUuid="bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb",biosSerialNumber="FIXTURE-01",hostname="WORKER-TEST"}}});
        File.WriteAllBytes(Path.Combine(source,"fixture.json"),payload);
        var request=operations.Enqueue("test");var runtime=Path.Combine(root,"runtime.json");
        File.WriteAllText(runtime,JsonSerializer.Serialize(new Dictionary<string,string>{["Dmt:OperationsRoot"]=operations.Root}));
        var start=new ProcessStartInfo(Path.GetFullPath(executable)){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        start.ArgumentList.Add("--Dmt:RuntimeConfig="+runtime);
        using var process=Process.Start(start)??throw new Exception("worker_test_launch");
        var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();
        try
        {
            var resultFile=Path.Combine(operations.JobsDirectory,request.Id+".result.json");
            var deadline=DateTimeOffset.UtcNow.AddSeconds(30);
            while(!File.Exists(resultFile)&&DateTimeOffset.UtcNow<deadline&&!process.HasExited)await Task.Delay(100);
            if(!File.Exists(resultFile))throw new Exception("worker_result_missing "+(process.HasExited?await stdout+await stderr:"timeout"));
            using var result=JsonDocument.Parse(File.ReadAllText(resultFile));
            check(result.RootElement.GetProperty("State").GetString()=="completed","background_worker_completes_queued_request");
            check(File.ReadAllBytes(Path.Combine(source,"archiviati","fixture.json")).SequenceEqual(payload)&&!File.Exists(Path.Combine(source,"fixture.json")),"background_worker_verifies_and_archives");
            check(new InventoryStore(database).Systems("local").Count==1,"background_worker_persists_inventory");
            check(AcquisitionRunLog.Latest(AcquisitionWorkflow.DefaultJournalDirectory(database))?.State=="completed","background_worker_durable_status");
        }
        finally{if(!process.HasExited){process.Kill(entireProcessTree:true);await process.WaitForExitAsync();}}
    }
}
