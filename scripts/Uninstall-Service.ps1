#Requires -RunAsAdministrator

# ZiyeAsterEncodingInit: fix Chinese display under Windows PowerShell 5.1
try {
  $OutputEncoding = [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
  if ($Host.Name -eq 'ConsoleHost') { chcp 65001 | Out-Null }
} catch {}
$ErrorActionPreference = "Continue"
Stop-Service ZiyeAster -Force -ErrorAction SilentlyContinue
sc.exe delete ZiyeAster | Out-Null
Write-Host "User-mode service removed. Driver uninstall is manual via pnputil /delete-driver if needed."
Write-Host "Remember: after removing UpperFilters, reboot to restore normal input stack."
