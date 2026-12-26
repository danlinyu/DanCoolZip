using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace DanCoolZip;

internal static class NativeExplorer
{
    // The personal build uses a loose package with an external location.
    // Never change Developer Mode, certificate trust or execution policy.
    internal static string? Update(string? executable)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return null;
        const string fallback = "The classic menu is available under Show more options. ";
        string? folder = executable == null ? null : Path.GetDirectoryName(executable);
        if (folder != null)
        {
            if (!File.Exists(Path.Combine(folder, "DanCoolZip.Shell.dll")) ||
                !File.Exists(Path.Combine(folder, "AppxManifest.xml")) ||
                !File.Exists(Path.Combine(folder, "DanCoolZip.png")))
                return fallback + "This build does not include the Windows 11 extension.";
            if (new Uri(folder).IsUnc)
                return fallback + "The Windows 11 extension needs a local installation.";
            if (Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock",
                "AllowDevelopmentWithoutDevLicense", 0) is not 1)
                return fallback + "The unsigned Windows 11 extension needs Developer Mode.";
        }

        const string script = """
            $ErrorActionPreference = 'Stop'
            $path = $env:DCZ_APP_FOLDER
            $package = Get-AppxPackage -Name 'DanCoolZip.Explorer' |
                Where-Object { $_.Publisher -eq 'CN=DanCoolZip' -and $_.IsDevelopmentMode }
            if ($package -and $package.InstallLocation -eq $path -and $package.Status -eq 'Ok') { exit 0 }
            if ($package) {
                Remove-AppxPackage -Package $package.PackageFullName -PreserveApplicationData
            }
            if ($path) {
                try {
                    Add-AppxPackage -Register -ExternalLocation $path -Path (Join-Path $path 'AppxManifest.xml')
                } catch {
                    if ($package) {
                        $prior = $package.InstallLocation
                        Add-AppxPackage -Register -ExternalLocation $prior -Path (Join-Path $prior 'AppxManifest.xml')
                    }
                    throw
                }
                $installed = Get-AppxPackage -Name 'DanCoolZip.Explorer' |
                    Where-Object { $_.Publisher -eq 'CN=DanCoolZip' -and $_.InstallLocation -eq $path -and $_.Status -eq 'Ok' }
                if (!$installed) { throw 'Windows could not verify the Explorer extension.' }
            }
            """;
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Environment.SystemDirectory,
            RedirectStandardError = true,
            ArgumentList = { "-NoProfile", "-NonInteractive", "-Command", script }
        };
        start.Environment["DCZ_APP_FOLDER"] = folder;
        try
        {
            using var process = Process.Start(start)!;
            var errors = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(180000))
            {
                process.Kill();
                return "Windows timed out while updating the Explorer menu. Check the menu before trying again.";
            }
            if (process.ExitCode == 0) return null;
            return (folder != null ? fallback : "") + "Windows could not update the Windows 11 menu. " +
                errors.GetAwaiter().GetResult().Split('\n')[0].Trim();
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            return (folder != null ? fallback : "") + ex.Message;
        }
    }
}
