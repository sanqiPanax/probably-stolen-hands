# Dev helper: wait for the game to exit, drop the freshly built mod DLL in, relaunch.
# Usage:  powershell -ExecutionPolicy Bypass -File scripts\dev_swap.ps1 [-TimeoutSec 1800]
param(
    [int]$TimeoutSec = 1800,
    [string]$GameExe = 'Probably Stolen',
    [string]$SteamUrl = 'steam://rungameid/4348910'
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$src = Join-Path $repo 'mod\bin\Release\SpireHands.dll'
$dst = 'E:\steam\steamapps\common\Probably Stolen\Mods\SpireHands\SpireHands.dll'

function Say([string]$text) { Write-Host ('[{0}] {1}' -f (Get-Date -Format 'HH:mm:ss'), $text) }

if (-not (Test-Path $src)) { throw "build output missing: $src" }

Say "waiting for $GameExe to exit (timeout ${TimeoutSec}s)"
$deadline = (Get-Date).AddSeconds($TimeoutSec)
while ((Get-Date) -lt $deadline) {
    if (-not (Get-Process -Name $GameExe -ErrorAction SilentlyContinue)) { break }
    Start-Sleep -Seconds 2
}
if (Get-Process -Name $GameExe -ErrorAction SilentlyContinue) { throw 'game still running, giving up' }
Say 'game closed'

Start-Sleep -Seconds 4
$ok = $false
for ($i = 0; $i -lt 15; $i++) {
    try { Copy-Item $src $dst -Force -ErrorAction Stop; $ok = $true; break }
    catch { Start-Sleep -Seconds 2 }
}
if (-not $ok) { throw "could not overwrite $dst (still locked?)" }

Say ('swapped, hash=' + (Get-FileHash $dst -Algorithm SHA256).Hash.Substring(0, 16))

cmd /c ('start "" "{0}"' -f $SteamUrl)
Say 'relaunched'
