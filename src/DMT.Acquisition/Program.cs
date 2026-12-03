using DMT.Inventory;
using System.Text.Json;

var builder = Host.CreateApplicationBuilder(args);
if (builder.Configuration["Dmt:RuntimeConfig"] is { } runtime)
    builder.Configuration.AddInMemoryCollection(JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(runtime))!
        .Select(p => new KeyValuePair<string, string?>(p.Key, p.Value)));
builder.Services.AddWindowsService(o => o.ServiceName = "DMT.Acquisition");
builder.Services.AddSingleton(new OperationsStore(builder.Configuration["Dmt:OperationsRoot"] ?? throw new InvalidDataException("operations_root_required")));
builder.Services.AddHostedService<AcquisitionService>();
await builder.Build().RunAsync();

sealed class AcquisitionService(OperationsStore operations, ILogger<AcquisitionService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Directory.CreateDirectory(operations.JobsDirectory);
        using var lease = new FileStream(Path.Combine(operations.JobsDirectory, ".worker.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        operations.RecoverInterruptedRequests();
        string? active = null;
        string? loopError = null;
        var started = DateTimeOffset.UtcNow;
        var identity = OperatingSystem.IsWindows() ? System.Security.Principal.WindowsIdentity.GetCurrent().Name : Environment.UserName;
        using var heartbeat = new Timer(_ =>
        {
            try { OperationsStore.AtomicWrite(Path.Combine(operations.JobsDirectory, "worker.json"), new WorkerHealth(identity,Environment.ProcessId,started,DateTimeOffset.UtcNow,Volatile.Read(ref active),Volatile.Read(ref loopError))); }
            catch (IOException error) { logger.LogWarning(error, "Worker heartbeat write failed"); }
            catch (UnauthorizedAccessException error) { logger.LogWarning(error, "Worker heartbeat permissions failed"); }
        }, null, TimeSpan.Zero, TimeSpan.FromSeconds(5));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var settings = operations.Read();
                Volatile.Write(ref loopError,null);
                var due = operations.Due(settings, DateTimeOffset.UtcNow);
                if (due != null) { operations.Enqueue("schedule"); operations.MarkScheduled(due.Value); }
                var request = operations.Take();
                if (request != null)
                {
                    Volatile.Write(ref active, request.Id);
                    try
                    {
                        var result = await Task.Run(() => AcquisitionWorkflow.Run(settings.Database, settings.Source, "local", "default",
                            AcquisitionWorkflow.DefaultJournalDirectory(settings.Database), cancellationToken: stoppingToken,
                            reconcileConflicts: true, pruneSupersededConflicts: true), stoppingToken);
                        var state = AcquisitionRunLog.Latest(AcquisitionWorkflow.DefaultJournalDirectory(settings.Database))?.State ?? "unknown";
                        operations.Finish(request, state);
                        logger.LogInformation("Acquisition request {Request} finished as {State}", request.Id, state);
                    }
                    catch (Exception error)
                    {
                        operations.Finish(request, "failed", error.GetType().Name + ": " + error.Message);
                        if(request.Origin=="schedule"||settings.ScheduleEnabled)operations.RetryScheduledAfter(DateTimeOffset.UtcNow.AddMinutes(15));
                        logger.LogError(error, "Acquisition failed");
                    }
                    finally { Volatile.Write(ref active, null); }
                }
            }
            catch (Exception error) when (error is not OperationCanceledException)
            { Volatile.Write(ref loopError,error.GetType().Name+": "+error.Message);logger.LogError(error, "Acquisition service tick failed"); }
            try { await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken); } catch (OperationCanceledException) { break; }
        }
    }
}
