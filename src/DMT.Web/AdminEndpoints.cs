using DMT.Inventory;
using Microsoft.AspNetCore.Antiforgery;
using System.ServiceProcess;
using System.Text.Json;

namespace DMT.Web;

public static class AdminEndpoints
{
    private sealed record SettingsChange(string Source, bool ScheduleEnabled, string DailyTime, string UpdateChannel, bool AutomaticUpdateCheck);
    private sealed record PasswordChange(string CurrentPassword, string NewPassword);
    private sealed record ServiceChange(string Action);
    public static void Map(WebApplication app, OperationsStore operations, string adminFile)
    {
        var group = app.MapGroup("/api/admin").RequireAuthorization();
        group.AddEndpointFilter(async (context,next) =>
        {
            try { return await next(context); }
            catch(JsonException){return Results.BadRequest(new{error="invalid_json"});}
            catch(InvalidDataException error){return Results.BadRequest(new{error=error.Message});}
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
            { return Results.Json(new{error="operation_unavailable",message=error.Message},statusCode:503); }
        });
        group.MapGet("/requests/{id}",(string id)=>operations.RequestStatus(id) is {} status?Results.Ok(status):Results.NotFound());
        group.MapGet("/status", () =>
        {
            var settings = operations.Read();
            var journals = AcquisitionWorkflow.DefaultJournalDirectory(settings.Database);
            var latest = AcquisitionRunLog.Latest(journals);
            object? summary = null;
            if (latest != null && latest.State != "running" && File.Exists(Path.Combine(latest.EvidenceDirectory, "result.json")))
            {
                if(File.GetAttributes(Path.Combine(latest.EvidenceDirectory,"result.json")).HasFlag(FileAttributes.ReparsePoint))throw new IOException("unsafe_acquisition_result");
                using var file = new FileStream(Path.Combine(latest.EvidenceDirectory, "result.json"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var document = JsonDocument.Parse(file); var r = document.RootElement;
                summary = new { import = JsonSerializer.Deserialize<ImportSummary>(r.GetProperty("Import").GetRawText()), archive = r.GetProperty("Archive").ValueKind == JsonValueKind.Null ? null :
                    (object)new { moved = r.GetProperty("Archive").GetProperty("Moved").GetInt32(), blocked = r.GetProperty("Archive").GetProperty("Blocked").GetInt32() }, issues = r.GetProperty("Issues").EnumerateArray().Select(i=>i.GetString()).Take(50).ToArray() };
            }
            var worker = Path.Combine(operations.JobsDirectory, "worker.json");
            WorkerHealth? workerState = null;
            if (File.Exists(worker)) { if(File.GetAttributes(worker).HasFlag(FileAttributes.ReparsePoint))throw new IOException("unsafe_worker_status"); using var stream = new FileStream(worker, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); workerState=JsonSerializer.Deserialize<WorkerHealth>(stream); }
            return Results.Ok(new { settings, latest, summary, worker = workerState, version = GitHubUpdates.CurrentVersion,
                inventoryService = State("DMT"), acquisitionService = State("DMT.Acquisition"), controlService = State("DMT.Control"),
                timeZone = TimeZoneInfo.Local.Id,
                queued = Directory.Exists(operations.JobsDirectory) ? Directory.EnumerateFiles(operations.JobsDirectory, "*.pending.json").Count() : 0 });
        });
        group.MapPost("/acquire", async (HttpContext context, IAntiforgery csrf) =>
        {
            if (!await Valid(context, csrf)) return Results.BadRequest();
            if (State("DMT.Acquisition") != "running") return Results.Conflict(new { error = "acquisition_service_not_running" });
            return Results.Accepted(value: operations.Enqueue("dashboard"));
        });
        group.MapPost("/settings", async (HttpContext context, IAntiforgery csrf) =>
        {
            if (!await Valid(context, csrf)) return Results.BadRequest();
            var change = await context.Request.ReadFromJsonAsync<SettingsChange>();
            if (change == null) return Results.BadRequest();
            var old = operations.Read();
            var updated = old with { Source = change.Source.Trim(), ScheduleEnabled = change.ScheduleEnabled, DailyTime = change.DailyTime,
                UpdateChannel = change.UpdateChannel, AutomaticUpdateCheck = change.AutomaticUpdateCheck,
                ScheduleActivatedAt = old.ScheduleEnabled == change.ScheduleEnabled && old.DailyTime == change.DailyTime ? old.ScheduleActivatedAt : DateTimeOffset.UtcNow };
            try { operations.Save(updated); } catch (InvalidDataException) { return Results.BadRequest(); }
            return Results.Ok();
        });
        group.MapPost("/service", async (HttpContext context, IAntiforgery csrf) =>
        {
            if (!await Valid(context, csrf)) return Results.BadRequest();
            var request = await context.Request.ReadFromJsonAsync<ServiceChange>();
            if (request?.Action is not ("start" or "stop" or "restart")) return Results.BadRequest();
            if (!Managed(operations.Root, "DMT")) return Results.Conflict(new { error = "unmanaged_service" });
            await Task.Run(() => ChangeService("DMT", request.Action));
            return Results.Ok(new { state = State("DMT") });
        });
        group.MapPost("/password", async (HttpContext context, IAntiforgery csrf) =>
        {
            if (!await Valid(context, csrf)) return Results.BadRequest();
            var request = await context.Request.ReadFromJsonAsync<PasswordChange>();
            var current = JsonSerializer.Deserialize<LocalAdminCredential>(File.ReadAllText(adminFile))!;
            if (request == null || !current.Verify(current.Username, request.CurrentPassword)) return Results.BadRequest();
            try { OperationsStore.AtomicWrite(adminFile, LocalAdminCredential.Create(current.Username, request.NewPassword)); }
            catch (ArgumentException) { return Results.BadRequest(); }
            return Results.Ok();
        });
        group.MapPost("/updates/check", async (HttpContext context, IAntiforgery csrf) =>
        {
            if (!await Valid(context, csrf)) return Results.BadRequest();
            try
            {
                var offer = await GitHubUpdates.CheckAsync(operations.Read().UpdateChannel, context.RequestAborted);
                var result = new { checkedAt = DateTimeOffset.UtcNow, currentVersion = GitHubUpdates.CurrentVersion, offer };
                OperationsStore.AtomicWrite(Path.Combine(operations.Root, "config", "update-check.json"), result);
                return Results.Ok(result);
            }
            catch (HttpRequestException) { return Results.StatusCode(502); }
            catch (OperationCanceledException) { return Results.StatusCode(504); }
        });
        group.MapGet("/updates", () =>
        {
            var file = Path.Combine(operations.Root, "config", "update-check.json");
            return File.Exists(file) ? Results.File(file, "application/json") : Results.Ok(new { currentVersion = GitHubUpdates.CurrentVersion });
        });
    }
    private static async Task<bool> Valid(HttpContext context, IAntiforgery csrf)
    {
        if (context.Request.ContentLength is > 8192) return false;
        var limit=context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
        if(limit is {IsReadOnly:false})limit.MaxRequestBodySize=8192;
        try { await csrf.ValidateRequestAsync(context); return true; } catch (AntiforgeryValidationException) { return false; }
    }
    public static string State(string name)
    {
        if (!OperatingSystem.IsWindows()) return "unavailable";
        try { using var service = new ServiceController(name); return service.Status switch { ServiceControllerStatus.Running => "running", ServiceControllerStatus.Stopped => "stopped", _ => "pending" }; }
        catch (InvalidOperationException) { return "notInstalled"; }
    }
    public static bool Managed(string root, string name)
    {
        var path = Path.Combine(root, "installation-manifest.json"); if (!File.Exists(path)) return false;
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        return document.RootElement.GetProperty("Resources").EnumerateArray().Any(r => r.GetProperty("Type").GetString() == "service" && r.GetProperty("Identifier").GetString() == name && r.GetProperty("ManagedByDmt").GetBoolean());
    }
    public static void ChangeService(string name, string action)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("windows_service_required");
        if (name is not ("DMT" or "DMT.Control" or "DMT.Acquisition")) throw new ArgumentException("unsupported_service");
        using var service = new ServiceController(name);
        if (action is "stop" or "restart" && service.Status != ServiceControllerStatus.Stopped)
        { service.Stop(); service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(45)); }
        if (action is "start" or "restart" && service.Status != ServiceControllerStatus.Running)
        { service.Start(); service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(45)); }
    }
}
