using System.Text.RegularExpressions;

namespace DMT.Inventory;

public static class RemotePreflight
{
    /// <summary>Preparation only: fixed read-only WinRM commands; no report-supplied arguments or executable URLs.</summary>
    public static string PowerShell(string hostname)
    {
        if (!Regex.IsMatch(hostname, @"^[A-Za-z0-9][A-Za-z0-9._-]{0,252}$")) throw new InvalidDataException("unsafe_computer_name");
        return "# DMT: read-only preflight. Run on the administrator PC with existing domain credentials.\r\n" +
            "$target = '" + hostname + "'\r\n" + """
            $output = & {
                try {
                    Invoke-Command -ComputerName $target -Authentication Kerberos -ErrorAction Stop -ScriptBlock {
                        $bios = Get-CimInstance Win32_BIOS
                        $system = Get-CimInstance Win32_ComputerSystem
                        $identity = Get-CimInstance Win32_ComputerSystemProduct
                        [pscustomobject]@{Computer=$env:COMPUTERNAME;UUID=$identity.UUID;Manufacturer=$system.Manufacturer;Model=$system.Model;BIOS=$bios.SMBIOSBIOSVersion;Serial=$bios.SerialNumber}
                        Get-CimInstance Win32_VideoController | Select-Object Name,DriverVersion
                        if (Get-Command Get-BitLockerVolume -ErrorAction SilentlyContinue) {
                            Get-BitLockerVolume | Select-Object MountPoint,VolumeStatus,ProtectionStatus,EncryptionPercentage
                        }
                        Get-CimInstance -Namespace root/wmi -ClassName BatteryStatus -ErrorAction SilentlyContinue |
                            Select-Object PowerOnline,Charging,Discharging
                        foreach ($path in @('C:\Program Files\Dell\CommandUpdate\dcu-cli.exe','C:\Program Files (x86)\Dell\CommandUpdate\dcu-cli.exe')) {
                            if (Test-Path -LiteralPath $path) {
                                $signature=Get-AuthenticodeSignature -LiteralPath $path
                                [pscustomobject]@{DellCommandUpdate=$path;Version=(Get-Item -LiteralPath $path).VersionInfo.FileVersion;SignatureStatus=$signature.Status}
                            }
                        }
                    } | Format-List | Out-String -Width 240
                } catch { $_ | Out-String -Width 240 }
            }
            $output | Out-String -Width 240 | Set-Clipboard
            Get-Clipboard
            """;
    }
}
