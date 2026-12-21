# Starts the test copy of GORN 2 with the mod and SteamVR's null HMD, waits for the bridge.
param(
  [string]$Game = "$PSScriptRoot\..\..\gorn2-test",
  [string]$LogDir = "$PSScriptRoot\..\..\gorn2-logs",
  [string]$Tag = "run",
  [int]$WaitSec = 240,
  [switch]$FreshVR
)
$ErrorActionPreference = 'Stop'
$Game = (Resolve-Path $Game).Path
Get-Process GORN2 -ErrorAction SilentlyContinue | Stop-Process -Force
while (Get-Process GORN2 -ErrorAction SilentlyContinue) { Start-Sleep -Milliseconds 300 }
# -FreshVR restarts SteamVR (a long-idle null HMD session once left the game waiting).
if ($FreshVR) {
  Get-Process vrserver,vrcompositor,vrmonitor,vrdashboard,vrwebhelper,vrstartup,steamvr_room_setup -ErrorAction SilentlyContinue | Stop-Process -Force
  Start-Sleep -Seconds 2
}
New-Item -ItemType Directory -Force "$Game\Mods" | Out-Null
Copy-Item "$PSScriptRoot\..\bin\GornCoop.dll" "$Game\Mods\GornCoop.dll" -Force
# SteamVR room setup closes the game when the null HMD has no play area: keep it from starting.
Get-Process steamvr_room_setup -ErrorAction SilentlyContinue | Stop-Process -Force
Remove-Item "$Game\bridge-endpoint.json" -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $LogDir | Out-Null
$log = Join-Path (Resolve-Path $LogDir).Path ("{0}-{1:yyyyMMdd-HHmmss}.log" -f $Tag, (Get-Date))
$env:GORNCOOP_BRIDGE = "1"; $env:DOTNET_DbgEnableMiniDump = "1"; $env:DOTNET_DbgMiniDumpType = "2"; $env:DOTNET_DbgMiniDumpName = (Join-Path (Resolve-Path $LogDir).Path "crash-%p.dmp")
$p = Start-Process "$Game\GORN2.exe" -ArgumentList "-force-d3d11","-logFile",$log -WorkingDirectory $Game -PassThru
$deadline = (Get-Date).AddSeconds($WaitSec)
while ((Get-Date) -lt $deadline) {
  if ($p.HasExited) { Write-Output "EXITED code=$($p.ExitCode) log=$log"; exit 1 }
  Get-Process steamvr_room_setup -ErrorAction SilentlyContinue | Stop-Process -Force
  if (Test-Path "$Game\bridge-endpoint.json") { Write-Output "READY pid=$($p.Id) log=$log"; Get-Content "$Game\bridge-endpoint.json"; exit 0 }
  Start-Sleep -Milliseconds 500
}
Write-Output "TIMEOUT log=$log"; exit 2
