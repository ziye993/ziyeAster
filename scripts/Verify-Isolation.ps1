#Requires -RunAsAdministrator
<#
  After Enable: confirm divert is actually happening.
  Move/click the seat-2 mouse (or type on seat-2 keyboard) while this runs.

  Uses raw DeviceIoControl (no ZiyeAster.Shared.dll) so Windows PowerShell 5.1 works.
#>
param([int]$Seconds = 12)

try {
  $OutputEncoding = [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
  if ($Host.Name -eq 'ConsoleHost') { chcp 65001 | Out-Null }
} catch {}

$ErrorActionPreference = "Stop"

if (-not ("ZiyeAsterVerifyNative" -as [type])) {
    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class ZiyeAsterVerifyNative {
  [DllImport("kernel32", CharSet=CharSet.Unicode, SetLastError=true)]
  public static extern IntPtr CreateFileW(string n, uint a, uint s, IntPtr p, uint c, uint f, IntPtr t);
  [DllImport("kernel32", SetLastError=true)]
  public static extern bool DeviceIoControl(IntPtr h, uint code, byte[] inBuf, int inLen, byte[] outBuf, int outLen, out int ret, IntPtr ov);
  [DllImport("kernel32", SetLastError=true)]
  public static extern bool CloseHandle(IntPtr h);

  public static uint Ctl(uint fn) {
    // FILE_DEVICE 0x8371, METHOD_BUFFERED, FILE_ANY_ACCESS
    return (0x8371u << 16) | (fn << 2);
  }
}
"@
}

function Open-Control {
    $access = [Convert]::ToUInt32("C0000000", 16) # GENERIC_READ|WRITE
    $share  = [Convert]::ToUInt32("00000003", 16)
    $disp   = [Convert]::ToUInt32("00000003", 16) # OPEN_EXISTING
    $h = [ZiyeAsterVerifyNative]::CreateFileW("\\.\ZiyeAsterControl", $access, $share, [IntPtr]::Zero, $disp, 0, [IntPtr]::Zero)
    if ($h -eq [IntPtr]::Zero -or $h -eq [IntPtr]::new(-1)) {
        throw "Cannot open \\.\ZiyeAsterControl (err=$([Runtime.InteropServices.Marshal]::GetLastWin32Error())). Is filter loaded?"
    }
    return $h
}

function Get-Version([IntPtr]$h) {
    $buf = New-Object byte[] 8
    $ret = 0
    $ok = [ZiyeAsterVerifyNative]::DeviceIoControl($h, [ZiyeAsterVerifyNative]::Ctl(0x800), $null, 0, $buf, $buf.Length, [ref]$ret, [IntPtr]::Zero)
    if (-not $ok) { throw "GET_VERSION failed err=$([Runtime.InteropServices.Marshal]::GetLastWin32Error())" }
    return [pscustomobject]@{
        Major = [BitConverter]::ToUInt32($buf, 0)
        Minor = [BitConverter]::ToUInt32($buf, 4)
    }
}

function Get-Stats([IntPtr]$h) {
    # ZIYEASTER_STATS pack(1): 5*ULONG + UCHAR + 3 pad + ULONG = 28
    $buf = New-Object byte[] 28
    $ret = 0
    $ok = [ZiyeAsterVerifyNative]::DeviceIoControl($h, [ZiyeAsterVerifyNative]::Ctl(0x804), $null, 0, $buf, $buf.Length, [ref]$ret, [IntPtr]::Zero)
    if (-not $ok -or $ret -lt 24) {
        throw "GET_STATS failed err=$([Runtime.InteropServices.Marshal]::GetLastWin32Error()) (need driver 0.2+). Reboot after Prepare-Isolation?"
    }
    return [pscustomobject]@{
        FilterDeviceCount  = [BitConverter]::ToUInt32($buf, 0)
        ConnectHookedCount = [BitConverter]::ToUInt32($buf, 4)
        DivertEnqueueCount = [BitConverter]::ToUInt32($buf, 8)
        PassthroughCount   = [BitConverter]::ToUInt32($buf, 12)
        LookupMissCount    = [BitConverter]::ToUInt32($buf, 16)
        PolicyEnabled      = ($buf[20] -ne 0)
        MappingCount       = [BitConverter]::ToUInt32($buf, 24)
    }
}

function Write-Stats($label, $s) {
    Write-Host ("{0}  filters={1} hooked={2} divert={3} pass={4} miss={5} enabled={6} maps={7}" -f `
        $label, $s.FilterDeviceCount, $s.ConnectHookedCount, $s.DivertEnqueueCount, `
        $s.PassthroughCount, $s.LookupMissCount, $s.PolicyEnabled, $s.MappingCount)
}

$h = Open-Control
try {
    $ver = Get-Version $h
    Write-Host ("Driver version: {0}.{1} (need >= 0.3 for mouse sibling/VID match)" -f $ver.Major, $ver.Minor)
    if ($ver.Major -eq 0 -and $ver.Minor -lt 3) {
        Write-Host "OLD DRIVER still loaded. Run Prepare-Isolation.ps1 and REBOOT." -ForegroundColor Red
        exit 3
    }

    $before = Get-Stats $h
    Write-Stats "BEFORE" $before

    if ($before.ConnectHookedCount -eq 0) {
        Write-Host "FAIL: CONNECT not hooked. UpperFilters order wrong or no reboot after install." -ForegroundColor Red
        Write-Host "Fix: .\Fix-UpperFilters-Order.ps1 then reboot"
        exit 2
    }

    if (-not $before.PolicyEnabled) {
        Write-Host "Policy not enabled yet — Enable in panel first, then re-run this script." -ForegroundColor Yellow
    }

    Write-Host ""
    Write-Host ">>> Now move the SEAT-2 mouse / type on SEAT-2 keyboard for $Seconds seconds..." -ForegroundColor Cyan
    Start-Sleep -Seconds $Seconds

    $after = Get-Stats $h
    Write-Stats "AFTER " $after

    $delta = [int64]$after.DivertEnqueueCount - [int64]$before.DivertEnqueueCount
    if ($delta -gt 0) {
        Write-Host "OK: divert increased by $delta — isolation path is live." -ForegroundColor Green
        exit 0
    }

    Write-Host "FAIL: divert did not increase." -ForegroundColor Red
    if ($after.LookupMissCount -gt $before.LookupMissCount) {
        Write-Host "Lookup misses rose — seat2 InstanceId in config likely does not match kernel device id." -ForegroundColor Yellow
    }
    if (-not $after.PolicyEnabled) {
        Write-Host "Policy Enabled=0 — click 启用 in panel." -ForegroundColor Yellow
    }
    exit 1
}
finally {
    [void][ZiyeAsterVerifyNative]::CloseHandle($h)
}
