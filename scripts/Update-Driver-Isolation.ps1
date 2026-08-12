#Requires -RunAsAdministrator
<#
  Rebuild isolation-capable driver, re-sign, stage replace on next reboot.
  Live ZiyeAsterHidFilter.sys is locked while UpperFilters are loaded.
#>
try {
  $OutputEncoding = [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
  if ($Host.Name -eq 'ConsoleHost') { chcp 65001 | Out-Null }
} catch {}

$ErrorActionPreference = "Stop"
$here = $PSScriptRoot
$root = Split-Path -Parent $here

Write-Host "=== Update driver for seat isolation ===" -ForegroundColor Cyan
cmd /c "call D:\APP\VS\Prod\Common7\Tools\VsDevCmd.bat -arch=amd64 -host_arch=amd64 >nul && `"$here\Build-Driver-Manual.cmd`""
if ($LASTEXITCODE -ne 0) { throw "Driver build failed" }

& (Join-Path $here "Sign-And-Install-Driver.ps1")

$sys = Join-Path $root "artifacts\driver\x64\Debug\ZiyeAsterHidFilter.sys"
$dest = Join-Path $env:SystemRoot "System32\drivers\ZiyeAsterHidFilter.sys"
$staged = Join-Path $env:SystemRoot "System32\drivers\ZiyeAsterHidFilter.sys.new"

if (-not (Test-Path $sys)) { throw "Missing signed sys: $sys" }

Copy-Item $sys $staged -Force
Write-Host "Staged new image: $staged"

# Prefer immediate replace; if locked, register PendingFileRenameOperations for next boot.
$replaced = $false
try {
    Copy-Item $staged $dest -Force -ErrorAction Stop
    Remove-Item $staged -Force -ErrorAction SilentlyContinue
    $replaced = $true
    Write-Host "Replaced live SYS immediately." -ForegroundColor Green
} catch {
    Write-Host "Live SYS locked (expected while filter loaded). Scheduling replace on reboot..." -ForegroundColor Yellow

    $kernel32 = @"
using System;
using System.Runtime.InteropServices;
public static class NativeMove {
  [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
  public static extern bool MoveFileEx(string lpExistingFileName, string lpNewFileName, int dwFlags);
  public const int MOVEFILE_REPLACE_EXISTING = 0x1;
  public const int MOVEFILE_DELAY_UNTIL_REBOOT = 0x4;
}
"@
    if (-not ("NativeMove" -as [type])) { Add-Type -TypeDefinition $kernel32 }

    # Delete old on reboot, then rename .new -> final (two-step is more reliable on some builds)
    $ok1 = [NativeMove]::MoveFileEx($dest, $null, [NativeMove]::MOVEFILE_DELAY_UNTIL_REBOOT)
    if (-not $ok1) {
        Write-Warning ("Pending delete old sys failed: " + [Runtime.InteropServices.Marshal]::GetLastWin32Error())
    }
    $ok2 = [NativeMove]::MoveFileEx($staged, $dest, ([NativeMove]::MOVEFILE_REPLACE_EXISTING -bor [NativeMove]::MOVEFILE_DELAY_UNTIL_REBOOT))
    if (-not $ok2) {
        throw ("Pending rename failed: " + [Runtime.InteropServices.Marshal]::GetLastWin32Error())
    }
    Write-Host "PendingFileRename registered: .sys.new -> ZiyeAsterHidFilter.sys on reboot" -ForegroundColor Green
}

Write-Host ""
Write-Host "REBOOT required, then:" -ForegroundColor Yellow
Write-Host "  1. .\Verify-Passthrough.ps1   (filter must be FIRST before kbdclass/mouclass)"
Write-Host "     If WRONG ORDER: .\Fix-UpperFilters-Order.ps1 then reboot again"
Write-Host "  2. .\Install-Service.ps1"
Write-Host "  3. Run ..\artifacts\panel\ZiyeAster.Panel.exe"
Write-Host "  4. Assign each device to seat 1/2 -> 应用归属"
Write-Host "  5. Switch-user login zwd, switch back, then 启用"
if (-not $replaced) {
    Write-Host ""
    Write-Host "Now reboot:  shutdown /r /t 0" -ForegroundColor Cyan
}
