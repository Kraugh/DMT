#requires -Version 5.1
[CmdletBinding()]
param(
    [string]$InstallationRoot = (Join-Path $env:ProgramData 'DMT'),
    [string]$BackupRoot = (Join-Path $env:ProgramData 'DMT\Backups')
)
$ErrorActionPreference = 'Stop'
$caller = [Security.Principal.WindowsIdentity]::GetCurrent()
try {
    $principal = New-Object Security.Principal.WindowsPrincipal($caller)
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Open PowerShell as administrator before backing up DMT' }
} finally { $caller.Dispose() }
if (-not ('DmtOnlineBackup' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
public static class DmtOnlineBackup {
    const string Library="winsqlite3.dll";
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)]string name,out IntPtr db,int flags,IntPtr vfs);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_close(IntPtr db);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_busy_timeout(IntPtr db,int milliseconds);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] static extern IntPtr sqlite3_backup_init(IntPtr dest,[MarshalAs(UnmanagedType.LPUTF8Str)]string destName,IntPtr source,[MarshalAs(UnmanagedType.LPUTF8Str)]string sourceName);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_backup_step(IntPtr backup,int pages);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_backup_finish(IntPtr backup);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_backup_remaining(IntPtr backup);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_backup_pagecount(IntPtr backup);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_prepare_v2(IntPtr db,[MarshalAs(UnmanagedType.LPUTF8Str)]string sql,int length,out IntPtr statement,IntPtr tail);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_step(IntPtr statement);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] static extern IntPtr sqlite3_column_text(IntPtr statement,int column);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_finalize(IntPtr statement);
    static string Scalar(IntPtr db,string sql) {
        IntPtr statement=IntPtr.Zero;
        try {
            if(sqlite3_prepare_v2(db,sql,-1,out statement,IntPtr.Zero)!=0)throw new Exception("backup_query_failed");
            int rc=sqlite3_step(statement);
            if(rc==101)return null;
            if(rc!=100)throw new Exception("backup_query_step_failed:"+rc);
            return Marshal.PtrToStringAnsi(sqlite3_column_text(statement,0));
        } finally {if(statement!=IntPtr.Zero)sqlite3_finalize(statement);}
    }
    public static string[] Run(string source,string destination) {
        IntPtr input=IntPtr.Zero,output=IntPtr.Zero,backup=IntPtr.Zero;
        var timer=Stopwatch.StartNew();long lastProgress=-5000;
        try {
            // Read-only source. Do not initialize/migrate DMT or checkpoint its live database.
            int rc=sqlite3_open_v2(source,out input,1,IntPtr.Zero);
            if(rc!=0)throw new Exception("backup_source_open_failed:"+rc);
            string version=Scalar(input,"PRAGMA user_version");
            if(version!="1"&&version!="2")throw new Exception("unsupported_database_version:"+version);
            rc=sqlite3_open_v2(destination,out output,6,IntPtr.Zero);
            if(rc!=0)throw new Exception("backup_destination_open_failed:"+rc);
            sqlite3_busy_timeout(input,1000);sqlite3_busy_timeout(output,1000);
            backup=sqlite3_backup_init(output,"main",input,"main");
            if(backup==IntPtr.Zero)throw new Exception("backup_init_failed");
            do {
                if(timer.Elapsed>TimeSpan.FromMinutes(30))throw new Exception("backup_timeout");
                rc=sqlite3_backup_step(backup,256);
                if(timer.ElapsedMilliseconds-lastProgress>=5000) {
                    Console.Error.WriteLine("SQLite backup: "+(sqlite3_backup_pagecount(backup)-sqlite3_backup_remaining(backup))+"/"+sqlite3_backup_pagecount(backup)+" pages; "+timer.Elapsed.TotalSeconds.ToString("F0")+" seconds");lastProgress=timer.ElapsedMilliseconds;
                }
                if(rc==5||rc==6)Thread.Sleep(100);
                else if(rc!=0&&rc!=101)throw new Exception("backup_copy_failed:"+rc);
            }while(rc!=101);
            rc=sqlite3_backup_finish(backup);backup=IntPtr.Zero;
            if(rc!=0)throw new Exception("backup_finish_failed:"+rc);
            Console.Error.WriteLine("Verifying SQLite integrity and inventory counts...");
            if(Scalar(output,"PRAGMA integrity_check")!="ok")throw new Exception("backup_integrity_failed");
            if(Scalar(output,"PRAGMA foreign_key_check")!=null)throw new Exception("backup_foreign_keys_failed");
            if(Scalar(output,"PRAGMA user_version")!=version)throw new Exception("backup_schema_mismatch");
            return new[]{version,Scalar(output,"SELECT count(*) FROM assets"),Scalar(output,"SELECT count(*) FROM snapshots"),Scalar(output,"SELECT count(*) FROM software")};
        } finally {
            if(backup!=IntPtr.Zero)sqlite3_backup_finish(backup);
            if(output!=IntPtr.Zero)sqlite3_close(output);
            if(input!=IntPtr.Zero)sqlite3_close(input);
        }
    }
}
'@
}
$InstallationRoot = [IO.Path]::GetFullPath($InstallationRoot)
$BackupRoot = [IO.Path]::GetFullPath($BackupRoot)
foreach ($relative in @('config','caddy','keys')) {
    $protectedTree = [IO.Path]::GetFullPath((Join-Path $InstallationRoot $relative)).TrimEnd('\')
    if ($BackupRoot.TrimEnd('\').Equals($protectedTree,[StringComparison]::OrdinalIgnoreCase) -or
        $BackupRoot.StartsWith($protectedTree+'\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Backup destination cannot be inside configuration or keys' }
}
$runtime = Join-Path $InstallationRoot 'config\runtime.json'
$settings = Get-Content -LiteralPath $runtime -Raw | ConvertFrom-Json
if ([string]::IsNullOrWhiteSpace($settings.'Dmt:Database')) { throw 'Installed database is not configured' }
$source = [IO.Path]::GetFullPath($settings.'Dmt:Database')
if (-not (Test-Path -LiteralPath $source -PathType Leaf)) { throw 'Installed database is absent' }
# Refuse redirected paths: backups contain credentials and certificate material.
foreach ($candidate in @($BackupRoot, $InstallationRoot, (Split-Path -Parent $source))) {
    $current = $candidate
    while ($current) {
        if ((Test-Path -LiteralPath $current) -and ((Get-Item -LiteralPath $current -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Reparse directories are not supported' }
        $parent = Split-Path -Parent $current
        if ($parent -eq $current) { break }; $current = $parent
    }
}
if ((Get-Item -LiteralPath $source -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Reparse database is not supported' }
$drive = New-Object IO.DriveInfo ([IO.Path]::GetPathRoot($BackupRoot))
if ($drive.AvailableFreeSpace -lt ((Get-Item -LiteralPath $source).Length * 2 + 512MB)) { throw 'Insufficient free space for backup and verification' }
$folder = Join-Path $BackupRoot ('before-upgrade-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($folder)
$acl = New-Object Security.AccessControl.DirectorySecurity
$acl.SetAccessRuleProtection($true, $false)
foreach ($sid in @('S-1-5-18','S-1-5-32-544')) {
    $identity = New-Object Security.Principal.SecurityIdentifier($sid)
    $rule = New-Object Security.AccessControl.FileSystemAccessRule($identity, 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow')
    $acl.AddAccessRule($rule)
}
Set-Acl -LiteralPath $folder -AclObject $acl
$destination = Join-Path $folder 'inventory.sqlite'
try {
    # Reserve a new path; a prior backup is never overwritten.
    $reserved = [IO.File]::Open($destination, [IO.FileMode]::CreateNew); $reserved.Dispose()
    $counts = [DmtOnlineBackup]::Run($source, $destination)
    foreach ($relative in @('config','caddy','keys','installation-manifest.json')) {
        $path = Join-Path $InstallationRoot $relative
        if (-not (Test-Path -LiteralPath $path)) { continue }
        if ((Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Reparse configuration is not supported' }
        if (Test-Path -LiteralPath $path -PathType Container) {
            if (Get-ChildItem -LiteralPath $path -Recurse -Force | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }) { throw 'Reparse configuration child is not supported' }
        }
        Copy-Item -LiteralPath $path -Destination $folder -Recurse -Force
    }
    $result = [ordered]@{
        State = 'verified'; Computer = $env:COMPUTERNAME; CompletedAt = [DateTimeOffset]::UtcNow.ToString('O')
        Source = $source; Backup = $destination; Schema = [int]$counts[0]
        Assets = [long]$counts[1]; Snapshots = [long]$counts[2]; SoftwareRows = [long]$counts[3]
        SHA256 = (Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash
        Integrity = 'ok'; ForeignKeys = 'ok'
    }
    $result | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $folder 'backup-result.json') -Encoding UTF8
    $result | ConvertTo-Json
} catch {
    @{ State='failed'; Error=$_.Exception.Message } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $folder 'backup-failed.json') -Encoding UTF8
    throw
}
