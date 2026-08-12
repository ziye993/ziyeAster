#Requires -RunAsAdministrator
<#
  Boot safety watchdog (no .NET publish required).
  Waits N seconds, then removes ZiyeAster UpperFilters / service / sys and reboots
  unless KEEP flag exists.
#>
param(
    [int]$Seconds = 20,
    [switch]$Ui
)

$ErrorActionPreference = "Continue"
$rescue = "C:\ZiyeAsterRescue"
$log = Join-Path $rescue "safety-watchdog.log"
$keepFlag = Join-Path $rescue "KEEP_DRIVER.flag"
$filterName = "ZiyeAsterHidFilter"
$kbd = "{4D36E96B-E325-11CE-BFC1-08002BE10318}"
$mou = "{4D36E96F-E325-11CE-BFC1-08002BE10318}"

function Write-Log([string]$msg) {
    $line = "{0} {1}" -f (Get-Date -Format "yyyy-MM-dd HH:mm:ss"), $msg
    try { Add-Content -Path $log -Value $line -Encoding UTF8 } catch {}
    Write-Host $line
}

function Remove-UpperFilter([string]$guid) {
    $key = "HKLM:\SYSTEM\CurrentControlSet\Control\Class\$guid"
    if (-not (Test-Path $key)) { return }
    $raw = (Get-ItemProperty -Path $key -Name UpperFilters -ErrorAction SilentlyContinue).UpperFilters
    if ($null -eq $raw) { return }
    $list = @()
    if ($raw -is [string]) { $list = @($raw) } else { $list = @($raw) }
    $next = @($list | Where-Object { $_ -and ($_ -ne $filterName) })
    if (($next -join ",") -eq ($list -join ",")) { return }
    if ($next.Count -eq 0) {
        Remove-ItemProperty -Path $key -Name UpperFilters -ErrorAction SilentlyContinue
    } else {
        Set-ItemProperty -Path $key -Name UpperFilters -Type MultiString -Value $next
    }
    Write-Log "UpperFilters cleaned on $guid"
}

function Uninstall-All {
    Write-Log "UninstallAll begin"
    Remove-UpperFilter $kbd
    Remove-UpperFilter $mou
    try { sc.exe stop $filterName | Out-Null } catch {}
    try { sc.exe delete $filterName | Out-Null } catch {}
    $sys = Join-Path $env:SystemRoot "System32\drivers\$filterName.sys"
    try { if (Test-Path $sys) { Remove-Item $sys -Force } } catch {}
    try { Unregister-ScheduledTask -TaskName "SafetyWatchdog" -TaskPath "\ZiyeAster\" -Confirm:$false -ErrorAction SilentlyContinue } catch {}
    Write-Log "UninstallAll done"
}

New-Item -ItemType Directory -Force -Path $rescue | Out-Null
Write-Log "Controller started. seconds=$Seconds ui=$Ui"

if ($Ui) {
    # Manual keep helper: create flag and exit.
    New-Item -ItemType File -Path $keepFlag -Force | Out-Null
    Write-Log "KEEP flag created by --ui"
    try {
        Add-Type -AssemblyName System.Windows.Forms
        [System.Windows.Forms.MessageBox]::Show(
            "已写入 KEEP 标志：本轮不自动卸载驱动。",
            "ZiyeAster Safety",
            [System.Windows.Forms.MessageBoxButtons]::OK,
            [System.Windows.Forms.MessageBoxIcon]::Information) | Out-Null
    } catch {}
    exit 0
}

# Best-effort visible prompt when interactive session exists.
$job = $null
try {
    $job = Start-Job -ScriptBlock {
        param($sec, $flag)
        try {
            Add-Type -AssemblyName System.Windows.Forms
            $r = [System.Windows.Forms.MessageBox]::Show(
                ("开机安全倒计时 {0} 秒。`n键鼠正常请点 Yes 暂时保留驱动。`n否则到期自动卸载并重启。" -f $sec),
                "ZiyeAster Safety",
                [System.Windows.Forms.MessageBoxButtons]::YesNo,
                [System.Windows.Forms.MessageBoxIcon]::Warning,
                [System.Windows.Forms.MessageBoxDefaultButton]::Button2)
            if ($r -eq [System.Windows.Forms.DialogResult]::Yes) {
                New-Item -ItemType File -Path $flag -Force | Out-Null
            }
        } catch {}
    } -ArgumentList $Seconds, $keepFlag
} catch {}

$deadline = (Get-Date).AddSeconds($Seconds)
while ((Get-Date) -lt $deadline) {
    if (Test-Path $keepFlag) {
        Write-Log "KEEP flag present. Skipping uninstall."
        if ($job) { Stop-Job $job -Force -ErrorAction SilentlyContinue; Remove-Job $job -Force -ErrorAction SilentlyContinue }
        Remove-Item $keepFlag -Force -ErrorAction SilentlyContinue
        exit 0
    }
    Start-Sleep -Milliseconds 200
}

if ($job) { Stop-Job $job -Force -ErrorAction SilentlyContinue; Remove-Job $job -Force -ErrorAction SilentlyContinue }

if (Test-Path $keepFlag) {
    Write-Log "KEEP flag at deadline. Skipping uninstall."
    Remove-Item $keepFlag -Force -ErrorAction SilentlyContinue
    exit 0
}

Write-Log "Timeout without KEEP. Uninstalling filter."
Uninstall-All
Write-Log "Rebooting..."
shutdown.exe /r /t 3 /c "ZiyeAster safety: driver uninstalled"
