#Requires -RunAsAdministrator
<#
  Bare-metal passthrough install. Reboot required.
  Brick recovery:
    - Auto: C:\ZiyeAsterRescue\SafetyWatchdog.ps1 (20s countdown)
    - Manual: Safe Mode -> C:\ZiyeAsterRescue\Emergency-Uninstall-Driver.ps1
#>
param(
    [switch]$SkipInstall,
    [int]$SafetySeconds = 20,
    [switch]$IAcceptBootHangRisk
)

try {
  $OutputEncoding = [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
  if ($Host.Name -eq 'ConsoleHost') { chcp 65001 | Out-Null }
} catch {}

$ErrorActionPreference = "Stop"
$here = $PSScriptRoot
$root = Split-Path -Parent $here

Write-Host "=== Bare-metal passthrough install ===" -ForegroundColor Cyan
Write-Host "Brick recovery: SafetyWatchdog ${SafetySeconds}s OR Emergency-Uninstall-Driver.ps1" -ForegroundColor Yellow
Write-Host ""

if (-not $IAcceptBootHangRisk -and -not $SkipInstall) {
    Write-Host "REFUSING install: previous UpperFilters build hung boot (kernel file log / EvtDeviceAdd I/O)." -ForegroundColor Red
    Write-Host "Driver is now DbgPrint-only + minimal EvtDeviceAdd. Re-test only when ready:" -ForegroundColor Yellow
    Write-Host "  .\Install-Passthrough-BareMetal.ps1 -IAcceptBootHangRisk"
    Write-Host ""
    Write-Host "If Windows fails to boot again: WinRE/Safe Mode -> C:\ZiyeAsterRescue\Emergency-Uninstall-Driver.ps1"
    throw "Pass -IAcceptBootHangRisk to continue"
}
$emergency = Join-Path $here "Emergency-Uninstall-Driver.ps1"
if (-not (Test-Path $emergency)) { throw "Missing Emergency-Uninstall-Driver.ps1" }

$rescueDir = "C:\ZiyeAsterRescue"
New-Item -ItemType Directory -Force -Path $rescueDir | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $rescueDir "logs") | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $root "logs") | Out-Null
Copy-Item $emergency (Join-Path $rescueDir "Emergency-Uninstall-Driver.ps1") -Force
Write-Host "Rescue script copied to: $rescueDir\Emergency-Uninstall-Driver.ps1"
Write-Host "Kernel log: DbgPrint only (DebugView). No file I/O in driver (avoided boot hang)."

# Stage PowerShell SafetyWatchdog (no dotnet publish; NuGet/ILLink on this machine is broken)
Write-Host "Staging SafetyWatchdog.ps1..."
$watchSrc = Join-Path $here "SafetyWatchdog.ps1"
if (-not (Test-Path $watchSrc)) { throw "Missing SafetyWatchdog.ps1" }
$watchPs1 = Join-Path $rescueDir "SafetyWatchdog.ps1"
Copy-Item $watchSrc $watchPs1 -Force
Write-Host "SafetyWatchdog staged: $watchPs1"

$taskPath = "\ZiyeAster\"
$taskName = "SafetyWatchdog"
Unregister-ScheduledTask -TaskName $taskName -TaskPath $taskPath -Confirm:$false -ErrorAction SilentlyContinue | Out-Null
$ps = Join-Path $env:SystemRoot "System32\WindowsPowerShell\v1.0\powershell.exe"
$arg = "-NoProfile -ExecutionPolicy Bypass -File `"$watchPs1`" -Seconds $SafetySeconds"
$action = New-ScheduledTaskAction -Execute $ps -Argument $arg
$trigger = New-ScheduledTaskTrigger -AtStartup
$principal = New-ScheduledTaskPrincipal -UserId "SYSTEM" -LogonType ServiceAccount -RunLevel Highest
Register-ScheduledTask -TaskName $taskName -TaskPath $taskPath -Action $action -Trigger $trigger -Principal $principal -Force | Out-Null
Write-Host "Scheduled task registered: ${taskPath}${taskName} (ONSTART, SYSTEM, ${SafetySeconds}s)" -ForegroundColor Green

if (-not $SkipInstall) {
    $build = Join-Path $here "Build-Driver-Manual.cmd"
    if (Test-Path $build) {
        Write-Host "Building driver..."
        cmd /c "call D:\APP\VS\Prod\Common7\Tools\VsDevCmd.bat -arch=amd64 -host_arch=amd64 >nul && `"$build`""
        if ($LASTEXITCODE -ne 0) { throw "Driver build failed" }
    }
    & (Join-Path $here "Sign-And-Install-Driver.ps1") -InstallFilter -IUnderstandInputBrickRisk
}

Write-Host ""
Write-Host "Next steps:" -ForegroundColor Green
Write-Host "  1. Reboot now:  shutdown /r /t 0"
Write-Host "  2. After boot: SafetyWatchdog counts ${SafetySeconds}s"
Write-Host "     - Input OK:  powershell -File $watchPs1 -Ui"
Write-Host "     - Input dead: wait ${SafetySeconds}s -> auto uninstall + reboot"
Write-Host "  3. If OK kept:  .\Verify-Passthrough.ps1"
Write-Host "  4. Manual rescue: Safe Mode -> $rescueDir\Emergency-Uninstall-Driver.ps1"
