#Requires -RunAsAdministrator
<#
  EMERGENCY: remove ZiyeAster keyboard/mouse UpperFilters.
  Use in Safe Mode if mouse/keyboard are dead after reboot.
#>

try {
  $OutputEncoding = [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
  if ($Host.Name -eq 'ConsoleHost') { chcp 65001 | Out-Null }
} catch {}

$ErrorActionPreference = "Continue"
Write-Host "=== ZiyeAster EMERGENCY DRIVER UNINSTALL ===" -ForegroundColor Yellow

function Remove-UpperFilterName([string]$ClassGuid, [string]$FilterName) {
    $key = "HKLM:\SYSTEM\CurrentControlSet\Control\Class\$ClassGuid"
    if (-not (Test-Path $key)) { Write-Host "Skip missing key $ClassGuid"; return }
    $raw = (Get-ItemProperty -Path $key -Name UpperFilters -ErrorAction SilentlyContinue).UpperFilters
    if ($null -eq $raw) { Write-Host "No UpperFilters on $ClassGuid"; return }
    $list = @()
    if ($raw -is [string]) { $list = @($raw) } else { $list = @($raw) }
    $before = ($list -join ",")
    $list = @($list | Where-Object { $_ -and ($_ -ne $FilterName) })
    $after = ($list -join ",")
    if ($before -eq $after) { Write-Host "UpperFilters unchanged on $ClassGuid : [$after]"; return }
    if ($list.Count -eq 0) {
        Remove-ItemProperty -Path $key -Name UpperFilters -ErrorAction SilentlyContinue
        Write-Host "Removed empty UpperFilters on $ClassGuid (was [$before])"
    } else {
        Set-ItemProperty -Path $key -Name UpperFilters -Type MultiString -Value $list
        Write-Host "UpperFilters on $ClassGuid : [$before] -> [$after]"
    }
}

Remove-UpperFilterName "{4D36E96B-E325-11CE-BFC1-08002BE10318}" "ZiyeAsterHidFilter"
Remove-UpperFilterName "{4D36E96F-E325-11CE-BFC1-08002BE10318}" "ZiyeAsterHidFilter"

$svc = Get-Service -Name "ZiyeAsterHidFilter" -ErrorAction SilentlyContinue
if ($svc) {
    try { Stop-Service ZiyeAsterHidFilter -Force -ErrorAction SilentlyContinue } catch {}
    sc.exe stop ZiyeAsterHidFilter | Out-Null
    Start-Sleep -Seconds 1
    sc.exe delete ZiyeAsterHidFilter | Out-Null
    Write-Host "Deleted service ZiyeAsterHidFilter"
} else {
    Write-Host "Service ZiyeAsterHidFilter not present"
}

$sys = Join-Path $env:SystemRoot "System32\drivers\ZiyeAsterHidFilter.sys"
if (Test-Path $sys) {
    try {
        Remove-Item $sys -Force
        Write-Host "Deleted $sys"
    } catch {
        Write-Warning ("Could not delete {0}: {1}" -f $sys, $_.Exception.Message)
    }
}

schtasks.exe /Delete /TN "ZiyeAster\SafetyWatchdog" /F 2>$null | Out-Null
Write-Host "Removed scheduled task ZiyeAster\SafetyWatchdog (if present)"

Write-Host ""
Write-Host "DONE. Please REBOOT now." -ForegroundColor Green
