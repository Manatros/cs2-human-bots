<#
.SYNOPSIS
    VAC-isolated offline launcher for CS2 HumanBots.
.DESCRIPTION
    Always passes -insecure +sv_lan 1 and refuses to launch if CS2 is already running
    or if the sandbox points inside a Steam library folder.
#>
[CmdletBinding()]
param(
    [ValidatePattern('^[a-zA-Z0-9_/\-]+\z')]
    [string]$Map = 'de_dust2',
    [ValidatePattern('^[a-z0-9_]+\z')]
    [string]$Rank = 'p15k',
    [ValidatePattern('^[a-z0-9_,]*\z')]
    [string]$TeamT = '',
    [ValidatePattern('^[a-z0-9_,]*\z')]
    [string]$TeamCT = '',
    [string]$SandboxDir = '',
    [switch]$Dedicated
)

$ErrorActionPreference = 'Stop'

function Get-NormalizedPath([string]$Path) {
    $full = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path)
    return [System.IO.Path]::GetFullPath($full).TrimEnd('\')
}

function Find-SteamCs2 {
    $libs = New-Object System.Collections.Generic.List[string]
    $steamPath = (Get-ItemProperty 'HKCU:\Software\Valve\Steam' -ErrorAction SilentlyContinue).SteamPath
    if ($steamPath) {
        $steamPath = $steamPath.Replace('/', '\')
        $libs.Add($steamPath)
        $vdf = Join-Path $steamPath 'steamapps\libraryfolders.vdf'
        if (Test-Path -LiteralPath $vdf) {
            foreach ($m in [regex]::Matches([IO.File]::ReadAllText($vdf), '"path"\s+"([^"]+)"')) {
                $libs.Add(($m.Groups[1].Value -replace '\\\\', '\'))
            }
        }
    }
    foreach ($lib in ($libs | Select-Object -Unique)) {
        $cand = Join-Path $lib 'steamapps\common\Counter-Strike Global Offensive'
        if (Test-Path -LiteralPath (Join-Path $cand 'game\bin\win64\cs2.exe')) { $cand }
    }
}

$marker = $null
$cfgFile = Join-Path $env:LOCALAPPDATA 'cs2-human-bots\sandbox.json'
if (Test-Path -LiteralPath $cfgFile) { $marker = Get-Content -LiteralPath $cfgFile -Raw | ConvertFrom-Json }
if (-not $SandboxDir) {
    if (-not $marker) { throw 'Sandbox not configured. Run installer/install_sandbox.ps1 first.' }
    $SandboxDir = $marker.sandbox
}
$SandboxDir = Get-NormalizedPath $SandboxDir

# HARD VAC SAFETY GUARDS
if ($SandboxDir.StartsWith('\\') -or ($SandboxDir + '\').IndexOf('\steamapps\', [StringComparison]::OrdinalIgnoreCase) -ge 0) {
    throw "VAC SAFETY ABORT: Refusing to launch mods from a Steam library or UNC path: $SandboxDir"
}
$steamDirs = @(Find-SteamCs2)
if ($marker -and $marker.steamReadOnly) { $steamDirs += $marker.steamReadOnly }
foreach ($steam in $steamDirs) {
    $steam = (Get-NormalizedPath $steam) + '\'
    if (($SandboxDir + '\').StartsWith($steam, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'VAC SAFETY ABORT: Refusing to launch mods from inside your Steam CS2 directory!'
    }
}
foreach ($rel in @('game\bin\win64', 'game\csgo\cfg', 'game\csgo\addons\counterstrikesharp\plugins\HumanBots')) {
    $current = Join-Path $SandboxDir $rel
    while ($current) {
        if ((Test-Path -LiteralPath $current) -and ((Get-Item -LiteralPath $current -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "VAC SAFETY ABORT: junction/symlink in the sandbox path: $current"
        }
        $current = [System.IO.Path]::GetDirectoryName($current)
    }
}
if (Get-Process cs2 -ErrorAction SilentlyContinue) {
    throw 'VAC SAFETY ABORT: Another cs2.exe process is already running. Close CS2 first before launching the offline sandbox.'
}

$exe = Join-Path $SandboxDir 'game\bin\win64\cs2.exe'
$plugin = Join-Path $SandboxDir 'game\csgo\addons\counterstrikesharp\plugins\HumanBots'
foreach ($required in @($exe, (Join-Path $plugin 'HumanBots.dll'), (Join-Path $plugin 'personalities.json'))) {
    if (-not (Test-Path -LiteralPath $required)) {
        throw "Missing: $required. Run installer/install_sandbox.ps1 (with -BotImproverDir) first."
    }
}

$lines = @("humanbots_rank `"$Rank`"")
if ($TeamT)  { $lines += "humanbots_team_t `"$TeamT`"" }
if ($TeamCT) { $lines += "humanbots_team_ct `"$TeamCT`"" }
$autorun = Join-Path $SandboxDir 'game\csgo\cfg\humanbots_autorun.cfg'
# Remove first: never write through a hardlink.
if (Test-Path -LiteralPath $autorun) { Remove-Item -LiteralPath $autorun -Force }
[IO.File]::WriteAllLines($autorun, [string[]]$lines)

# "+exec" on the command line can run before the map and CounterStrikeSharp plugins are loaded.
# The game mode server cfgs run on every map load, so hook them too (sandbox copies only).
$hook = 'exec humanbots_autorun // # humanbots-autorun'
foreach ($name in @('gamemode_competitive_server.cfg', 'gamemode_casual_server.cfg')) {
    $cfg = Join-Path $SandboxDir "game\csgo\cfg\$name"
    $keep = @()
    if (Test-Path -LiteralPath $cfg) {
        $keep = @([IO.File]::ReadAllLines($cfg) | Where-Object { $_ -notmatch '# humanbots-autorun' })
        # Remove first: never write through a hardlink or symlink.
        Remove-Item -LiteralPath $cfg -Force
    }
    [IO.File]::WriteAllLines($cfg, [string[]]($keep + $hook))
}

$argsList = @(
    '-insecure',          # MANDATORY: disables VAC and prevents joining VAC-secured servers
    '+sv_lan', '1',
    '+sv_cheats', '1',
    '+map', $Map,
    '+exec', 'humanbots_autorun'
)
if ($Dedicated) { $argsList = @('-dedicated') + $argsList }

Write-Host "Launching VAC-isolated offline sandbox: $exe $($argsList -join ' ')" -ForegroundColor Green
Start-Process -FilePath $exe -ArgumentList $argsList -WorkingDirectory (Split-Path $exe)
