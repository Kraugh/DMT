using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.ServiceProcess;
using System.Text.Json;
using System.Security.AccessControl;
using System.Security.Principal;
using DMT.Inventory;
using DMT.Setup.Models;
using Microsoft.Data.Sqlite;

namespace DMT.Setup.Services;

public static partial class LocalServiceDeployment
{
    public static async Task UpgradeAsync(Func<string,int,Task> progress, CancellationToken cancellationToken, Action<string>? diagnostic = null)
    {
        VerifyPayload(AppContext.BaseDirectory);
        var manifestPath = Path.Combine(DataDirectory,"installation-manifest.json");
        var originalManifest = JsonSerializer.Deserialize<InstallationManifest>(File.ReadAllText(manifestPath), Json) ?? throw new InvalidDataException("installed_manifest_missing");
        bool Managed(string name) => originalManifest.Resources.Any(r=>r.Type=="service"&&r.Identifier.Equals(name,StringComparison.OrdinalIgnoreCase)&&r.ManagedByDmt);
        if (!Managed("DMT")) throw new InvalidDataException("unmanaged_installation");
        var existingServices = ServiceController.GetServices().Where(s=>new[]{"DMT","DMT.Control","DMT.Acquisition"}.Contains(s.ServiceName,StringComparer.OrdinalIgnoreCase)).Select(s=>s.ServiceName).ToArray();
        if(existingServices.Any(n=>!Managed(n))) throw new InvalidDataException("unmanaged_suite_service");
        foreach (var process in Process.GetProcessesByName("DMT-Setup"))
        {
            using(process)
            {
                if(process.Id==Environment.ProcessId) continue;
                try { if(process.MainModule?.FileName?.StartsWith(ProgramDirectory+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)==true) throw new IOException("close_installed_manager_before_upgrade"); }
                catch(System.ComponentModel.Win32Exception){throw new IOException("cannot_verify_manager_process");}
            }
        }
        var config = Path.Combine(DataDirectory,"config");
        var installation = JsonDocument.Parse(File.ReadAllText(Path.Combine(config,"installation.json")));
        using(installation)
        {
            var runtimeFile = Path.Combine(config,"runtime.json");
            var runtime = JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(runtimeFile))!;
            var database = Path.GetFullPath(runtime["Dmt:Database"]);
            if(!database.StartsWith(Path.GetFullPath(DataDirectory)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new IOException("custom_database_requires_manual_upgrade");
            if (!File.Exists(database)) throw new FileNotFoundException("installed_database_missing");
            var source = installation.RootElement.GetProperty("SourceDirectory").GetString() ?? throw new InvalidDataException("installed_source_missing");
            var https = installation.RootElement.GetProperty("HttpsPort").GetInt32();
            var inventoryPort = new Uri(runtime["urls"]).Port;
            var instance = runtime.GetValueOrDefault("Dmt:Instance") ?? Guid.NewGuid().ToString("N");
            var backup = Path.Combine(DataDirectory,"Backups","upgrade-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(backup);
            var privateAcl=new DirectorySecurity();privateAcl.SetAccessRuleProtection(true,false);
            foreach(var sid in new[]{"S-1-5-18","S-1-5-32-544"})privateAcl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid),FileSystemRights.FullControl,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
            new DirectoryInfo(backup).SetAccessControl(privateAcl);
            var oldAcls=new Dictionary<string,DirectorySecurity>();
            foreach(var path in new[]{ProgramDirectory,DataDirectory,config,Path.GetDirectoryName(database)!,Path.Combine(DataDirectory,"logs"),Path.Combine(DataDirectory,"keys"),Path.Combine(DataDirectory,"jobs")}.Distinct(StringComparer.OrdinalIgnoreCase))
                if(Directory.Exists(path)){if(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))throw new IOException("unsafe_upgrade_directory");oldAcls.Add(path,new DirectoryInfo(path).GetAccessControl());}
            var tracked = new List<string>(); var createdDirectories = new List<string>(); var newServices = new List<string>();
            var originalFiles = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            var running = new List<string>();
            var startModes = CaptureStartModes(existingServices);
            OperationsStore.AtomicWrite(Path.Combine(backup,"service-start-modes.json"),startModes);
            await progress("setup.install.progress.validating",20);
            foreach(var name in existingServices){using var service=new ServiceController(name);if(service.Status==ServiceControllerStatus.Running)running.Add(name);}
            // No other process may acquire while the installed services/binaries are being replaced.
            using var acquisitionGate = new FileStream(database+".acquire.lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
            var databaseBackup=Path.Combine(backup,"inventory.sqlite");
            var mutationStarted = false;
            try
            {
                // SCM can queue recovery before Stop reports completion. Disabled is the
                // documented way to prevent a queued restart while binaries are replaced.
                foreach(var name in existingServices) await SetStartModeAsync(name,"disabled",cancellationToken);
                diagnostic?.Invoke("upgrade_services_held_disabled");
                foreach(var name in new[]{"DMT.Acquisition","DMT.Control","DMT"}.Where(n=>existingServices.Contains(n,StringComparer.OrdinalIgnoreCase))) await StopServiceAsync(name,cancellationToken);
                var ownedFiles = originalManifest.Resources.Where(r=>r.Type=="file"&&r.ManagedByDmt&&r.Identifier.StartsWith(ProgramDirectory+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&File.Exists(r.Identifier)).Select(r=>r.Identifier).ToArray();
                await WaitForFilesReleasedAsync(ownedFiles,cancellationToken);
                diagnostic?.Invoke("upgrade_owned_files_released");
                var programFiles = originalManifest.Resources.Where(r=>r.Type=="file"&&r.ManagedByDmt&&r.Identifier.StartsWith(ProgramDirectory+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&File.Exists(r.Identifier)).Select(r=>r.Identifier);
                foreach(var file in programFiles.Concat(Directory.EnumerateFiles(config)).Append(manifestPath).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if(File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))throw new IOException("unsafe_upgrade_backup_file");
                    var section=file.StartsWith(ProgramDirectory+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)?"program":"configuration";
                    var relative=section=="program"?Path.GetRelativePath(ProgramDirectory,file):Path.GetRelativePath(DataDirectory,file);
                    var target=Contained(backup,Path.Combine(section,relative));Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.Copy(file,target,false);originalFiles.Add(file,target);
                }
                await progress("setup.install.progress.database",30);
                CopyDatabase(database,databaseBackup);
                var entries=JsonSerializer.Deserialize<PayloadEntry[]>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"payload-manifest.json")))!;
                mutationStarted = true;
                foreach(var entry in entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var target=Contained(ProgramDirectory,entry.Destination);
                    if(File.Exists(target)&&!originalManifest.Resources.Any(r=>r.Type=="file"&&r.ManagedByDmt&&r.Identifier.Equals(target,StringComparison.OrdinalIgnoreCase)))throw new IOException("unmanaged_payload_collision");
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    if(!File.Exists(target))tracked.Add(target);
                    File.Copy(Contained(AppContext.BaseDirectory,entry.Source),target,true);
                    using var file=File.OpenRead(target);if(Convert.ToHexString(SHA256.HashData(file))!=entry.Sha256)throw new IOException("upgrade_copy_hash_mismatch");
                }
                await progress("setup.install.progress.service",65);
                await ConfigureSuiteAsync(database,source,https,inventoryPort,instance,tracked,createdDirectories,newServices,cancellationToken,keepExistingServicesDisabled:true);
                await RestoreStartModesAsync(startModes,allowStart:true,cancellationToken);
                foreach(var name in new[]{"DMT","DMT.Control"}) await StartServiceAsync(name,cancellationToken);
                await progress("setup.install.progress.health",90);
                using var client=new HttpClient{Timeout=TimeSpan.FromSeconds(5)};
                await WaitForReadyAsync(client,new Uri($"https://localhost:{https}"),instance,GitHubUpdates.CurrentVersion,cancellationToken);
                foreach(var path in tracked.Distinct(StringComparer.OrdinalIgnoreCase))if(!originalManifest.Resources.Any(r=>r.Type=="file"&&r.Identifier==path))originalManifest.Resources.Add(new(){Type="file",Identifier=path,CreatedByDmt=true,ManagedByDmt=true});
                foreach(var name in newServices)originalManifest.Resources.Add(new(){Type="service",Identifier=name,CreatedByDmt=true,ManagedByDmt=true});
                OperationsStore.AtomicWrite(manifestPath,originalManifest);
                acquisitionGate.Dispose();
                await StartServiceAsync("DMT.Acquisition",cancellationToken);
                await RestoreStartModesAsync(startModes,allowStart:false,cancellationToken);
                try { diagnostic?.Invoke("upgrade_completed backup="+backup); } catch(IOException) { }
            }
            catch (Exception failure)
            {
                try { diagnostic?.Invoke("upgrade_rollback backup="+backup); } catch(IOException) { }
                if(!mutationStarted)
                {
                    acquisitionGate.Dispose();
                    await RestoreStartModesAsync(startModes,allowStart:true,CancellationToken.None);
                    foreach(var name in running){try{await StartServiceAsync(name,CancellationToken.None);}catch{}}
                    await RestoreStartModesAsync(startModes,allowStart:false,CancellationToken.None);
                    throw;
                }
                foreach(var name in existingServices.Concat(newServices).Distinct(StringComparer.OrdinalIgnoreCase)){try{await SetStartModeAsync(name,"disabled",CancellationToken.None);}catch{}}
                foreach(var name in new[]{"DMT.Acquisition","DMT.Control","DMT"}){try{await StopServiceAsync(name,CancellationToken.None);}catch{}}
                // A migrated database must never be handed back to an older executable.
                // Preserve both the live database and its coherent pre-upgrade backup for recovery.
                if (File.Exists(databaseBackup) && DatabaseVersion(database) != DatabaseVersion(databaseBackup))
                {
                    acquisitionGate.Dispose();
                    await RestoreStartModesAsync(startModes,allowStart:false,CancellationToken.None);
                    throw new IOException("upgrade_schema_changed_recovery_required backup="+backup, failure);
                }
                await WaitForFilesReleasedAsync(originalFiles.Keys.Where(f=>f.StartsWith(ProgramDirectory+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)),CancellationToken.None);
                foreach(var name in newServices){try{await ScAsync(["delete",name],CancellationToken.None);}catch{}}
                acquisitionGate.Dispose();
                using var rollbackGate = new FileStream(database+".acquire.lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
                foreach(var file in tracked.Where(f=>!originalFiles.ContainsKey(f)).Reverse()){try{File.Delete(file);}catch{}}
                foreach(var pair in originalFiles){Directory.CreateDirectory(Path.GetDirectoryName(pair.Key)!);File.Copy(pair.Value,pair.Key,true);}
                foreach(var pair in oldAcls)new DirectoryInfo(pair.Key).SetAccessControl(pair.Value);
                // Same schema: never overwrite newer accepted reports during rollback.
                rollbackGate.Dispose();
                await RestoreStartModesAsync(startModes,allowStart:true,CancellationToken.None);
                foreach(var name in running){try{await StartServiceAsync(name,CancellationToken.None);}catch{}}
                await RestoreStartModesAsync(startModes,allowStart:false,CancellationToken.None);
                throw;
            }
            finally
            {
                try { await RestoreStartModesAsync(startModes,allowStart:false,CancellationToken.None); }
                catch(Exception restoreError)
                { try { diagnostic?.Invoke("upgrade_start_modes_restore_failed "+restoreError.Message+" backup="+backup); } catch(IOException) { } }
            }
        }
    }
    private static int DatabaseVersion(string path)
    {
        using var c=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());
        c.Open();using var command=c.CreateCommand();command.CommandText="PRAGMA user_version";return Convert.ToInt32(command.ExecuteScalar());
    }
    private static void CopyDatabase(string source,string target)
    {
        SqliteConnection.ClearAllPools();
        using var input=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=source,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());
        using var output=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=target,Mode=SqliteOpenMode.ReadWriteCreate,Pooling=false}.ToString());
        input.Open();output.Open();input.BackupDatabase(output);
        using var check=output.CreateCommand();check.CommandText="PRAGMA integrity_check";if((string?)check.ExecuteScalar()!="ok")throw new IOException("upgrade_backup_integrity_failed");
        check.CommandText="PRAGMA user_version";if(Convert.ToInt32(check.ExecuteScalar()) is not (1 or 2))throw new IOException("upgrade_schema_not_supported");
        check.CommandText="PRAGMA foreign_key_check";using var rows=check.ExecuteReader();if(rows.Read())throw new IOException("upgrade_backup_foreign_key_failed");
    }
}
