using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using DMT.Inventory;
using DMT.Setup.Services;

var assertions = 0;
assertions += InstallationProgressTests.Run();
void Check(bool value, string name) { if (!value) throw new Exception(name); assertions++; }
var credential = LocalAdminCredential.Create("test-admin", "Synthetic-password-123!");
Check(credential.Verify("TEST-ADMIN", "Synthetic-password-123!"), "password_case_insensitive_username");
Check(!credential.Verify("test-admin", "wrong"), "wrong_password");
Check(!credential.Verify("other", "Synthetic-password-123!"), "wrong_username");
Check(LocalAdminCredential.Create("test-admin", "Synthetic-password-123!").Salt != credential.Salt, "random_password_salt");
Check(!(credential with { Hash = "invalid" }).Verify("test-admin", "Synthetic-password-123!"), "invalid_hash_rejected");
Check(LocalAdminCredential.Create("test-admin", "Eight123").Verify("test-admin", "Eight123"), "eight_character_local_password");
var shortPasswordRejected = false;
try { LocalAdminCredential.Create("test-admin", "Seven12"); } catch (ArgumentException) { shortPasswordRejected = true; }
Check(shortPasswordRejected, "seven_character_password_rejected");
var folder = Path.Combine(Path.GetTempPath(), "DMT-setup-tests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(folder); Console.WriteLine("temporary_directory=" + folder);
Process? backend = null;
Process? inventoryBackend = null;
Task<string>? capturedOut = null, capturedError = null;
var testFailed = true;
try
{
    await UpdateCheckTests.RunAsync(folder,Check);
    await InstallationReadinessTests.RunAsync(Check);
    if(args.Length>2)await WorkerIntegrationTests.RunAsync(args[2],folder,Check);
    Check(LocalServiceDeployment.Contained(folder, @"Service\app.exe").StartsWith(folder), "payload_containment");
    foreach (var path in new[] { @"..\escape.exe", @"C:\escape.exe" })
    {
        var rejected = false;
        try { LocalServiceDeployment.Contained(folder, path); } catch (InvalidDataException) { rejected = true; }
        Check(rejected, "unsafe_payload_path");
    }
    if (args.Length < 2) throw new ArgumentException("Supply web host DLL and Caddy executable for HTTPS integration verification");
    await CaddyShutdownTests.RunAsync(args[1],folder,Check);
    int FreePort() { var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); var port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop(); return port; }
    var https = FreePort(); var http = FreePort(); while (http == https) http = FreePort();
    var inventoryHttp = FreePort(); while(inventoryHttp==http||inventoryHttp==https)inventoryHttp=FreePort();
    var db = Path.Combine(folder, "dmt.sqlite"); _ = new InventoryStore(db);
    var admin = Path.Combine(folder, "admin.json"); File.WriteAllText(admin, JsonSerializer.Serialize(credential));
    var caddy = Path.Combine(folder, "Caddyfile");
    File.WriteAllText(caddy,LocalServiceDeployment.ServerCaddyConfiguration(https,inventoryHttp,http));
    var operations = new OperationsStore(Path.Combine(folder,"operations"));
    var source=Path.Combine(folder,"source");Directory.CreateDirectory(source);
    operations.Save(new OperationsSettings(db,source,AutomaticUpdateCheck:false));
    var inventoryRuntime=Path.Combine(folder,"inventory-runtime.json");
    File.WriteAllText(inventoryRuntime,JsonSerializer.Serialize(new Dictionary<string,string>{["Dmt:Installed"]="true",["Dmt:CaddyEnabled"]="false",["Dmt:Database"]=db,["Dmt:AdminFile"]=admin,["Dmt:Instance"]="synthetic-test",["urls"]=$"http://127.0.0.1:{inventoryHttp}"}));
    var inventoryStart=new ProcessStartInfo(args[0].EndsWith(".exe",StringComparison.OrdinalIgnoreCase)?Path.GetFullPath(args[0]):"dotnet"){UseShellExecute=false,CreateNoWindow=true};
    if(!args[0].EndsWith(".exe",StringComparison.OrdinalIgnoreCase))inventoryStart.ArgumentList.Add(Path.GetFullPath(args[0]));
    inventoryStart.ArgumentList.Add("--Dmt:RuntimeConfig="+inventoryRuntime);
    inventoryBackend=Process.Start(inventoryStart)??throw new Exception("inventory_host_launch");
    var runtime = Path.Combine(folder, "runtime.json");
    File.WriteAllText(runtime, JsonSerializer.Serialize(new Dictionary<string, string>
    {
        ["Dmt:Installed"]="true",["Dmt:Role"]="control",["Dmt:OperationsRoot"]=operations.Root,["Dmt:Database"]=db,["Dmt:AdminFile"]=admin,["Dmt:Instance"]="synthetic-test",
        ["Dmt:CaddyExecutable"]=Path.GetFullPath(args[1]),["Dmt:CaddyConfig"]=caddy,["Dmt:CaddyStorage"]=folder,["urls"]=$"http://127.0.0.1:{http}"
    }));
    var executableHost = args[0].EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
    var start = new ProcessStartInfo(executableHost ? Path.GetFullPath(args[0]) : "dotnet") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
    if (!executableHost) start.ArgumentList.Add(Path.GetFullPath(args[0]));
    start.ArgumentList.Add("--Dmt:RuntimeConfig=" + runtime);
    backend = Process.Start(start) ?? throw new Exception("test_backend_launch");
    var stdout = backend.StandardOutput.ReadToEndAsync(); var stderr = backend.StandardError.ReadToEndAsync();
    capturedOut = stdout; capturedError = stderr;
    var rootPath = Path.Combine(folder, "caddy", "pki", "authorities", "local", "root.crt");
    var deadline = DateTime.UtcNow.AddSeconds(45);
    while (!File.Exists(rootPath) && DateTime.UtcNow < deadline && !backend.HasExited) await Task.Delay(200);
    if (!File.Exists(rootPath)) throw new Exception("test_caddy_start_failed: " + (backend.HasExited ? await stdout + await stderr : "timeout"));
    using var root = X509CertificateLoader.LoadCertificateFromFile(rootPath);
    using var handler = new HttpClientHandler { AllowAutoRedirect = false, CookieContainer = new CookieContainer() };
    handler.ServerCertificateCustomValidationCallback = (_, certificate, presentedChain, errors) =>
    {
        if (certificate == null || errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch)) return false;
        using var chain = new X509Chain(); chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(root); chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        if (presentedChain != null) foreach (var element in presentedChain.ChainElements) chain.ChainPolicy.ExtraStore.Add(element.Certificate);
        return chain.Build(certificate);
    };
    using var client = new HttpClient(handler) { BaseAddress = new Uri($"https://localhost:{https}"), Timeout = TimeSpan.FromSeconds(10) };
    HttpResponseMessage? loginPage = null;
    while (DateTime.UtcNow < deadline)
    {
        try { loginPage = await client.GetAsync("/login"); if (loginPage.IsSuccessStatusCode) break; loginPage.Dispose(); }
        catch (HttpRequestException) { }
        await Task.Delay(200);
    }
    Check(loginPage?.StatusCode == HttpStatusCode.OK, "real_caddy_https_login_page: " + loginPage?.StatusCode); loginPage?.Dispose();
    await LocalServiceDeployment.WaitForReadyAsync(client,new Uri($"https://localhost:{https}"),"synthetic-test",GitHubUpdates.CurrentVersion,CancellationToken.None);
    Check(true,"login_and_inventory_readiness_through_real_https");
    Check((await client.GetAsync("/api/systems")).StatusCode == HttpStatusCode.Unauthorized, "inventory_api_requires_login");
    Check((await client.GetAsync("/api/admin/status")).StatusCode==HttpStatusCode.Unauthorized,"admin_requires_authentication");
    Check((await client.GetAsync("/api/warranties")).StatusCode==HttpStatusCode.Unauthorized,"warranties_require_login");
    Check((await client.GetAsync("/warranties")).StatusCode==HttpStatusCode.Found,"warranty_page_requires_login");
    Check((await client.GetByteArrayAsync("/favicon.ico")).Length>100,"dashboard_favicon_available");
    Check((await client.GetAsync("/")).StatusCode == HttpStatusCode.Found, "dashboard_redirects_to_login");
    Check((await client.PostAsJsonAsync("/auth/login", new { username="test-admin", password="Synthetic-password-123!" })).StatusCode == HttpStatusCode.BadRequest, "login_csrf_required");
    async Task<string> Token()
    { using var json = JsonDocument.Parse(await client.GetStringAsync("/auth/token")); return json.RootElement.GetProperty("token").GetString()!; }
    var token = await Token();
    using var request = new HttpRequestMessage(HttpMethod.Post, "/auth/login") { Content = JsonContent.Create(new { username="test-admin", password="Synthetic-password-123!" }) };
    request.Headers.Add("X-DMT-CSRF", token);
    using var response = await client.SendAsync(request);
    Check(response.StatusCode == HttpStatusCode.OK, "login_through_https");
    Check(response.Headers.GetValues("Set-Cookie").Any(v => v.Contains("__Host-DMT=") && v.Contains("secure") && v.Contains("httponly")), "secure_auth_cookie");
    Check((await client.GetAsync("/api/systems")).StatusCode == HttpStatusCode.OK, "authenticated_inventory_api");
    Check((await client.GetAsync("/admin")).StatusCode==HttpStatusCode.OK,"authenticated_admin_page");
    Check((await client.PostAsJsonAsync("/api/admin/settings",new{})).StatusCode==HttpStatusCode.BadRequest,"admin_settings_require_csrf");
    async Task<HttpResponseMessage> Post(string url,object value)
    {var message=new HttpRequestMessage(HttpMethod.Post,url){Content=JsonContent.Create(value)};message.Headers.Add("X-DMT-CSRF",await Token());return await client.SendAsync(message);}
    var warrantyStore=new InventoryStore(db);
    var warrantyRaw=JsonSerializer.SerializeToUtf8Bytes(new{schemaVersion="1.0",snapshotId="https-warranty",collectedAt="2026-12-03T10:00:00Z",device=new{status="ok",data=new{manufacturer="Dell Inc.",systemUuid="eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee",biosSerialNumber="TAG0002",hostname="HTTPS-WARRANTY"}}});
    warrantyStore.Import(warrantyRaw,"local","site","fixture.json");
    var warrantyChange=new[]{new WarrantyChange("TAG0002","Supplier fixture",DateTimeOffset.UtcNow,[new("hardware","Hardware support","2025-01-01","2027-01-01")])};
    Check((await client.GetAsync("/warranties")).StatusCode==HttpStatusCode.OK,"warranty_page_authenticated");
    Check((await client.PostAsJsonAsync("/api/admin/warranties/observations",warrantyChange)).StatusCode==HttpStatusCode.BadRequest,"warranty_write_requires_csrf");
    Check((await Post("/api/admin/warranties/observations",warrantyChange)).StatusCode==HttpStatusCode.OK,"warranty_write_through_control");
    var warrantyRows=await client.GetFromJsonAsync<WarrantyRow[]>("/api/warranties");
    Check(warrantyRows is{Length:1}&&warrantyRows[0].Source=="Supplier fixture","warranty_read_through_inventory");
    Check((await Post("/api/admin/warranties/observations",new[]{warrantyChange[0] with{ServiceTag="UNKNOWN"}})).StatusCode==HttpStatusCode.BadRequest,"warranty_unknown_tag_rejected");
    Check((await Post("/api/admin/warranties/decision",new{assetId=warrantyRows![0].AssetId,decision="replace"})).StatusCode==HttpStatusCode.OK,"warranty_plan_decision");
    Check((await client.GetStringAsync("/api/warranties.csv")).Contains("TAG0002"),"warranty_export_contains_service_tag");
    Check((await client.GetStringAsync("/api/warranty-tags.csv")).Contains("TAG0002"),"dell_tag_export");
    Check((await Post("/api/admin/service",new{action="cmd.exe"})).StatusCode==HttpStatusCode.BadRequest,"admin_rejects_arbitrary_service_command");
    Check((await Post("/api/admin/service",new{action="stop"})).StatusCode==HttpStatusCode.Conflict,"admin_cannot_control_unmanaged_service");
    Check((await Post("/api/admin/settings",new{source,dailyTime="25:90",scheduleEnabled=true,updateChannel="stable",automaticUpdateCheck=false})).StatusCode==HttpStatusCode.BadRequest,"invalid_schedule_rejected");
    Check((await Post("/api/admin/settings",new{source,database="ignored.sqlite",dailyTime="13:00",scheduleEnabled=true,updateChannel="stable",automaticUpdateCheck=false})).StatusCode==HttpStatusCode.OK&&operations.Read().Database==db,"web_settings_preserve_database_identity");
    Check((await Post("/api/admin/password",new{currentPassword="incorrect",newPassword="Eight123"})).StatusCode==HttpStatusCode.BadRequest,"password_change_requires_current_password");
    using var logout = new HttpRequestMessage(HttpMethod.Post, "/auth/logout"); logout.Headers.Add("X-DMT-CSRF", await Token());
    Check((await client.SendAsync(logout)).StatusCode == HttpStatusCode.OK, "csrf_protected_logout");
    Check((await client.GetAsync("/api/systems")).StatusCode == HttpStatusCode.Unauthorized, "logout_revokes_session");
    Check((await Post("/auth/login",new{username="test-admin",password="Synthetic-password-123!"})).StatusCode==HttpStatusCode.OK,"login_again_for_password_change");
    Check((await Post("/api/admin/password",new{currentPassword="Synthetic-password-123!",newPassword="Eight123"})).StatusCode==HttpStatusCode.OK,"web_password_change");
    Check((await client.GetAsync("/api/admin/status")).StatusCode==HttpStatusCode.Unauthorized,"password_change_revokes_existing_session");
    Check((await Post("/auth/login",new{username="test-admin",password="Eight123"})).StatusCode==HttpStatusCode.OK,"new_password_works_without_host_restart");
    inventoryBackend.Kill(entireProcessTree:true);await inventoryBackend.WaitForExitAsync();
    Check((await client.GetAsync("/api/systems")).StatusCode==HttpStatusCode.BadGateway,"stopped_inventory_reports_unavailable");
    Check((await client.GetAsync("/health/inventory")).StatusCode==HttpStatusCode.BadGateway,"readiness_probes_inventory_not_control");
    Check((await client.GetAsync("/api/admin/status")).StatusCode==HttpStatusCode.OK,"administration_survives_stopped_inventory");
    backend.Kill(entireProcessTree: false); await backend.WaitForExitAsync();
    var childStopped = false;
    for (var i=0;i<30;i++)
    {
        using var socket = new TcpClient();
        try { await socket.ConnectAsync(IPAddress.Loopback, https); await Task.Delay(100); }
        catch (SocketException) { childStopped = true; break; }
    }
    Check(childStopped, "caddy_owned_job_stops_on_parent_crash");
    testFailed = false;
    Console.WriteLine("PASS setup assertions=" + assertions);
}
finally
{
    if (backend != null) { if (!backend.HasExited) { backend.Kill(entireProcessTree: true); await backend.WaitForExitAsync(); } backend.Dispose(); }
    if (inventoryBackend != null) { if(!inventoryBackend.HasExited){inventoryBackend.Kill(entireProcessTree:true);await inventoryBackend.WaitForExitAsync();}inventoryBackend.Dispose(); }
    if (testFailed) { if (capturedOut != null) Console.WriteLine(await capturedOut); if (capturedError != null) Console.WriteLine(await capturedError); }
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    if (!Path.GetFullPath(folder).StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(folder).StartsWith("DMT-setup-tests-")) throw new Exception("unsafe_test_cleanup");
    Directory.Delete(folder, recursive: true); Console.WriteLine("temporary_directory_removed=" + folder);
}
