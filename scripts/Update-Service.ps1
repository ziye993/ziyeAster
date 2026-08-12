#Requires -RunAsAdministrator
# Quick update: publish service+agent and restart ZiyeAster (does not kill panel).
param([string]$Configuration = "Debug")
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$publishDir = Join-Path $root "artifacts\service"
$agentDst = "C:\ProgramData\ZiyeAster\agent"

Write-Host "Stopping ZiyeAster service + SeatAgent + DisplayHost..."
Stop-Service ZiyeAster -Force -ErrorAction SilentlyContinue
Get-Process ZiyeAster.SeatAgent,ZiyeAster.DisplayHost -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 2
Get-Process ZiyeAster.SeatAgent,ZiyeAster.DisplayHost -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue

Write-Host "Publishing service/agent/display..."
dotnet publish (Join-Path $root "src\service\ZiyeAster.Service\ZiyeAster.Service.csproj") -c $Configuration -o $publishDir --nologo
if ($LASTEXITCODE -ne 0) { throw "service publish failed" }
dotnet publish (Join-Path $root "src\agent\ZiyeAster.SeatAgent\ZiyeAster.SeatAgent.csproj") -c $Configuration -o $publishDir --nologo
if ($LASTEXITCODE -ne 0) { throw "agent publish failed" }
dotnet publish (Join-Path $root "src\display\ZiyeAster.DisplayHost\ZiyeAster.DisplayHost.csproj") -c $Configuration -o $publishDir --nologo
if ($LASTEXITCODE -ne 0) { throw "display host publish failed" }

# Seed shared agent + display host paths
$agentSrc = Join-Path $publishDir "ZiyeAster.SeatAgent.exe"
$agentDst = "C:\ProgramData\ZiyeAster\agent"
$displayDst = "C:\ProgramData\ZiyeAster\display"
if (Test-Path $agentSrc) {
  New-Item -ItemType Directory -Force -Path $agentDst | Out-Null
  Get-ChildItem (Join-Path $publishDir "ZiyeAster.*") | ForEach-Object {
    $dest = Join-Path $agentDst $_.Name
    $ok = $false
    for ($i = 0; $i -lt 8; $i++) {
      try {
        Copy-Item $_.FullName $dest -Force -ErrorAction Stop
        $ok = $true
        break
      } catch {
        Get-Process ZiyeAster.SeatAgent -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
        Start-Sleep -Milliseconds 400
      }
    }
    if (-not $ok) { throw "Failed to copy $($_.Name) to $agentDst (still locked)." }
  }
  icacls $agentDst /grant "Users:(OI)(CI)RX" /T | Out-Null
  Write-Host "Agent seeded to $agentDst"
}

$displaySrc = Join-Path $publishDir "ZiyeAster.DisplayHost.exe"
if (Test-Path $displaySrc) {
  New-Item -ItemType Directory -Force -Path $displayDst | Out-Null
  Copy-Item (Join-Path $publishDir "ZiyeAster.DisplayHost*") $displayDst -Force -ErrorAction SilentlyContinue
  Copy-Item (Join-Path $publishDir "ZiyeAster.Shared*") $displayDst -Force -ErrorAction SilentlyContinue
  Get-ChildItem $publishDir -Filter "*.dll" | Copy-Item -Destination $displayDst -Force -ErrorAction SilentlyContinue
  icacls $displayDst /grant "Users:(OI)(CI)RX" /T | Out-Null
  Write-Host "DisplayHost seeded to $displayDst"
}

$panelDir = Join-Path $root "artifacts\panel"
dotnet publish (Join-Path $root "src\panel\ZiyeAster.Panel\ZiyeAster.Panel.csproj") -c $Configuration -o $panelDir --nologo
if ($LASTEXITCODE -ne 0) { throw "panel publish failed" }
Write-Host "Panel published: $panelDir\ZiyeAster.Panel.exe"

sc.exe config ZiyeAster start= auto | Out-Null
Start-Service ZiyeAster
Start-Sleep -Seconds 1

Get-Service ZiyeAster | Format-List Name, Status, StartType
Write-Host "Done. Open NEW panel: $panelDir\ZiyeAster.Panel.exe" -ForegroundColor Green
Write-Host "Right column: 座位 2 密码 (blue label) -> type 0112 -> 保存配置 -> 启用"

# Always refresh seat2 password seed if no dpapi store yet
$data = "C:\ProgramData\ZiyeAster"
New-Item -ItemType Directory -Force -Path $data | Out-Null
$seed = Join-Path $data "seat2.password.seed"
if (-not (Test-Path (Join-Path $data "credentials.dpapi"))) {
    @("zwd", "0112") | Set-Content -Path $seed -Encoding UTF8
    Write-Host "Seeded $seed (zwd / 0112) — Enable can import without typing once"
}
