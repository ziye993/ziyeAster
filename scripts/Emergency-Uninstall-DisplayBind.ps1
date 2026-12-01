#Requires -RunAsAdministrator
<#
  Remove ZiyeAsterDisplayBind only (does not touch HID filter).
  Safe for normal desktop if DisplayBind misbehaves; use Safe Mode if display is black.
#>

try {
  $OutputEncoding = [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
  if ($Host.Name -eq 'ConsoleHost') { chcp 65001 | Out-Null }
} catch {}

$ErrorActionPreference = "Continue"
Write-Host "=== ZiyeAster DisplayBind UNINSTALL ===" -ForegroundColor Yellow

$svcName = "ZiyeAsterDisplayBind"
$svc = Get-Service -Name $svcName -ErrorAction SilentlyContinue
if ($svc) {
    try { Stop-Service $svcName -Force -ErrorAction SilentlyContinue } catch {}
    sc.exe stop $svcName | Out-Null
    Start-Sleep -Seconds 1
    sc.exe delete $svcName | Out-Null
    Write-Host "Deleted service $svcName"
} else {
    Write-Host "Service $svcName not present"
}

$sys = Join-Path $env:SystemRoot "System32\drivers\ZiyeAsterDisplayBind.sys"
if (Test-Path $sys) {
    try {
        Remove-Item $sys -Force
        Write-Host "Deleted $sys"
    } catch {
        Write-Warning ("Could not delete {0}: {1}" -f $sys, $_.Exception.Message)
    }
}

Write-Host ""
Write-Host "DONE. Reboot if the .sys file was locked." -ForegroundColor Green
