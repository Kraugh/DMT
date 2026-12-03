using System.Diagnostics;
using System.Text.Json;

namespace DMT.Inventory;

public sealed record AcquisitionRunStatus(string State, string Phase, int Processed,
    DateTimeOffset StartedAt, DateTimeOffset UpdatedAt, int ProcessId, DateTimeOffset ProcessStartedAt,
    string EvidenceDirectory, string? Error = null);

/// <summary>Private, atomic status and append-only phase evidence, including failures before result.json.</summary>
public sealed class AcquisitionRunLog : IDisposable
{
    private readonly object gate = new();
    private readonly string stateFile;
    private readonly FileStream eventFile;
    private readonly StreamWriter events;
    private readonly Timer heartbeat;
    private AcquisitionRunStatus status;
    private DateTimeOffset lastWrite;

    public AcquisitionRunLog(string directory)
    {
        stateFile = Path.Combine(directory, "status.json");
        eventFile = new FileStream(Path.Combine(directory, "events.jsonl"), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        events = new StreamWriter(eventFile) { AutoFlush = true };
        var now = DateTimeOffset.UtcNow;
        using var process = Process.GetCurrentProcess();
        status = new("running", "import", 0, now, now, Environment.ProcessId, process.StartTime.ToUniversalTime(), directory);
        Save(true);
        heartbeat = new Timer(_ =>
        {
            try { lock (gate) { if (status.State == "running") Save(false); } }
            catch (IOException) { /* A subsequent workflow write reports the I/O failure. */ }
            catch (UnauthorizedAccessException) { }
        }, null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
    }

    public void Progress(string phase, int count)
    {
        lock (gate)
        {
            var changed = status.Phase != phase;
            status = status with { Phase = phase, Processed = count };
            if (changed || DateTimeOffset.UtcNow - lastWrite >= TimeSpan.FromSeconds(1)) Save(changed);
        }
    }

    public void Complete(bool partial)
    { lock (gate) { status = status with { State = partial ? "partial" : "completed" }; Save(true); } }

    public void Fail(Exception error)
    { lock (gate) { status = status with { State = "failed", Error = error.GetType().Name + ": " + error.Message }; Save(true); } }

    private void Save(bool appendEvent)
    {
        status = status with { UpdatedAt = DateTimeOffset.UtcNow };
        var temporary = stateFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { JsonSerializer.Serialize(file, status); file.Flush(true); }
            File.Move(temporary, stateFile, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        if (appendEvent) { events.WriteLine(JsonSerializer.Serialize(status)); events.Flush(); eventFile.Flush(true); }
        lastWrite = status.UpdatedAt;
    }

    public static AcquisitionRunStatus? Latest(string directory)
    {
        if (!Directory.Exists(directory)) return null;
        if (File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("unsafe_journal_directory");
        var latest = Directory.EnumerateDirectories(directory, "acquire-*").Where(d=>!File.GetAttributes(d).HasFlag(FileAttributes.ReparsePoint)).OrderByDescending(Directory.GetCreationTimeUtc).FirstOrDefault();
        if (latest == null || !File.Exists(Path.Combine(latest, "status.json"))) return null;
        if (File.GetAttributes(Path.Combine(latest,"status.json")).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("unsafe_run_status");
        using var file = new FileStream(Path.Combine(latest, "status.json"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var result = JsonSerializer.Deserialize<AcquisitionRunStatus>(file);
        if(result != null) result = result with { EvidenceDirectory = Path.GetFullPath(latest) };
        if (result?.State == "running")
        {
            try
            {
                using var owner = Process.GetProcessById(result.ProcessId);
                if (owner.HasExited || Math.Abs((owner.StartTime.ToUniversalTime() - result.ProcessStartedAt.UtcDateTime).TotalSeconds) > 1)
                    return result with { State = "interrupted" };
            }
            catch (ArgumentException) { return result with { State = "interrupted" }; }
            catch (InvalidOperationException) { return result with { State = "interrupted" }; }
            catch (System.ComponentModel.Win32Exception) { /* Identity cannot be checked; retain observed state. */ }
        }
        return result;
    }

    public void Dispose()
    { heartbeat.Dispose(); lock (gate) { events.Dispose(); eventFile.Dispose(); } }
}
