#Requires -RunAsAdministrator
<#
  One-shot prepare for seat isolation (accepts reboot).

  1) Build + sign isolation driver
  2) Ensure UpperFilters order: ZiyeAsterHidFilter BEFORE kbdclass/mouclass
  3) Stage .sys replace (reboot applies)
  4) Publish/restart service + seed zwd password
  5) Reboot

  After reboot:
    .\Verify-Passthrough.ps1
    .\Verify-Isolation.ps1
    start panel -> assign devices -> Enable
#>
param(
    [switch]$NoReboot,
    [string]$Configuration = "Debug"
)

try {
  $OutputEncoding = [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
  if ($Host.Name -eq 'ConsoleHost') { chcp 65001 | Out-Null }
} catch {}

$ErrorActionPreference = "Stop"
$here = $PSScriptRoot
$root = Split-Path -Parent $here

Write-Host "=== Prepare Isolation (reboot workflow) ===" -ForegroundColor Cyan

# 1) Build driver
Write-Host "[1/5] Building driver..." -ForegroundColor Yellow
cmd /c "call D:\APP\VS\Prod\Common7\Tools\VsDevCmd.bat -arch=amd64 -host_arch=amd64 >nul && `"$here\Build-Driver-Manual.cmd`""
if ($LASTEXITCODE -ne 0) { throw "Driver build failed" }

# 2) Sign + ensure filter registration with CORRECT order
#    (live .sys is usually locked — script stages PendingFileRename, does not fail)
Write-Host "[2/5] Sign + UpperFilters order..." -ForegroundColor Yellow
& (Join-Path $here "Sign-And-Install-Driver.ps1") -InstallFilter -IUnderstandInputBrickRisk

# Force order even if already present
& (Join-Path $here "Fix-UpperFilters-Order.ps1")

# 3) Staging already handled inside Sign-And-Install when locked; verify artifact exists
Write-Host "[3/5] Confirming signed SYS artifact..." -ForegroundColor Yellow
$sys = Join-Path $root "artifacts\driver\x64\Debug\ZiyeAsterHidFilter.sys"
if (-not (Test-Path $sys)) { throw "Missing $sys" }
Write-Host "OK: $sys"

# 4) Service + password seed
Write-Host "[4/5] Updating service..." -ForegroundColor Yellow
& (Join-Path $here "Update-Service.ps1") -Configuration $Configuration

Write-Host "[5/5] Done preparing." -ForegroundColor Green
Write-Host ""
Write-Host "After reboot:" -ForegroundColor Cyan
Write-Host "  1. .\Verify-Passthrough.ps1     (filter FIRST + input OK)"
Write-Host "  2. .\Verify-Isolation.ps1       (move seat2 mouse; Divert must rise)"
Write-Host "  3. Open panel -> 应用归属 -> 启用"
Write-Host "Disable later: panel 停用, then reboot if you want a clean stack."

if (-not $NoReboot) {
    Write-Host ""
    Write-Host "Rebooting in 5 seconds..." -ForegroundColor Yellow
    Start-Sleep -Seconds 5
    shutdown /r /t 0
} else {
    Write-Host "NoReboot set — reboot manually: shutdown /r /t 0" -ForegroundColor Yellow
}
