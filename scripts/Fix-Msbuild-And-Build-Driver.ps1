#Requires -RunAsAdministrator

# ZiyeAsterEncodingInit: fix Chinese display under Windows PowerShell 5.1
try {
  $OutputEncoding = [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
  if ($Host.Name -eq 'ConsoleHost') { chcp 65001 | Out-Null }
} catch {}
<#
.SYNOPSIS
  Fix corrupted VS MSBuild ImportBefore file (nul-filled), then build the KMDF driver.
#>
$ErrorActionPreference = "Stop"
$importBefore = "D:\APP\VS\Prod\MSBuild\Current\Microsoft.Common.targets\ImportBefore"
$path = Join-Path $importBefore "Microsoft.Net.CoreRuntime.ImportBefore.targets"

# Move ANY broken/bak copies OUT of ImportBefore (MSBuild loads all *.targets there).
Get-ChildItem $importBefore -Filter "Microsoft.Net.CoreRuntime.ImportBefore.targets*" -ErrorAction SilentlyContinue |
    ForEach-Object {
        $dest = Join-Path $env:TEMP ($_.Name + ".moved-" + (Get-Date -Format "yyyyMMddHHmmss"))
        Move-Item $_.FullName $dest -Force
        Write-Host "Moved broken import: $($_.FullName) -> $dest"
    }

@'
<?xml version="1.0" encoding="utf-8"?>
<Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
</Project>
'@ | Set-Content -Path $path -Encoding UTF8

$root = Split-Path -Parent $PSScriptRoot
$proj = Join-Path $root "src\driver\ZiyeAsterHidFilter\ZiyeAsterHidFilter.vcxproj"
cmd /c "call `"D:\APP\VS\Prod\Common7\Tools\VsDevCmd.bat`" -arch=amd64 -host_arch=amd64 >nul && msbuild `"$proj`" /p:Configuration=Debug /p:Platform=x64 /v:minimal"
if ($LASTEXITCODE -ne 0) {
    Write-Warning "MSBuild still failed. Prefer: scripts\Build-Driver-Manual.cmd"
    exit $LASTEXITCODE
}
