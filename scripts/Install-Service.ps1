#Requires -RunAsAdministrator
param(
    [string]$Configuration = "Debug"
)

try {
  $OutputEncoding = [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
  if ($Host.Name -eq 'ConsoleHost') { chcp 65001 | Out-Null }
} catch {}

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$serviceProj = Join-Path $root "src\service\ZiyeAster.Service\ZiyeAster.Service.csproj"
$agentProj = Join-Path $root "src\agent\ZiyeAster.SeatAgent\ZiyeAster.SeatAgent.csproj"
$displayProj = Join-Path $root "src\display\ZiyeAster.DisplayHost\ZiyeAster.DisplayHost.csproj"
$panelProj = Join-Path $root "src\panel\ZiyeAster.Panel\ZiyeAster.Panel.csproj"
$publishDir = Join-Path $root "artifacts\service"
$panelDir = Join-Path $root "artifacts\panel"

$existing = Get-Service -Name "ZiyeAster" -ErrorAction SilentlyContinue
if ($existing -and $existing.Status -ne "Stopped") {
    Stop-Service ZiyeAster -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
}
Get-Process ZiyeAster.Panel -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue

Write-Host "Publishing service/agent/display/panel..."
dotnet publish $serviceProj -c $Configuration -o $publishDir --nologo
if ($LASTEXITCODE -ne 0) { throw "service publish failed" }
dotnet publish $agentProj -c $Configuration -o $publishDir --nologo
if ($LASTEXITCODE -ne 0) { throw "agent publish failed" }
dotnet publish $displayProj -c $Configuration -o $publishDir --nologo
if ($LASTEXITCODE -ne 0) { throw "display host publish failed" }
dotnet publish $panelProj -c $Configuration -o $panelDir --nologo
if ($LASTEXITCODE -ne 0) { throw "panel publish failed" }

$exe = Join-Path $publishDir "ZiyeAster.Service.exe"
if (-not (Test-Path $exe)) { throw "Missing $exe" }

$data = "C:\ProgramData\ZiyeAster"
New-Item -ItemType Directory -Force -Path $data | Out-Null
# Allow Users to write config.json
$acl = Get-Acl $data
$rule = New-Object System.Security.AccessControl.FileSystemAccessRule("Users","Modify","ContainerInherit,ObjectInherit","None","Allow")
$acl.SetAccessRule($rule)
Set-Acl -Path $data -AclObject $acl

# Seed seat2 password for auto-logon (imported+DPAPI by service/panel; seed file deleted after import)
$seed = Join-Path $data "seat2.password.seed"
if (-not (Test-Path (Join-Path $data "credentials.dpapi"))) {
    @(
        "zwd"
        "0112"
    ) | Set-Content -Path $seed -Encoding UTF8
    Write-Host "Seeded seat2 auto-logon password file: $seed"
}

$svc = Get-Service -Name "ZiyeAster" -ErrorAction SilentlyContinue
if ($svc) {
    sc.exe delete ZiyeAster | Out-Null
    Start-Sleep -Seconds 1
}

# Automatic: after reboot panel can connect without manual sc start
New-Service -Name "ZiyeAster" -BinaryPathName "`"$exe`"" -DisplayName "ZiyeAster Multiseat Service" -StartupType Automatic | Out-Null
Start-Service ZiyeAster
Start-Sleep -Seconds 1

# Pipe smoke: panel IPC is IpcConstants.PipeName = "ZiyeAster.Service"
$ok = $false
try {
    $pipe = New-Object System.IO.Pipes.NamedPipeClientStream(".", "ZiyeAster.Service", [System.IO.Pipes.PipeDirection]::InOut)
    $pipe.Connect(3000)
    $ok = $pipe.IsConnected
    $pipe.Dispose()
} catch {
    Write-Warning "Pipe smoke exception: $($_.Exception.Message)"
    $ok = $false
}
Write-Host ("Pipe smoke test: " + ($(if ($ok) { "OK" } else { "FAIL" })))
if (-not $ok) { Write-Warning "Panel may show 服务未连接 - check service ACL/pipe" }

Write-Host ""
Write-Host "Service installed. Start panel:" -ForegroundColor Green
Write-Host "  $panelDir\ZiyeAster.Panel.exe"
