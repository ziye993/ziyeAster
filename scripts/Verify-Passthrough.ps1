#Requires -RunAsAdministrator
<# Post-reboot check: filter present and passthrough presumed OK if input works. #>

try {
  $OutputEncoding = [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
  if ($Host.Name -eq 'ConsoleHost') { chcp 65001 | Out-Null }
} catch {}

$ErrorActionPreference = "Continue"
Write-Host "=== Verify Passthrough ===" -ForegroundColor Cyan

$svc = Get-Service ZiyeAsterHidFilter -ErrorAction SilentlyContinue
if (-not $svc) { Write-Host "FAIL: service ZiyeAsterHidFilter missing" -ForegroundColor Red }
else { Write-Host "Service: $($svc.Status) / $($svc.StartType)" }

$sys = Join-Path $env:SystemRoot "System32\drivers\ZiyeAsterHidFilter.sys"
Write-Host "SYS exists: $(Test-Path $sys)"

$guidLabels = @{
    "{4D36E96B-E325-11CE-BFC1-08002BE10318}" = "Keyboard"
    "{4D36E96F-E325-11CE-BFC1-08002BE10318}" = "Mouse"
}
foreach ($guid in $guidLabels.Keys) {
    $uf = (Get-ItemProperty "HKLM:\SYSTEM\CurrentControlSet\Control\Class\$guid" -Name UpperFilters -EA SilentlyContinue).UpperFilters
    $list = @()
    if ($null -ne $uf) {
        if ($uf -is [string]) { $list = @($uf) } else { $list = @($uf) }
    }
    $joined = if ($list.Count -eq 0) { "(none)" } else { ($list -join ",") }
    $has = $list -contains "ZiyeAsterHidFilter"
    $orderOk = $has -and ($list[0] -eq "ZiyeAsterHidFilter")
    $tag = if (-not $has) { "[MISSING]" }
           elseif (-not $orderOk) { "[WRONG ORDER - filter must be FIRST; run Fix-UpperFilters-Order.ps1]" }
           else { "[OK order]" }
    $color = if ($orderOk) { "Green" } elseif ($has) { "Yellow" } else { "Red" }
    Write-Host ("UpperFilters {0} ({1}): {2} {3}" -f $guidLabels[$guid], $guid, $joined, $tag) -ForegroundColor $color
}

$wdfKey = "HKLM:\SYSTEM\CurrentControlSet\Services\ZiyeAsterHidFilter\Parameters\Wdf"
if (Test-Path $wdfKey) {
    $ver = (Get-ItemProperty $wdfKey -Name KmdfLibraryVersion -EA SilentlyContinue).KmdfLibraryVersion
    Write-Host "KMDF bind: KmdfLibraryVersion=$ver" -ForegroundColor Green
} else {
    Write-Host "KMDF bind: MISSING Parameters\Wdf (this bricks input!)" -ForegroundColor Red
}

if (-not ("ZiyeAsterNative" -as [type])) {
    Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class ZiyeAsterNative {
  [DllImport("kernel32", CharSet=CharSet.Unicode, SetLastError=true)]
  public static extern IntPtr CreateFileW(string n, uint a, uint s, IntPtr p, uint c, uint f, IntPtr t);
  [DllImport("kernel32", SetLastError=true)] public static extern bool CloseHandle(IntPtr h);
}
"@
}

# GENERIC_READ|GENERIC_WRITE = 0xC0000000 (must build as UInt32; PS hex literals are signed)
$access = [Convert]::ToUInt32("C0000000", 16)
$share  = [Convert]::ToUInt32("00000003", 16)
$disp   = [Convert]::ToUInt32("00000003", 16) # OPEN_EXISTING
$flags  = [Convert]::ToUInt32("00000000", 16)
$h = [ZiyeAsterNative]::CreateFileW("\\.\ZiyeAsterControl", $access, $share, [IntPtr]::Zero, $disp, $flags, [IntPtr]::Zero)
if ($h -eq [IntPtr]::Zero -or $h -eq [IntPtr]::new(-1)) {
    Write-Host "Control device: NOT openable (err=$([Runtime.InteropServices.Marshal]::GetLastWin32Error()))" -ForegroundColor Yellow
} else {
    Write-Host "Control device: OK" -ForegroundColor Green
    [ZiyeAsterNative]::CloseHandle($h) | Out-Null
}

Write-Host ""
Write-Host "Manual gate: keyboard+mouse fully working = passthrough PASS."
