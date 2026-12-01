#Requires -RunAsAdministrator
<#
.SYNOPSIS
  Phase 2 verification: open DisplayBind, GET_VERSION, SET_BINDING, GET_TARGETS, CLEAR_BINDING.
  Does not require Panel/Service. Expect PresentActive=false (CAP_PRESENT_PATH unset).
#>

$ErrorActionPreference = "Stop"

Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

public static class DisplayBindProbe {
    public const string Path = @"\\.\ZiyeAsterDisplayBind";

    public static uint IoctlGetVersion;
    public static uint IoctlGetTargets;
    public static uint IoctlSetBinding;
    public static uint IoctlClearBinding;

    static DisplayBindProbe() {
        const uint FILE_DEVICE = 0x8372;
        IoctlGetVersion = (FILE_DEVICE << 16) | (0u << 14) | (0x800u << 2) | 0u;
        IoctlGetTargets = (FILE_DEVICE << 16) | (0u << 14) | (0x801u << 2) | 0u;
        IoctlSetBinding = (FILE_DEVICE << 16) | (0u << 14) | (0x802u << 2) | 0u;
        IoctlClearBinding = (FILE_DEVICE << 16) | (0u << 14) | (0x803u << 2) | 0u;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern SafeFileHandle CreateFile(
        string n, uint a, uint s, IntPtr p, uint d, uint f, IntPtr t);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool DeviceIoControl(
        SafeFileHandle h, uint code,
        byte[] inn, int inLen,
        byte[] outt, int outLen,
        out int ret, IntPtr ov);
}
"@

function Fail([string]$m) { throw $m }

# GENERIC_READ|GENERIC_WRITE as UInt32 without PowerShell signed hex issues
$access = [Convert]::ToUInt32("C0000000", 16)
$h = [DisplayBindProbe]::CreateFile(
    [DisplayBindProbe]::Path,
    $access,
    [uint32]3,
    [IntPtr]::Zero,
    [uint32]3,
    [uint32]0,
    [IntPtr]::Zero)
if ($h.IsInvalid) {
    Fail ("Cannot open {0} Win32={1}" -f [DisplayBindProbe]::Path, [Runtime.InteropServices.Marshal]::GetLastWin32Error())
}

try {
    $ver = New-Object byte[] 12
    $ret = 0
    if (-not [DisplayBindProbe]::DeviceIoControl($h, [DisplayBindProbe]::IoctlGetVersion, $null, 0, $ver, $ver.Length, [ref]$ret, [IntPtr]::Zero)) {
        Fail ("GET_VERSION failed Win32={0}" -f [Runtime.InteropServices.Marshal]::GetLastWin32Error())
    }
    $major = [BitConverter]::ToUInt32($ver, 0)
    $minor = [BitConverter]::ToUInt32($ver, 4)
    $caps = [BitConverter]::ToUInt32($ver, 8)
    Write-Host ("GET_VERSION: {0}.{1} caps=0x{2:X8}" -f $major, $minor, $caps)
    if (($caps -band 1) -eq 0) { Fail "CAP_CONTROL_PLANE missing" }
    if (($caps -band 2) -ne 0) { Write-Warning "CAP_PRESENT_PATH unexpectedly set (Phase 3?)" }

    $gdiChars = 64
    $setSize = 4 + 4 + 4 + 4 + 4 + ($gdiChars * 2) + ($gdiChars * 2)
    $input = New-Object byte[] $setSize
    $input[0] = 1
    [BitConverter]::GetBytes([uint32]0).CopyTo($input, 4)   # seat1 target
    [BitConverter]::GetBytes([uint32]1).CopyTo($input, 8)   # seat2 target
    [BitConverter]::GetBytes([uint32]1).CopyTo($input, 12)  # seat1 session placeholder
    [BitConverter]::GetBytes([uint32]2).CopyTo($input, 16)  # seat2 session placeholder
    $enc = [Text.Encoding]::Unicode
    $enc.GetBytes("\\.\DISPLAY1").CopyTo($input, 20)
    $enc.GetBytes("\\.\DISPLAY2").CopyTo($input, 20 + ($gdiChars * 2))

    $out = New-Object byte[] 8
    if (-not [DisplayBindProbe]::DeviceIoControl($h, [DisplayBindProbe]::IoctlSetBinding, $input, $input.Length, $out, $out.Length, [ref]$ret, [IntPtr]::Zero)) {
        Fail ("SET_BINDING failed Win32={0}" -f [Runtime.InteropServices.Marshal]::GetLastWin32Error())
    }
    $present = $out[0]
    Write-Host ("SET_BINDING: PresentActive={0} Detail=0x{1:X8}" -f $present, [BitConverter]::ToUInt32($out, 4))
    if ($present -ne 0) { Fail "Phase 2 expects PresentActive=0" }

    $targetsSize = 4 + (16 * (4 + 1 + 1 + 2 + 4 + ($gdiChars * 2)))
    $tb = New-Object byte[] $targetsSize
    if (-not [DisplayBindProbe]::DeviceIoControl($h, [DisplayBindProbe]::IoctlGetTargets, $null, 0, $tb, $tb.Length, [ref]$ret, [IntPtr]::Zero)) {
        Fail ("GET_TARGETS failed Win32={0}" -f [Runtime.InteropServices.Marshal]::GetLastWin32Error())
    }
    $count = [BitConverter]::ToUInt32($tb, 0)
    Write-Host ("GET_TARGETS: Count={0}" -f $count)
    if ($count -lt 2) { Fail "Expected at least 2 recorded targets after SET_BINDING" }

    if (-not [DisplayBindProbe]::DeviceIoControl($h, [DisplayBindProbe]::IoctlClearBinding, $null, 0, $null, 0, [ref]$ret, [IntPtr]::Zero)) {
        Fail ("CLEAR_BINDING failed Win32={0}" -f [Runtime.InteropServices.Marshal]::GetLastWin32Error())
    }
    Write-Host "CLEAR_BINDING: OK"

    Write-Host ""
    Write-Host "PASS: DisplayBind Phase 2 control plane works." -ForegroundColor Green
    Write-Host "Note: Present path is NOT implemented yet — GpuDirect enable will report display unbound until Phase 3."
}
finally {
    $h.Dispose()
}
