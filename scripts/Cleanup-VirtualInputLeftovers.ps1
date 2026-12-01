#Requires -RunAsAdministrator
# Remove leftover GameViewer / ToDesk / AweSun (Oray) virtual display & input drivers.
# Does NOT touch official ASTER (mutectl / mutesv / mutenx).

$ErrorActionPreference = 'Continue'
$logPath = Join-Path $env:TEMP 'cleanup-virtual-hid.log'
function Log([string]$m) {
    $line = '{0} {1}' -f (Get-Date -Format 'HH:mm:ss'), $m
    Add-Content -Path $logPath -Value $line -Encoding UTF8
    Write-Host $line
}

Set-Content -Path $logPath -Value ('{0} begin' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss')) -Encoding UTF8
Log 'Cleanup GameViewer / ToDesk / AweSun leftovers (ASTER kept)'

Get-Process | Where-Object { $_.Name -match '^(AweSun|ToDesk|Todesk|GameViewer|Sunlogin)' } | ForEach-Object {
    try {
        Stop-Process -Id $_.Id -Force -ErrorAction Stop
        Log "Killed $($_.Name) pid=$($_.Id)"
    } catch {
        Log "Kill fail $($_.Name): $($_.Exception.Message)"
    }
}

$instanceIds = New-Object System.Collections.Generic.List[string]
foreach ($id in @('ROOT\DISPLAY\0001', 'ROOT\MEDIA\0000')) { $instanceIds.Add($id) }
Get-PnpDevice -ErrorAction SilentlyContinue | Where-Object {
    $_.FriendlyName -match 'ToDesk|Todesk|GameViewer|GVINPUT|Oray' -or
    $_.InstanceId -match 'TDIDD|GAMEVIEWER|GVINPUT|ORAYIDD|TODESK'
} | ForEach-Object { $instanceIds.Add($_.InstanceId) }

foreach ($id in ($instanceIds | Select-Object -Unique)) {
    try {
        Disable-PnpDevice -InstanceId $id -Confirm:$false -ErrorAction SilentlyContinue
        Remove-PnpDevice -InstanceId $id -Confirm:$false -ErrorAction SilentlyContinue
        Log "Removed device $id"
    } catch {
        Log "Device $id : $($_.Exception.Message)"
    }
}

foreach ($svc in @('ToDeskAudio', 'OrayVGC', 'OrayUSBVHCI', 'gvinputmf', 'SunloginService')) {
    sc.exe stop $svc | Out-Null
    Log "stop $svc exit=$LASTEXITCODE"
}
Start-Sleep -Seconds 1

$wantedOrig = @(
    'gvinputmf.inf',
    'gamevieweridddriver.inf',
    'tdidd.inf',
    'todeskaudio.inf',
    'orayidddriver.inf',
    'orayvgc.inf',
    'orayusbvhci.inf'
)
$enum = pnputil /enum-drivers | Out-String
$blocks = [regex]::Split($enum, 'Published Name:\s*')
$oemList = New-Object System.Collections.Generic.List[string]
foreach ($block in $blocks) {
    if ($block -notmatch 'Original Name:\s*(\S+)') { continue }
    $orig = $Matches[1]
    if ($wantedOrig | Where-Object { $_ -ieq $orig }) {
        $oem = (($block -split '\r?\n')[0]).Trim()
        if ($oem -match '^oem\d+\.inf$') {
            $oemList.Add($oem)
            Log "Mapped $orig -> $oem"
        }
    }
}
if ($oemList.Count -eq 0) {
    foreach ($fallback in @('oem26.inf', 'oem27.inf', 'oem37.inf', 'oem38.inf', 'oem39.inf', 'oem40.inf', 'oem41.inf')) {
        $oemList.Add($fallback)
    }
    Log 'Parser missed names, using fallback oem list'
}

foreach ($oem in ($oemList | Select-Object -Unique)) {
    $out = cmd /c "pnputil /delete-driver $oem /uninstall /force" 2>&1 | Out-String
    Log ("pnputil {0}: {1}" -f $oem, $out.Trim())
}

foreach ($svc in @('ToDeskAudio', 'OrayVGC', 'OrayUSBVHCI', 'gvinputmf', 'SunloginService')) {
    sc.exe delete $svc | Out-Null
    Log "sc delete $svc exit=$LASTEXITCODE"
}

$runKeys = @(
    'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run',
    'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run',
    'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run'
)
foreach ($rk in $runKeys) {
    if (-not (Test-Path $rk)) { continue }
    $item = Get-Item $rk
    foreach ($n in $item.GetValueNames()) {
        $v = $item.GetValue($n)
        if ($n -eq 'mutectl') { continue }
        if ($n -match 'AweSun|ToDesk|GameViewer|Sunlogin' -or "$v" -match 'AweSun|ToDesk|GameViewer|Sunlogin') {
            Remove-ItemProperty -Path $rk -Name $n -Force
            Log "Removed Run $rk\$n"
        }
    }
}

Get-ScheduledTask -ErrorAction SilentlyContinue | Where-Object {
    $_.TaskName -match 'ToDesk|AweSun|Sunlogin|GameViewer|Oray' -or $_.TaskPath -match 'ToDesk|AweSun|Oray'
} | ForEach-Object {
    Unregister-ScheduledTask -TaskName $_.TaskName -TaskPath $_.TaskPath -Confirm:$false
    Log "Removed task $($_.TaskPath)$($_.TaskName)"
}

foreach ($f in @(
    "$env:SystemRoot\System32\drivers\gvinputmf.sys",
    "$env:SystemRoot\System32\drivers\ToDeskAudio.sys",
    "$env:SystemRoot\System32\drivers\OrayUSBVHCI.sys",
    "$env:SystemRoot\System32\drivers\OrayVGC.sys",
    "$env:SystemRoot\System32\drivers\tdidd.sys",
    "$env:SystemRoot\System32\drivers\orayidd.sys"
)) {
    if (Test-Path $f) {
        try {
            Remove-Item $f -Force
            Log "Deleted $f"
        } catch {
            Log "Locked $f : $($_.Exception.Message)"
        }
    }
}

$dirs = @(
    'D:\APP\sun',
    "$env:LOCALAPPDATA\GameViewer",
    "$env:APPDATA\AweSun",
    "$env:APPDATA\Oray",
    'C:\ProgramData\Oray',
    "$env:LOCALAPPDATA\ToDesk",
    "$env:APPDATA\ToDesk",
    'C:\ProgramData\ToDesk',
    'C:\ProgramData\Todesk'
)
foreach ($d in $dirs) {
    if (Test-Path $d) {
        try {
            Remove-Item $d -Recurse -Force
            Log "Deleted dir $d"
        } catch {
            Log "Dir fail $d : $($_.Exception.Message)"
        }
    }
}

foreach ($k in @(
    'HKLM:\SOFTWARE\Oray',
    'HKLM:\SOFTWARE\WOW6432Node\Oray',
    'HKLM:\SOFTWARE\ToDesk',
    'HKLM:\SOFTWARE\WOW6432Node\ToDesk',
    'HKCU:\SOFTWARE\Oray',
    'HKCU:\SOFTWARE\ToDesk',
    'HKCU:\SOFTWARE\GameViewer',
    'HKCU:\SOFTWARE\Oraycn'
)) {
    if (Test-Path $k) {
        Remove-Item $k -Recurse -Force
        Log "Deleted $k"
    }
}

Log 'DONE'
Write-Host "Log: $logPath" -ForegroundColor Green
