using System.Globalization;
using System.Text.Json;

namespace DMT.Inventory;

public sealed record OperationsSettings(string Database, string Source,
    bool ScheduleEnabled = false, string DailyTime = "13:00", DateTimeOffset? ScheduleActivatedAt = null,
    string UpdateChannel = "stable", bool AutomaticUpdateCheck = true);

public sealed record AcquisitionRequest(string Id, string Origin, DateTimeOffset RequestedAt);
public sealed record SchedulerCheckpoint(DateTimeOffset? LastScheduledFor = null, DateTimeOffset? RetryAt = null);
public sealed record WorkerHealth(string Identity, int ProcessId, DateTimeOffset StartedAt, DateTimeOffset UpdatedAt, string? ActiveRequest, string? Error = null);
public sealed record AcquisitionRequestResult(AcquisitionRequest Request,string State,string? Error,DateTimeOffset? FinishedAt);

public sealed class OperationsStore(string root)
{
    public string Root { get; } = Path.GetFullPath(root);
    public string SettingsFile => Path.Combine(Root, "config", "operations.json");
    public string JobsDirectory => Path.Combine(Root, "jobs");
    public OperationsSettings Read()
    {
        using var file = new FileStream(SettingsFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return JsonSerializer.Deserialize<OperationsSettings>(file) ?? throw new InvalidDataException("operations_settings_missing");
    }
    public static void Validate(OperationsSettings settings)
    {
        if (!Path.IsPathFullyQualified(settings.Database) || !Path.IsPathFullyQualified(settings.Source) ||
            !TimeOnly.TryParseExact(settings.DailyTime, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ||
            settings.UpdateChannel is not ("stable" or "preview")) throw new InvalidDataException("invalid_operations_settings");
    }
    public void Save(OperationsSettings settings)
    {
        Validate(settings);
        var source=Path.GetFullPath(settings.Source).TrimEnd(Path.DirectorySeparatorChar);
        if(source.Equals(Root,StringComparison.OrdinalIgnoreCase)||source.StartsWith(Root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("report_source_cannot_be_installation_data");
        AtomicWrite(SettingsFile, settings);
    }
    public AcquisitionRequest Enqueue(string origin)
    {
        Directory.CreateDirectory(JobsDirectory);
        using var gate = new FileStream(Path.Combine(JobsDirectory, ".queue.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        // Coalesce clicks: a request is queued, never reported as a completed import.
        var pending = Directory.EnumerateFiles(JobsDirectory, "*.running.json").Concat(Directory.EnumerateFiles(JobsDirectory, "*.pending.json")).FirstOrDefault();
        if (pending != null) return JsonSerializer.Deserialize<AcquisitionRequest>(File.ReadAllText(pending))!;
        var request = new AcquisitionRequest(Guid.NewGuid().ToString("N"), origin, DateTimeOffset.UtcNow);
        AtomicWrite(Path.Combine(JobsDirectory, request.Id + ".pending.json"), request);
        return request;
    }
    public AcquisitionRequest? Take()
    {
        Directory.CreateDirectory(JobsDirectory);
        using var gate = new FileStream(Path.Combine(JobsDirectory, ".queue.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var pending = Directory.EnumerateFiles(JobsDirectory, "*.pending.json").OrderBy(File.GetCreationTimeUtc).FirstOrDefault();
        if (pending == null) return null;
        var request = JsonSerializer.Deserialize<AcquisitionRequest>(File.ReadAllText(pending)) ?? throw new InvalidDataException("invalid_acquisition_request");
        if (!Guid.TryParseExact(request.Id, "N", out _) || Path.GetFileName(pending) != request.Id + ".pending.json") throw new InvalidDataException("invalid_acquisition_request");
        File.Move(pending, Path.Combine(JobsDirectory, request.Id + ".running.json"));
        return request;
    }
    public void Finish(AcquisitionRequest request, string state, string? error = null)
    {
        if (!Guid.TryParseExact(request.Id, "N", out _)) throw new InvalidDataException("invalid_request_id");
        AtomicWrite(Path.Combine(JobsDirectory, request.Id + ".result.json"), new { Request = request, State = state, Error = error, FinishedAt = DateTimeOffset.UtcNow });
        File.Delete(Path.Combine(JobsDirectory, request.Id + ".running.json"));
    }
    public AcquisitionRequestResult? RequestStatus(string id)
    {
        if(!Guid.TryParseExact(id,"N",out _))throw new InvalidDataException("invalid_request_id");
        foreach(var suffix in new[]{"result","running","pending"})
        {
            var file=Path.Combine(JobsDirectory,id+"."+suffix+".json");if(!File.Exists(file))continue;
            if(File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))throw new IOException("unsafe_request_status");
            using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            if(suffix=="result")return JsonSerializer.Deserialize<AcquisitionRequestResult>(stream);
            var request=JsonSerializer.Deserialize<AcquisitionRequest>(stream)!;
            return new(request,suffix=="running"?"running":"queued",null,null);
        }
        return null;
    }
    public DateTimeOffset? Due(OperationsSettings settings, DateTimeOffset now)
    {
        if (!settings.ScheduleEnabled) return null;
        var time = TimeOnly.ParseExact(settings.DailyTime, "HH:mm", CultureInfo.InvariantCulture);
        var local = now.ToLocalTime();
        var date = local.Date.Add(time.ToTimeSpan());
        if (date > local.DateTime) date = date.AddDays(-1);
        var due = new DateTimeOffset(date, TimeZoneInfo.Local.GetUtcOffset(date));
        if (settings.ScheduleActivatedAt is { } activated && due < activated) return null;
        var file = Path.Combine(JobsDirectory, "scheduler.json");
        var previous = File.Exists(file) ? JsonSerializer.Deserialize<SchedulerCheckpoint>(File.ReadAllText(file)) : null;
        if(previous?.RetryAt is { } retry) return now >= retry ? due : null;
        return previous?.LastScheduledFor >= due ? null : due;
    }
    public void MarkScheduled(DateTimeOffset due) => AtomicWrite(Path.Combine(JobsDirectory, "scheduler.json"), new SchedulerCheckpoint(due));
    public void RetryScheduledAfter(DateTimeOffset retry)
    {
        var file=Path.Combine(JobsDirectory,"scheduler.json");
        var previous=File.Exists(file)?JsonSerializer.Deserialize<SchedulerCheckpoint>(File.ReadAllText(file)):null;
        AtomicWrite(file,new SchedulerCheckpoint(previous?.LastScheduledFor,retry));
    }
    public void RecoverInterruptedRequests()
    {
        Directory.CreateDirectory(JobsDirectory);
        foreach (var file in Directory.EnumerateFiles(JobsDirectory, "*.running.json"))
        {
            var request = JsonSerializer.Deserialize<AcquisitionRequest>(File.ReadAllText(file));
            if (request != null && Guid.TryParseExact(request.Id, "N", out _) && Path.GetFileName(file) == request.Id + ".running.json")
            {
                if(RequestStatus(request.Id)?.State is "completed" or "partial" or "failed" or "interrupted") File.Delete(file);
                else Finish(request, "interrupted", "previous_worker_stopped");
            }
        }
    }
    public static void AtomicWrite<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { JsonSerializer.Serialize(file, value); file.Flush(true); }
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
