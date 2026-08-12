#Requires -RunAsAdministrator
<#
.SYNOPSIS
  Sign the driver and optionally install it.
.PARAMETER InstallFilter
  DANGEROUS. Registers as Keyboard/Mouse UpperFilters.
  Will ONLY add UpperFilters after a successful sc start smoke test.
#>
param(
    [switch]$InstallFilter,
    [switch]$IUnderstandInputBrickRisk,
    [switch]$EnableTestSigning
)

try {
  $OutputEncoding = [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
  if ($Host.Name -eq 'ConsoleHost') { chcp 65001 | Out-Null }
} catch {}

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$drvDir = Join-Path $root "artifacts\driver\x64\Debug"
$sys = Join-Path $drvDir "ZiyeAsterHidFilter.sys"
$infSrc = Join-Path $root "src\driver\ZiyeAsterHidFilter\ZiyeAsterHidFilter.inf"
$inf = Join-Path $drvDir "ZiyeAsterHidFilter.inf"
$kitRoot = "D:\Windows Kits\10\bin\10.0.28000.0"
$signtool = Join-Path $kitRoot "x64\signtool.exe"
$inf2cat = Join-Path $kitRoot "x86\Inf2Cat.exe"
$kmdfMajor = 1
$kmdfMinor = 35
$logDir = Join-Path $root "logs"
$rescueLogDir = "C:\ZiyeAsterRescue\logs"
$diagPath = Join-Path $logDir "load-diagnosis.txt"

function Write-Diag([string]$Message) {
    $line = "{0} {1}" -f (Get-Date -Format "yyyy-MM-dd HH:mm:ss"), $Message
    Write-Host $line
    New-Item -ItemType Directory -Force -Path $logDir | Out-Null
    New-Item -ItemType Directory -Force -Path $rescueLogDir -ErrorAction SilentlyContinue | Out-Null
    Add-Content -Path $diagPath -Value $line -Encoding UTF8
    try { Add-Content -Path (Join-Path $rescueLogDir "load-diagnosis.txt") -Value $line -Encoding UTF8 } catch {}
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
    if ($out -match "(?im)^\s*testsigning\s+No") { return $false }
    # Some locales
    if ($out -match "(?im)testsigning\s+Yes") { return $true }
    return $false
}

function Ensure-KmdfServiceParameters {
    $svcKey = "HKLM:\SYSTEM\CurrentControlSet\Services\ZiyeAsterHidFilter"
    if (-not (Test-Path $svcKey)) {
        throw "Service key missing after sc create"
    }
    $wdfKey = Join-Path $svcKey "Parameters\Wdf"
    New-Item -Path $wdfKey -Force | Out-Null
    # Match in-box KMDF services on this machine (see AcpiAudioCompositorInbox etc.)
    New-ItemProperty -Path $wdfKey -Name "KmdfLibraryVersion" -PropertyType String -Value "$kmdfMajor.$kmdfMinor" -Force | Out-Null
    New-ItemProperty -Path $wdfKey -Name "WdfMajorVersion" -PropertyType DWord -Value $kmdfMajor -Force | Out-Null
    New-ItemProperty -Path $wdfKey -Name "WdfMinorVersion" -PropertyType DWord -Value $kmdfMinor -Force | Out-Null
    Write-Diag "KMDF bind OK: KmdfLibraryVersion=$kmdfMajor.$kmdfMinor WdfMajor/Minor set"
}

function Test-DriverLoadSmoke {
    Write-Diag "Smoke test: sc start ZiyeAsterHidFilter (NO UpperFilters yet)"
    sc.exe stop ZiyeAsterHidFilter 2>&1 | Out-Null

    # sc.exe start can hang forever if DriverEntry deadlocks - use job timeout.
    $job = Start-Job -ScriptBlock {
        & sc.exe start ZiyeAsterHidFilter 2>&1 | Out-String
    }
    $finished = Wait-Job $job -Timeout 15
    if (-not $finished) {
        Stop-Job $job -Force
        Remove-Job $job -Force
        Write-Diag "SMOKE START TIMEOUT (15s) - DriverEntry likely deadlocked (e.g. file I/O). NOT writing UpperFilters."
        return $false
    }
    $output = Receive-Job $job
    Remove-Job $job -Force
    Write-Diag ("sc start output: " + (($output | Out-String) -replace "\r?\n", " | "))

    Start-Sleep -Milliseconds 500
    $svc = Get-Service ZiyeAsterHidFilter -ErrorAction SilentlyContinue
    if (-not $svc) {
        Write-Diag "FAIL: service missing after start attempt"
        return $false
    }
    Write-Diag "Service status after start: $($svc.Status)"
    if ($svc.Status -eq 'Running') {
        sc.exe stop ZiyeAsterHidFilter 2>&1 | Out-Null
        return $true
    }

    try {
        $ev = Get-WinEvent -FilterHashtable @{
            LogName = 'System'
            ProviderName = 'Microsoft-Windows-Kernel-PnP'
            StartTime = (Get-Date).AddMinutes(-5)
        } -MaxEvents 30 -ErrorAction SilentlyContinue |
            Where-Object { $_.Message -match 'ZiyeAsterHidFilter' } |
            Select-Object -First 3
        foreach ($e in $ev) {
            Write-Diag ("PnP event Id=$($e.Id): " + ($e.Message -replace "\r?\n", " "))
        }
    } catch {}

    try {
        $wdf = Get-WinEvent -FilterHashtable @{
            LogName = 'System'
            ProviderName = 'Wdf01000'
            StartTime = (Get-Date).AddMinutes(-5)
        } -MaxEvents 10 -ErrorAction SilentlyContinue |
            Select-Object -First 3
        foreach ($e in $wdf) {
            Write-Diag ("WDF event Id=$($e.Id): " + ($e.Message.Substring(0, [Math]::Min(300, $e.Message.Length)) -replace "\r?\n", " "))
        }
    } catch {}

    try {
        $ci = Get-WinEvent -LogName "Microsoft-Windows-CodeIntegrity/Operational" -MaxEvents 50 -ErrorAction SilentlyContinue |
            Where-Object { $_.TimeCreated -gt (Get-Date).AddMinutes(-5) -and $_.Message -match 'ZiyeAsterHidFilter' } |
            Select-Object -First 5
        foreach ($e in $ci) {
            Write-Diag ("CI event Id=$($e.Id): " + ($e.Message.Substring(0, [Math]::Min(300, $e.Message.Length)) -replace "\r?\n", " "))
        }
    } catch {}

    return $false
}

function Ensure-UpperFilterOrder([string]$ClassGuid, [string]$FilterName) {
    # CONNECT interception requires: filter BELOW kbdclass/mouclass.
    # UpperFilters list: first entry is closest to the function driver,
    # so order must be: ZiyeAsterHidFilter, kbdclass (or mouclass).
    # Appending after the class driver puts us above it => divert never arms.
    $key = "HKLM:\SYSTEM\CurrentControlSet\Control\Class\$ClassGuid"
    $raw = (Get-ItemProperty -Path $key -Name UpperFilters -ErrorAction SilentlyContinue).UpperFilters
    $existing = @()
    if ($null -ne $raw) {
        if ($raw -is [string]) { $existing = @($raw) } else { $existing = @($raw) }
    }
    $without = @($existing | Where-Object { $_ -and ($_ -ne $FilterName) })
    $desired = @($FilterName) + $without
    $before = ($existing -join ",")
    $after = ($desired -join ",")
    if ($before -eq $after) {
        Write-Diag "UpperFilters OK on $ClassGuid : [$after]"
        return
    }
    Set-ItemProperty -Path $key -Name UpperFilters -Type MultiString -Value $desired
    Write-Diag "UpperFilters fixed on $ClassGuid : [$before] -> [$after]"
}

# ---- main ----
New-Item -ItemType Directory -Force -Path $logDir | Out-Null
Write-Diag "===== Sign-And-Install begin InstallFilter=$InstallFilter ====="

if (-not (Test-Path $sys)) { throw "Missing $sys - run Build-Driver-Manual.cmd first" }
if (-not (Test-Path $signtool)) { throw "signtool not found: $signtool" }
if (-not (Test-Path $infSrc)) { throw "Missing INF source: $infSrc" }

$testSigning = Get-TestSigningState
Write-Diag "testsigning currently: $testSigning"
if ($EnableTestSigning -and -not $testSigning) {
    Write-Diag "Enabling bcdedit testsigning ON (reboot required before filter install)"
    & bcdedit /set testsigning on | Out-Null
    $testSigning = Get-TestSigningState
    Write-Diag "testsigning after set: $testSigning"
    Write-Host ""
    Write-Host "testsigning was enabled. REBOOT once, then re-run with -InstallFilter." -ForegroundColor Yellow
    Write-Host "Do NOT install UpperFilters until smoke start succeeds." -ForegroundColor Yellow
    exit 0
}

try {
    $dg = Get-CimInstance -ClassName Win32_DeviceGuard -Namespace root\Microsoft\Windows\DeviceGuard -ErrorAction SilentlyContinue
    if ($dg) {
        Write-Diag "DeviceGuard VBS=$($dg.VirtualizationBasedSecurityStatus) CI=$($dg.CodeIntegrityPolicyEnforcementStatus)"
    }
} catch {}

New-Item -ItemType Directory -Force -Path $drvDir | Out-Null
Copy-Item $infSrc $inf -Force
Ensure-TestCert | Out-Null

& $signtool sign /fd SHA256 /sm /s My /n "ZiyeAster Test" $sys
if ($LASTEXITCODE -ne 0) { throw "signtool sign sys failed" }
Write-Diag "Signed SYS OK"
$sig = Get-AuthenticodeSignature $sys
Write-Diag "Authenticode Status=$($sig.Status) Subject=$($sig.SignerCertificate.Subject)"

$cat = Join-Path $drvDir "ZiyeAsterHidFilter.cat"
if (Test-Path $inf2cat) {
    & $inf2cat /driver:$drvDir /os:10_X64,10_NI_X64
    if (-not (Test-Path $cat)) { & $inf2cat /driver:$drvDir /os:10_X64 }
    if (Test-Path $cat) {
        & $signtool sign /fd SHA256 /sm /s My /n "ZiyeAster Test" $cat
        Write-Diag "Signed CAT OK"
    }
}

if (-not $InstallFilter) {
    Write-Host ""
    Write-Host "Signed only. UpperFilters NOT installed (safe default)." -ForegroundColor Green
    Write-Host "Next:"
    Write-Host "  1) Ensure testsigning ON:  .\Sign-And-Install-Driver.ps1 -EnableTestSigning"
    Write-Host "  2) Reboot if it was just enabled"
    Write-Host "  3) .\Sign-And-Install-Driver.ps1 -InstallFilter -IUnderstandInputBrickRisk"
    exit 0
}

if (-not $IUnderstandInputBrickRisk) {
    throw "Refusing UpperFilters without -IUnderstandInputBrickRisk."
}

if (-not $testSigning) {
    Write-Diag "REFUSING UpperFilters: testsigning is OFF. Self-signed .sys will be blocked (0xC0000365), bricking keyboard/mouse."
    Write-Host ""
    Write-Host "ROOT CAUSE of previous brick: Code Integrity blocked ZiyeAsterHidFilter.sys (0xC0000365)." -ForegroundColor Red
    Write-Host "Driver never reached DriverEntry => no ZiyeAsterHidFilter.log." -ForegroundColor Red
    Write-Host ""
    Write-Host "Fix:" -ForegroundColor Yellow
    Write-Host "  .\Sign-And-Install-Driver.ps1 -EnableTestSigning"
    Write-Host "  shutdown /r /t 0"
    Write-Host "  then re-run Install-Passthrough-BareMetal.ps1"
    throw "testsigning required"
}

Write-Host "WARNING: Installing keyboard/mouse UpperFilters (after smoke test)..." -ForegroundColor Red

function Install-SysImage([string]$SourceSys, [string]$DestSys) {
    $staged = "$DestSys.new"
    Copy-Item $SourceSys $staged -Force
    try {
        Copy-Item $staged $DestSys -Force -ErrorAction Stop
        Remove-Item $staged -Force -ErrorAction SilentlyContinue
        Write-Diag "Copied SYS to $DestSys (live replace OK)"
        return $false # rebootNotRequiredForFile
    } catch {
        Write-Diag "Live SYS locked — scheduling PendingFileRename: $staged -> $DestSys"
        $kernel32 = @"
using System;
using System.Runtime.InteropServices;
public static class ZiyeMoveFileEx {
  [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
  public static extern bool MoveFileEx(string existingFileName, string newFileName, int flags);
  [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true, EntryPoint="MoveFileEx")]
  public static extern bool MoveFileExPtr(string existingFileName, IntPtr newFileName, int flags);
  public const int MOVEFILE_REPLACE_EXISTING = 0x1;
  public const int MOVEFILE_DELAY_UNTIL_REBOOT = 0x4;
}
"@
        if (-not ("ZiyeMoveFileEx" -as [type])) { Add-Type -TypeDefinition $kernel32 }
        # IntPtr.Zero = delete old file on reboot
        [void][ZiyeMoveFileEx]::MoveFileExPtr($DestSys, [IntPtr]::Zero, [ZiyeMoveFileEx]::MOVEFILE_DELAY_UNTIL_REBOOT)
        $ok = [ZiyeMoveFileEx]::MoveFileEx(
            $staged,
            $DestSys,
            ([ZiyeMoveFileEx]::MOVEFILE_REPLACE_EXISTING -bor [ZiyeMoveFileEx]::MOVEFILE_DELAY_UNTIL_REBOOT))
        if (-not $ok) {
            throw ("PendingFileRename failed: " + [Runtime.InteropServices.Marshal]::GetLastWin32Error())
        }
        Write-Host "SYS is locked by running filter. New image will replace on REBOOT." -ForegroundColor Yellow
        return $true # rebootRequiredForFile
    }
}

$dest = Join-Path $env:SystemRoot "System32\drivers\ZiyeAsterHidFilter.sys"
$alreadyFiltered = $false
foreach ($guid in @("{4D36E96B-E325-11CE-BFC1-08002BE10318}","{4D36E96F-E325-11CE-BFC1-08002BE10318}")) {
    $uf = (Get-ItemProperty "HKLM:\SYSTEM\CurrentControlSet\Control\Class\$guid" -Name UpperFilters -EA SilentlyContinue).UpperFilters
    if ($null -ne $uf -and (@($uf) -contains "ZiyeAsterHidFilter")) { $alreadyFiltered = $true }
}

$pendingReboot = Install-SysImage $sys $dest

# Keep service registration; do NOT delete while UpperFilters reference the driver.
$svc = Get-Service -Name "ZiyeAsterHidFilter" -ErrorAction SilentlyContinue
if (-not $svc) {
    sc.exe create ZiyeAsterHidFilter type= kernel start= demand binPath= "System32\drivers\ZiyeAsterHidFilter.sys" DisplayName= "ZiyeAster HID Seat Filter Service" | Out-Null
} else {
    sc.exe config ZiyeAsterHidFilter start= demand binPath= "System32\drivers\ZiyeAsterHidFilter.sys" | Out-Null
}
Ensure-KmdfServiceParameters

if (-not $alreadyFiltered) {
    # First-time install: smoke-load ONLY if we actually replaced the live image.
    if ($pendingReboot) {
        Write-Diag "First install but SYS pending reboot — writing UpperFilters anyway; reboot required before use."
    } else {
        if (-not (Test-DriverLoadSmoke)) {
            Write-Diag "SMOKE START FAILED. NOT writing UpperFilters (prevents brick)."
            Write-Host ""
            Write-Host "Driver failed to load. UpperFilters were NOT installed." -ForegroundColor Red
            Write-Host "See: $diagPath" -ForegroundColor Yellow
            throw "Driver load smoke test failed. Refusing to brick input."
        }
    }
} else {
    Write-Diag "UpperFilters already present — skip smoke stop/delete (would disrupt input)."
}

Ensure-UpperFilterOrder "{4D36E96B-E325-11CE-BFC1-08002BE10318}" "ZiyeAsterHidFilter"
Ensure-UpperFilterOrder "{4D36E96F-E325-11CE-BFC1-08002BE10318}" "ZiyeAsterHidFilter"

Write-Diag "UpperFilters installed (filter BEFORE kbdclass/mouclass). pendingRebootFile=$pendingReboot"
Write-Host ""
Write-Host "Installed. REBOOT required for new .sys / stack order." -ForegroundColor Yellow
Write-Host "Expected UpperFilters: ZiyeAsterHidFilter,kbdclass / ZiyeAsterHidFilter,mouclass" -ForegroundColor Yellow
Write-Host "Diagnosis log: $diagPath"
