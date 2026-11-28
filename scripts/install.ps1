# Installs the terminal side of Guide FFXIV Terminal (commands `ffxiv-guide` and `ff14`) on Windows,
# for the current user, without administrator rights. Works with Windows PowerShell 5.1 and PowerShell 7;
# the commands then work in CMD, PowerShell and Windows Terminal.
#
#   powershell -ExecutionPolicy Bypass -File install.ps1              install or update
#   powershell -ExecutionPolicy Bypass -File install.ps1 -AddToPath   also add the commands to the user PATH
#   powershell -ExecutionPolicy Bypass -File install.ps1 -Uninstall   remove (settings and character data are kept)
#
# No Python? Use the portable archive from the GitHub release instead (ffxiv-guide.exe, ff14.exe).

param([switch]$AddToPath, [switch]$Uninstall)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$root = Join-Path $env:LOCALAPPDATA 'ffxiv-guide'
$venv = Join-Path $root 'venv'
$bin = Join-Path $root 'bin'
$source = Join-Path (Split-Path -Parent $PSScriptRoot) 'terminal'
if (-not (Test-Path (Join-Path $source 'pyproject.toml'))) {
    $source = 'git+https://github.com/alphaziod/guide-ffxiv-terminal#subdirectory=terminal'
}

function Set-UserPath([string]$folder, [bool]$add) {
    $current = [Environment]::GetEnvironmentVariable('Path', 'User')
    $parts = @($current -split ';' | Where-Object { $_ -and ($_.TrimEnd('\') -ne $folder.TrimEnd('\')) })
    if ($add) { $parts += $folder }
    [Environment]::SetEnvironmentVariable('Path', ($parts -join ';'), 'User')
}

if ($Uninstall) {
    if (Test-Path $venv) { Remove-Item -Recurse -Force $venv }
    if (Test-Path $bin) { Remove-Item -Recurse -Force $bin }
    Set-UserPath $bin $false
    Write-Host 'Commandes retirées. Réglages et données des personnages conservés.'
    exit 0
}

$pythonExe = $null
$pythonArgs = @()
foreach ($spec in @('py|-3', 'python')) {
    $parts = $spec -split '\|'
    $extra = @($parts | Select-Object -Skip 1)
    try {
        $ok = & $parts[0] @extra -c 'import sys; print(sys.version_info >= (3, 10))' 2>$null
        if ($ok -eq 'True') { $pythonExe = $parts[0]; $pythonArgs = $extra; break }
    } catch { }
}
if (-not $pythonExe) {
    Write-Host 'Python 3.10 ou plus est introuvable.'
    Write-Host 'Installe-le (winget install Python.Python.3.12, ou python.org), puis relance ce script,'
    Write-Host "ou utilise l'archive portable de la release GitHub (aucune dépendance)."
    exit 1
}

& $pythonExe @pythonArgs -m venv $venv
$venvPython = Join-Path $venv 'Scripts\python.exe'
& $venvPython -m pip install --quiet --upgrade pip
& $venvPython -m pip install --quiet --upgrade $source

New-Item -ItemType Directory -Force -Path $bin | Out-Null
foreach ($command in @('ffxiv-guide', 'ff14')) {
    $target = Join-Path $venv "Scripts\$command.exe"
    Set-Content -Encoding ASCII -Path (Join-Path $bin "$command.cmd") -Value "@echo off`r`n`"$target`" %*"
}

$onPath = ($env:Path -split ';') -contains $bin
if ($AddToPath -and -not $onPath) {
    Set-UserPath $bin $true
    Write-Host "PATH utilisateur mis à jour ($bin). Ouvre un nouveau terminal."
} elseif (-not $onPath) {
    Write-Host "Pour taper ff14 partout, relance avec -AddToPath, ou ajoute $bin à ton PATH."
}
Write-Host 'Installé : ffxiv-guide et ff14. Essaie : ff14'
Write-Host 'Notifications : ff14 --veille (ff14 --veille --test pour vérifier).'
