#Requires -RunAsAdministrator
<#
  Fix keyboard/mouse UpperFilters order for CONNECT interception.

  Wrong (append):  kbdclass, ZiyeAsterHidFilter  -> filter above class, divert never arms
  Correct:         ZiyeAsterHidFilter, kbdclass  -> filter below class, hooks CONNECT

  Reboot required after this script.
#>
try {
  $OutputEncoding = [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
  if ($Host.Name -eq 'ConsoleHost') { chcp 65001 | Out-Null }
} catch {}

$ErrorActionPreference = "Stop"
$filter = "ZiyeAsterHidFilter"

function Ensure-Order([string]$ClassGuid, [string]$Label) {
    $key = "HKLM:\SYSTEM\CurrentControlSet\Control\Class\$ClassGuid"
    $raw = (Get-ItemProperty -Path $key -Name UpperFilters -ErrorAction SilentlyContinue).UpperFilters
    $existing = @()
    if ($null -ne $raw) {
        if ($raw -is [string]) { $existing = @($raw) } else { $existing = @($raw) }
    }
    if ($existing -notcontains $filter) {
        Write-Host "$Label : ZiyeAsterHidFilter NOT present (run Sign-And-Install-Driver.ps1 -InstallFilter first)" -ForegroundColor Red
        Write-Host "  current: [$($existing -join ',')]"
        return $false
    }
    $without = @($existing | Where-Object { $_ -and ($_ -ne $filter) })
    $desired = @($filter) + $without
    $before = ($existing -join ",")
    $after = ($desired -join ",")
    if ($before -eq $after) {
        Write-Host "$Label : already correct [$after]" -ForegroundColor Green
        return $true
    }
    Set-ItemProperty -Path $key -Name UpperFilters -Type MultiString -Value $desired
    Write-Host "$Label : [$before] -> [$after]" -ForegroundColor Yellow
    return $true
}

Write-Host "=== Fix UpperFilters order ===" -ForegroundColor Cyan
$k = Ensure-Order "{4D36E96B-E325-11CE-BFC1-08002BE10318}" "Keyboard"
$m = Ensure-Order "{4D36E96F-E325-11CE-BFC1-08002BE10318}" "Mouse"

if (-not ($k -and $m)) {
    throw "Cannot fix order until ZiyeAsterHidFilter is registered on both classes."
}

Write-Host ""
Write-Host "REBOOT required for the new stack order to take effect:" -ForegroundColor Yellow
Write-Host "  shutdown /r /t 0"
Write-Host "After reboot: .\Verify-Passthrough.ps1  (must show filter BEFORE kbdclass/mouclass)"
