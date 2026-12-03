using System.Text.Json;
using DMT.Inventory;

static class OperationsTests
{
    public static void Run(string root, Action<bool,string> check)
    {
        var directory=Path.Combine(root,"operations-tests");Directory.CreateDirectory(directory);
        var operations=new OperationsStore(Path.Combine(directory,"control"));
        var source=Path.Combine(directory,"reports");Directory.CreateDirectory(source);
        var now=DateTimeOffset.Now;
        var settings=new OperationsSettings(Path.Combine(directory,"inventory.sqlite"),source,true,"00:00",now.AddDays(-3),AutomaticUpdateCheck:false);
        operations.Save(settings);
        check(operations.Read()==settings,"operations_settings_roundtrip");
        var due=operations.Due(settings,now);
        check(due!=null&&due<=now,"scheduler_due_without_interactive_user_state");
        operations.MarkScheduled(due!.Value);
        check(operations.Due(settings,now)==null,"scheduler_deduplicates_slot");
        check(operations.Due(settings,now.AddDays(3))!=null,"scheduler_catches_up_after_downtime");
        operations.RetryScheduledAfter(now.AddMinutes(15));
        check(operations.Due(settings,now)==null&&operations.Due(settings,now.AddMinutes(16))!=null,"scheduler_retry_is_bounded");
        check(operations.Due(settings with{ScheduleEnabled=false},now)==null,"scheduler_disabled");
        check(operations.Due(settings with{ScheduleActivatedAt=now.AddDays(1)},now)==null,"scheduler_respects_activation_time");
        var rejected=false;try{operations.Save(settings with{DailyTime="25:80"});}catch(InvalidDataException){rejected=true;}
        check(rejected&&operations.Read()==settings,"invalid_settings_preserve_existing_configuration");
        var first=operations.Enqueue("native");var duplicate=operations.Enqueue("dashboard");
        check(first.Id==duplicate.Id,"queued_clicks_coalesce");
        var running=operations.Take();
        check(running?.Id==first.Id&&operations.Enqueue("dashboard").Id==first.Id,"active_job_not_queued_twice");
        operations.Finish(running!,"completed");
        check(!File.Exists(Path.Combine(operations.JobsDirectory,first.Id+".running.json"))&&File.Exists(Path.Combine(operations.JobsDirectory,first.Id+".result.json")),"job_completion_persisted");
        OperationsStore.AtomicWrite(Path.Combine(operations.JobsDirectory,first.Id+".running.json"),first);operations.RecoverInterruptedRequests();
        check(operations.RequestStatus(first.Id)?.State=="completed","crash_after_result_does_not_erase_completion");
        var interrupted=operations.Enqueue("schedule");operations.Take();operations.RecoverInterruptedRequests();
        using(var result=JsonDocument.Parse(File.ReadAllText(Path.Combine(operations.JobsDirectory,interrupted.Id+".result.json"))))check(result.RootElement.GetProperty("State").GetString()=="interrupted","orphan_job_not_reported_successful");
        var logs=Path.Combine(directory,"logs");var run=Path.Combine(logs,"acquire-test");Directory.CreateDirectory(run);
        using(var status=new AcquisitionRunLog(run)){status.Progress("verify",42);status.Complete(false);}
        var latest=AcquisitionRunLog.Latest(logs);
        check(latest?.State=="completed"&&latest.Processed==42&&File.ReadAllLines(Path.Combine(run,"events.jsonl")).Length>=2,"durable_phase_status_and_completion");
        OperationsStore.AtomicWrite(Path.Combine(run,"status.json"),latest! with{State="running",ProcessId=int.MaxValue,EvidenceDirectory=Path.GetTempPath()});
        check(AcquisitionRunLog.Latest(logs)?.State=="interrupted"&&AcquisitionRunLog.Latest(logs)?.EvidenceDirectory==Path.GetFullPath(run),"dead_owner_and_untrusted_evidence_path");
        var failure=false;
        try{AcquisitionWorkflow.Run(settings.Database,Path.Combine(directory,"missing-source"),"test","test",logs);}catch(DirectoryNotFoundException){failure=true;}
        check(failure&&AcquisitionRunLog.Latest(logs)?.State=="failed"&&AcquisitionRunLog.Latest(logs)?.Error?.Contains("source_unavailable")==true,"failure_before_final_result_is_durable");
        var script=RemotePreflight.PowerShell("TEST-PC.example.invalid");
        check(script.Contains("Get-Clipboard")&&script.Contains("-Authentication Kerberos")&&!script.Contains("Restart-Computer")&&!script.Contains("applyUpdates")&&!script.Contains("gpresult")&&!script.Contains("KeyProtector"),"agentless_preflight_read_only_and_clipboard");
        rejected=false;try{RemotePreflight.PowerShell("PC'; whoami; '");}catch(InvalidDataException){rejected=true;}
        check(rejected,"preflight_rejects_hostname_injection");
        object Release(string version,bool preview=false,bool draft=false,string? url=null,string? digest=null)=>new{tag_name=version,prerelease=preview,draft,assets=new[]{new{browser_download_url=url??"https://github.com/Kraugh/DMT/releases/download/"+version+"/DMT-Setup-test-win-x64.zip",digest=digest??"sha256:"+new string('a',64)}}};
        using(var releases=JsonDocument.Parse(JsonSerializer.Serialize(new[]{Release("0.2.1"),Release("0.3.0-preview.2",true),Release("0.3.0-preview.10",true),Release("9.0.0",draft:true)})))
        {
            check(GitHubUpdates.Select(releases.RootElement,"0.2.0","stable")?.Version=="0.2.1","updates_exclude_prereleases_and_drafts");
            check(GitHubUpdates.Select(releases.RootElement,"0.2.0","preview")?.Version=="0.3.0-preview.10","updates_compare_numeric_prerelease_components");
            check(GitHubUpdates.Select(releases.RootElement,"1.0.0","preview")==null,"updates_never_offer_downgrade");
        }
        using(var releases=JsonDocument.Parse(JsonSerializer.Serialize(new[]{Release("1.0.0",url:"https://example.invalid/evil.zip")})))
            check(GitHubUpdates.Select(releases.RootElement,"0.2.0","stable")?.DownloadUrl==null,"updates_reject_external_asset_urls");
        using(var releases=JsonDocument.Parse(JsonSerializer.Serialize(new[]{Release("1.0.0",digest:"missing")})))
            check(GitHubUpdates.Select(releases.RootElement,"0.2.0","stable")?.DownloadUrl==null,"updates_require_valid_asset_digest");
        check(GitHubUpdates.Compare("1.0.0","1.0.0-preview.99")>0,"stable_version_sorts_after_its_preview");
    }
}
