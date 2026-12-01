#Requires -RunAsAdministrator
<#
.SYNOPSIS
  Sign + install ZiyeAsterDisplayBind (Phase 2 control plane).
  Does NOT touch keyboard/mouse UpperFilters.
#>
param(
    [switch]$EnableTestSigning
)

try {
  $OutputEncoding = [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
  if ($Host.Name -eq 'ConsoleHost') { chcp 65001 | Out-Null }
} catch {}

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$drvDir = Join-Path $root "artifacts\driver\x64\Debug"
$sys = Join-Path $drvDir "ZiyeAsterDisplayBind.sys"
$destSys = Join-Path $env:SystemRoot "System32\drivers\ZiyeAsterDisplayBind.sys"
$kitRoot = "D:\Windows Kits\10\bin\10.0.28000.0"
$signtool = Join-Path $kitRoot "x64\signtool.exe"
$kmdfMajor = 1
$kmdfMinor = 35
$svcName = "ZiyeAsterDisplayBind"
$logDir = Join-Path $root "logs"
$diagPath = Join-Path $logDir "displaybind-install.txt"

function Write-Diag([string]$Message) {
    $line = "{0} {1}" -f (Get-Date -Format "yyyy-MM-dd HH:mm:ss"), $Message
    Write-Host $line
    New-Item -ItemType Directory -Force -Path $logDir | Out-Null
    Add-Content -Path $diagPath -Value $line -Encoding UTF8
}

function Ensure-TestCert {
    $certStore = "Cert:\LocalMachine\My"
    $cert = Get-ChildItem $certStore | Where-Object { $_.Subject -eq "CN=ZiyeAster Test" } | Select-Object -First 1
    if (-not $cert) {
        $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject "CN=ZiyeAster Test" -CertStoreLocation $certStore -KeyExportPolicy Exportable -HashAlgorithm SHA256
        Write-Diag "Created test cert: $($cert.Thumbprint)"
    }
    foreach ($storeName in @("Root", "TrustedPublisher")) {
        $storePath = "Cert:\LocalMachine\$storeName"
        if (-not (Get-ChildItem $storePath -ErrorAction SilentlyContinue | Where-Object { $_.Thumbprint -eq $cert.Thumbprint })) {
            $store = New-Object System.Security.Cryptography.X509Certificates.X509Store($storeName, "LocalMachine")
            $store.Open("ReadWrite")
            $store.Add($cert)
            $store.Close()
            Write-Diag "Installed cert into LocalMachine\$storeName"
        }
    }
    return $cert
}

function Get-TestSigningState {
    $out = & bcdedit /enum "{current}" 2>&1 | Out-String
    if ($out -match "(?im)^\s*testsigning\s+Yes") { return $true }
    if ($out -match "(?im)testsigning\s+Yes") { return $true }
    return $false
}

if (-not (Test-Path $sys)) {
    throw "Missing $sys — build first: scripts\Build-DisplayBind-Manual.cmd"
}
if (-not (Test-Path $signtool)) {
    throw "Missing signtool: $signtool"
}

if ($EnableTestSigning -and -not (Get-TestSigningState)) {
    Write-Diag "Enabling testsigning (reboot required afterwards)"
    bcdedit /set testsigning on | Out-Null
}

if (-not (Get-TestSigningState)) {
    Write-Warning "testsigning is OFF. Driver load may fail (Error 577). Re-run with -EnableTestSigning and reboot."
}

$cert = Ensure-TestCert
Write-Diag "Signing $sys with thumbprint $($cert.Thumbprint)"
& $signtool sign /fd SHA256 /sm /s My /sha1 $cert.Thumbprint $sys
if ($LASTEXITCODE -ne 0) {
    Write-Diag "sha1 sign failed; retry /n"
    & $signtool sign /fd SHA256 /sm /s My /n "ZiyeAster Test" $sys
}
if ($LASTEXITCODE -ne 0) { throw "signtool failed" }
$sig = Get-AuthenticodeSignature $sys
Write-Diag "Authenticode Status=$($sig.Status) Subject=$($sig.SignerCertificate.Subject)"
if ($sig.Status -notin @('Valid', 'UnknownError')) {
    # UnknownError is common under testsigning without trusted chain checks in some hosts.
    Write-Diag "Note: Authenticode Status=$($sig.Status) (ok for testsigning if sign succeeded)"
}

sc.exe stop $svcName 2>&1 | Out-Null
Start-Sleep -Milliseconds 500

Copy-Item -Force $sys $destSys
Write-Diag "Copied to $destSys"

$existing = Get-Service -Name $svcName -ErrorAction SilentlyContinue
if (-not $existing) {
    $bin = "\??\$destSys"
    sc.exe create $svcName type= kernel start= demand binPath= $bin DisplayName= "ZiyeAster DisplayBind" | Out-Null
    Write-Diag "Created service $svcName"
} else {
    Write-Diag "Service already exists"
}

$svcKey = "HKLM:\SYSTEM\CurrentControlSet\Services\$svcName"
$wdfKey = Join-Path $svcKey "Parameters\Wdf"
New-Item -Path $wdfKey -Force | Out-Null
New-ItemProperty -Path $wdfKey -Name "KmdfLibraryVersion" -PropertyType String -Value "$kmdfMajor.$kmdfMinor" -Force | Out-Null
New-ItemProperty -Path $wdfKey -Name "WdfMajorVersion" -PropertyType DWord -Value $kmdfMajor -Force | Out-Null
New-ItemProperty -Path $wdfKey -Name "WdfMinorVersion" -PropertyType DWord -Value $kmdfMinor -Force | Out-Null
Write-Diag "KMDF bind OK: $kmdfMajor.$kmdfMinor"

Write-Diag "Starting $svcName"
$job = Start-Job -ScriptBlock { param($n) & sc.exe start $n 2>&1 | Out-String } -ArgumentList $svcName
$finished = Wait-Job $job -Timeout 15
if (-not $finished) {
    Stop-Job $job -Force
    Remove-Job $job -Force
    throw "sc start timed out (15s) — DriverEntry may be stuck"
}
$out = Receive-Job $job
Remove-Job $job -Force
Write-Diag ($out | Out-String).Trim()

$svc = Get-Service $svcName
if ($svc.Status -ne "Running") {
    throw "Service not running: $($svc.Status). Check logs\displaybind-install.txt and Event Viewer."
}

# Probe control device. Avoid Test-Path on \\.\ (unreliable).
# PowerShell treats 0x80000000 as Int32 (-2147483648); pass DesiredAccess as Int32 instead.
if (-not ("Native.Kernel32DisplayBind" -as [type])) {
    Add-Type -Namespace Native -Name Kernel32DisplayBind -MemberDefinition @"
[System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet=System.Runtime.InteropServices.CharSet.Unicode, SetLastError=true)]
public static extern System.IntPtr CreateFile(string name, int access, int share, System.IntPtr sec, int disp, int flags, System.IntPtr templ);
[System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError=true)]
public static extern bool CloseHandle(System.IntPtr h);
"@
}
# GENERIC_READ|GENERIC_WRITE = 0xC0000000 → Int32 -1073741824
$h = [Native.Kernel32DisplayBind]::CreateFile(
    "\\.\ZiyeAsterDisplayBind",
    -1073741824,
    3,
    [IntPtr]::Zero,
    3,
    0,
    [IntPtr]::Zero)
if ($h -eq [IntPtr]::new(-1)) {
    throw "Service running but \\.\ZiyeAsterDisplayBind not openable (Win32=$([Runtime.InteropServices.Marshal]::GetLastWin32Error()))"
}
[Native.Kernel32DisplayBind]::CloseHandle($h) | Out-Null
Write-Diag "OK: DisplayBind installed and control device openable."
Write-Host ""
Write-Host "Next: .\Verify-DisplayBind.ps1" -ForegroundColor Green
Write-Host "Then update service from repo root: .\scripts\Update-Service.ps1" -ForegroundColor Green
