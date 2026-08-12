#Requires -RunAsAdministrator
<# Dump driver log files + registry breadcrumb after a brick/reboot. #>
try {
  $OutputEncoding = [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
  if ($Host.Name -eq 'ConsoleHost') { chcp 65001 | Out-Null }
} catch {}

$paths = @(
  "C:\ZiyeAsterRescue\logs\ZiyeAsterHidFilter.log",
  (Join-Path (Split-Path -Parent $PSScriptRoot) "logs\ZiyeAsterHidFilter.log")
)

Write-Host "=== ZiyeAster driver logs ===" -ForegroundColor Cyan
foreach ($p in $paths) {
  Write-Host ""
  Write-Host "-- $p"
  if (Test-Path $p) {
    Get-Content $p -Tail 80
  } else {
    Write-Host "(missing)  => driver may not have loaded"
  }
}

Write-Host ""
Write-Host "-- HKLM:\SOFTWARE\ZiyeAster\LastDriverLog"
$v = (Get-ItemProperty "HKLM:\SOFTWARE\ZiyeAster" -Name LastDriverLog -ErrorAction SilentlyContinue).LastDriverLog
if ($v) { Write-Host $v } else { Write-Host "(missing)" }
