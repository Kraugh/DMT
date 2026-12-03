using System.IO;
using System.ServiceProcess;
using System.Text.Json;
using System.Security.AccessControl;
using System.Security.Principal;
using DMT.Inventory;

namespace DMT.Setup.Services;

public static partial class LocalServiceDeployment
{
    private static async Task ConfigureSuiteAsync(string database, string source, int httpsPort, int inventoryPort, string instance,
        List<string> files, List<string> directories, List<string> createdServices, CancellationToken cancellationToken, bool keepExistingServicesDisabled = false)
    {
        void DirectoryOwned(string path)
        { if (!Directory.Exists(path)) { Directory.CreateDirectory(path); directories.Add(path); } else if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("reparse_suite_directory"); }
        void Save<T>(string path, T value)
        { var exists = File.Exists(path); OperationsStore.AtomicWrite(path, value); if (!exists) files.Add(path); }
        var config = Path.Combine(DataDirectory, "config");
        var keys = Path.Combine(DataDirectory, "keys"); var jobs = Path.Combine(DataDirectory, "jobs");
        DirectoryOwned(config); DirectoryOwned(keys); DirectoryOwned(jobs);
        Protect(ProgramDirectory, usersRead: true, networkRead: true);
        Protect(DataDirectory, networkRead: true); Protect(config, networkRead: true);
        Protect(Path.GetDirectoryName(database)!, serviceWrite: true, networkWrite: true);
        Protect(Path.Combine(DataDirectory, "logs"), serviceWrite: true, networkWrite: true);
        Protect(keys, serviceWrite: true); Protect(jobs, networkWrite: true);
        var credentialAcl = new FileSecurity(); credentialAcl.SetAccessRuleProtection(true, false);
        foreach (var sid in new[] { "S-1-5-18", "S-1-5-32-544" }) credentialAcl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid), FileSystemRights.FullControl, AccessControlType.Allow));
        credentialAcl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier("S-1-5-19"), FileSystemRights.Read, AccessControlType.Allow));
        new FileInfo(Path.Combine(config,"admin.json")).SetAccessControl(credentialAcl);
        var store = new OperationsStore(DataDirectory);
        if (!File.Exists(store.SettingsFile))
        { Save(store.SettingsFile, new OperationsSettings(database, source, ScheduleActivatedAt: DateTimeOffset.UtcNow)); }
        else if (store.Read().Database != database) throw new InvalidDataException("operations_database_mismatch");
        var controlPort = Enumerable.Range(50280, 200).First(p => p != httpsPort && p != inventoryPort && Free(p));
        var runtimeFile = Path.Combine(config, "runtime.json");
        var main = new Dictionary<string, string>
        {
            ["Dmt:Installed"]="true", ["Dmt:Database"]=database, ["Dmt:Tenant"]="local", ["Dmt:Instance"]=instance,
            ["Dmt:AdminFile"]=Path.Combine(config,"admin.json"), ["Dmt:KeysDirectory"]=keys,
            ["Dmt:CaddyEnabled"]="false", ["urls"]=$"http://127.0.0.1:{inventoryPort}"
        };
        Save(runtimeFile, main);
        var control = new Dictionary<string, string>(main)
        {
            ["Dmt:Role"]="control", ["Dmt:CaddyEnabled"]="true", ["Dmt:OperationsRoot"]=DataDirectory,
            ["Dmt:CaddyExecutable"]=Path.Combine(ProgramDirectory,"Service","caddy.exe"),
            ["Dmt:CaddyConfig"]=Path.Combine(config,"Caddyfile"), ["Dmt:CaddyStorage"]=Path.Combine(DataDirectory,"caddy"),
            ["urls"]=$"http://127.0.0.1:{controlPort}"
        };
        var controlFile = Path.Combine(config, "control-runtime.json"); Save(controlFile, control);
        var acquisitionFile = Path.Combine(config, "acquisition-runtime.json"); Save(acquisitionFile, new Dictionary<string,string> { ["Dmt:OperationsRoot"] = DataDirectory });
        var caddy = Path.Combine(config, "Caddyfile"); var existed = File.Exists(caddy);
        File.WriteAllText(caddy, ServerCaddyConfiguration(httpsPort, inventoryPort, controlPort));
        if (!existed) files.Add(caddy);
        foreach (var service in new[]
        {
            (Name:"DMT.Control", Executable:Path.Combine(ProgramDirectory,"Service","DMT.Web.exe"), Config:controlFile, Account:@"LocalSystem"),
            (Name:"DMT.Acquisition", Executable:Path.Combine(ProgramDirectory,"Worker","DMT.Acquisition.exe"), Config:acquisitionFile, Account:@"NT AUTHORITY\NetworkService")
        })
        {
            var image = $"\"{service.Executable}\" --Dmt:RuntimeConfig=\"{service.Config}\"";
            if (!ServiceController.GetServices().Any(s => s.ServiceName.Equals(service.Name, StringComparison.OrdinalIgnoreCase)))
            {
                await ScAsync(["create",service.Name,"binPath=",image,"start=","auto","obj=",service.Account,"DisplayName=",service.Name],cancellationToken);
                createdServices.Add(service.Name);
            }
            else if(keepExistingServicesDisabled) await ScAsync(["config",service.Name,"binPath=",image],cancellationToken);
            else await ScAsync(["config",service.Name,"binPath=",image,"start=","auto"],cancellationToken); // Preserve custom service logon identity.
            await ScAsync(["failure",service.Name,"reset=","86400","actions=","restart/10000/restart/30000/restart/60000"],cancellationToken);
        }
    }
    public static string ServerCaddyConfiguration(int httpsPort,int inventoryPort,int controlPort) => $"{{\n admin off\n auto_https disable_redirects\n skip_install_trust\n}}\nhttps://localhost:{httpsPort} {{\n bind 127.0.0.1\n tls internal\n route {{\n  @inventory path /health/inventory /api/systems /api/software* /api/products /api/assets/* /api/maintenance /api/import-attempts /api/warranties* /api/warranty-tags.csv\n  reverse_proxy @inventory 127.0.0.1:{inventoryPort}\n  reverse_proxy 127.0.0.1:{controlPort}\n }}\n}}\n";

    private static async Task StartServiceAsync(string name, CancellationToken cancellationToken)
    {
        using var service = new ServiceController(name); service.Refresh();
        if (service.Status != ServiceControllerStatus.Running) service.Start();
        await Task.Run(() => service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(60)), cancellationToken);
    }
    private static async Task StopServiceAsync(string name, CancellationToken cancellationToken)
    {
        using var service = new ServiceController(name); service.Refresh();
        if (service.Status != ServiceControllerStatus.Stopped) service.Stop();
        await Task.Run(() => service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(60)), cancellationToken);
    }
}
