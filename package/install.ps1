# GornCoop installer: MelonLoader 0.7.3 + the GornCoop mod into your GORN 2 folder.
#   install.ps1              install or update
#   install.ps1 -Uninstall   remove the mod and MelonLoader
#   install.ps1 -FindOnly    only show which GORN 2 folder it would use
#   install.ps1 -GameDir "D:\Games\GORN2"   use this folder instead of searching Steam
param([switch]$Uninstall, [string]$GameDir, [switch]$FindOnly)
$ErrorActionPreference = 'Stop'
$ML_URL  = 'https://github.com/LavaGang/MelonLoader/releases/download/v0.7.3/MelonLoader.x64.zip'
$ML_SHA  = '5B2B2F3D1CD42B59EC886C5BDC2663EDAE87A0097A4F4A8F58C0965A99DDA416'
$Here    = Split-Path -Parent $MyInvocation.MyCommand.Path

function Find-Game {
    $steam = (Get-ItemProperty 'HKCU:\Software\Valve\Steam' -ErrorAction SilentlyContinue).SteamPath
    if (-not $steam) { $steam = 'C:\Program Files (x86)\Steam' }
    $libs = @($steam)
    $vdf = Join-Path $steam 'steamapps\libraryfolders.vdf'
    if (Test-Path $vdf) {
        foreach ($m in [regex]::Matches((Get-Content $vdf -Raw), '"path"\s+"([^"]+)"')) { $libs += $m.Groups[1].Value -replace '\\', '\' }
    }
    foreach ($l in $libs | Select-Object -Unique) {
        $d = Join-Path $l 'steamapps\common\GORN2'
        if (Test-Path (Join-Path $d 'GORN2.exe')) { return $d }
    }
    return $null
}

if (-not $GameDir) { $GameDir = Find-Game }
if (-not $GameDir -or -not (Test-Path (Join-Path $GameDir 'GORN2.exe'))) {
    Write-Host 'GORN 2 not found. Run again with -GameDir "<folder with GORN2.exe>".' -ForegroundColor Red; exit 1
}
Write-Host "GORN 2 folder: $GameDir"
if ($FindOnly) { exit 0 }
if (Get-Process GORN2 -ErrorAction SilentlyContinue) { Write-Host 'Close GORN 2 first.' -ForegroundColor Red; exit 1 }

if ($Uninstall) {
    foreach ($p in 'Mods\GornCoop.dll', 'version.dll', 'MelonLoader', 'Mods', 'Plugins', 'UserLibs', 'UserData') {
        $f = Join-Path $GameDir $p
        if (-not (Test-Path $f)) { continue }
        # Mods/Plugins/UserLibs/UserData: only remove when empty or ours, never other people's mods.
        if ($p -in 'Mods', 'Plugins', 'UserLibs', 'UserData') {
            if ($p -eq 'UserData') { Remove-Item (Join-Path $f 'MelonPreferences.cfg') -ErrorAction SilentlyContinue }
            if (-not (Get-ChildItem $f -Force)) { Remove-Item $f -Force }
            continue
        }
        Remove-Item $f -Recurse -Force
    }
    Write-Host 'Removed. The game is back to normal (Steam "Verify integrity" also restores it).' -ForegroundColor Green
    exit 0
}

# MelonLoader (pinned version, checked by SHA-256)
if (-not (Test-Path (Join-Path $GameDir 'MelonLoader\net6\MelonLoader.dll'))) {
    $zip = Join-Path $env:TEMP 'GornCoop-MelonLoader.x64.zip'
    Write-Host 'Downloading MelonLoader 0.7.3 ...'
    Invoke-WebRequest -Uri $ML_URL -OutFile $zip -UseBasicParsing
    $sha = (Get-FileHash $zip -Algorithm SHA256).Hash
    if ($sha -ne $ML_SHA) { Remove-Item $zip; Write-Host "MelonLoader download has the wrong checksum ($sha). Stopped." -ForegroundColor Red; exit 1 }
    Expand-Archive -Path $zip -DestinationPath $GameDir -Force
    Remove-Item $zip
    Write-Host 'MelonLoader installed.'
} else { Write-Host 'MelonLoader already there.' }

New-Item -ItemType Directory -Force (Join-Path $GameDir 'Mods') | Out-Null
Copy-Item (Join-Path $Here 'GornCoop.dll') (Join-Path $GameDir 'Mods\GornCoop.dll') -Force
Write-Host 'GornCoop installed. Start GORN 2 from Steam. The first start with MelonLoader takes a few minutes.' -ForegroundColor Green
