<#
.SYNOPSIS
    VAC-isolated offline launcher for CS2 HumanBots.
.DESCRIPTION
    Always passes -insecure +sv_lan 1 and refuses to launch if CS2 is already running
    or if the sandbox points inside a Steam library folder.
.PARAMETER Speech
    1 (default) starts the local speech server for AI voices if it is installed, 0 leaves it off.
.PARAMETER VoiceOrders
    1 (default) enables F9 push-to-talk orders on the LAN listen server if local recognition is installed.
    0 leaves microphone input off.
.PARAMETER DryRun
    Runs all safety checks and prints what would be written and launched (JSON).
    Writes nothing and starts nothing.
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
    [switch]$Dedicated,
    [ValidateSet('', 'friendgroup', 'silver', 'balanced', 'faceit10', 'pro', 'soloq')]
    [string]$Preset = '',
    [ValidateRange(-1, 2)]
    [int]$Chat = -1,
    [ValidateRange(-1, 1)]
    [int]$Voice = -1,
    [ValidateRange(-1, 1)]
    [int]$AllChat = -1,
    [ValidateRange(0, 1)]
    [int]$Speech = 1,
    [ValidateRange(0, 1)]
    [int]$VoiceOrders = 1,
    [ValidatePattern('^([0-9](\.[0-9]{1,3})?)?\z')]
    [string]$AimFeel = '',
    [ValidateSet('', 'rules', 'external')]
    [string]$IglMode = '',
    [ValidatePattern('^([a-zA-Z]{2,3}(-[a-zA-Z]{2,4})?|auto)?\z')]
    [string]$Lang = '',
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'

$aimFeelValue = $null
if ($AimFeel) {
    $aimFeelValue = [double]::Parse($AimFeel, [Globalization.CultureInfo]::InvariantCulture)
    if ($aimFeelValue -lt 0.5 -or $aimFeelValue -gt 1.5) { throw "-AimFeel must be between 0.5 and 1.5, got $AimFeel" }
}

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

if ($Preset) { $lines = @("humanbots_preset `"$($Preset.ToLowerInvariant())`"") }
else { $lines = @("humanbots_rank `"$Rank`"") }
if ($TeamT)  { $lines += "humanbots_team_t `"$TeamT`"" }
if ($TeamCT) { $lines += "humanbots_team_ct `"$TeamCT`"" }
# After the preset, so explicit choices win.
if ($Chat -ge 0)    { $lines += "humanbots_chat $Chat" }
if ($Voice -ge 0)   { $lines += "humanbots_voice $Voice" }
if ($AllChat -ge 0) { $lines += "humanbots_allchat $AllChat" }
if ($null -ne $aimFeelValue) { $lines += "humanbots_aim_feel " + $aimFeelValue.ToString('0.0##', [Globalization.CultureInfo]::InvariantCulture) }
if ($IglMode) { $lines += "humanbots_igl_mode $($IglMode.ToLowerInvariant())" }

if ($Speech -eq 0) { $lines += 'humanbots_tts 0' }
if ($Lang) { $lines += "humanbots_lang $Lang" }

$argsList = @(
    '-insecure',          # MANDATORY: disables VAC and prevents joining VAC-secured servers
    '+sv_lan', '1',
    '+sv_cheats', '1',
    '+map', $Map,
    '+exec', 'humanbots_autorun'
)
if ($Dedicated) { $argsList = @('-dedicated') + $argsList }

$autorun = Join-Path $SandboxDir 'game\csgo\cfg\humanbots_autorun.cfg'
if ($DryRun) {
    [ordered]@{
        dryRun    = $true
        sandbox   = $SandboxDir
        exe       = $exe
        arguments = @($argsList)
        autorun   = @($lines)
    } | ConvertTo-Json
    return
}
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

# Recorded voices need no speech server.
$recorded = Test-Path -Path (Join-Path $SandboxDir 'game\csgo\addons\counterstrikesharp\plugins\HumanBots\voicebank\*.hvb')
if ($Speech -eq 1 -and -not $recorded) {
    $voiceServer = Join-Path $PSScriptRoot 'voice_server.ps1'
    if (Test-Path -LiteralPath (Join-Path $env:LOCALAPPDATA 'cs2-human-bots\voices\app\pocket-tts.exe')) {
        try {
            & $voiceServer -Start
            Start-Process -FilePath (Get-Process -Id $PID).Path -WindowStyle Hidden -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$voiceServer`"", '-WatchCs2'
        }
        catch { Write-Warning "AI voices off: $($_.Exception.Message)" }
    }
    else { Write-Host 'AI voices are not installed (installer/install_extras.ps1). Bots use chat and radio.' -ForegroundColor Yellow }
}

Write-Host "Launching VAC-isolated offline sandbox: $exe $($argsList -join ' ')" -ForegroundColor Green
$voiceHelper = Join-Path $PSScriptRoot 'voice_orders.py'
$voicePython = Get-Command python.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
$previousSession = $env:HUMANBOTS_VOICE_SESSION
$session = $null
try {
    $env:HUMANBOTS_VOICE_SESSION = $null
    if ($VoiceOrders -eq 1 -and -not $Dedicated -and $voicePython -and (Test-Path -LiteralPath $voiceHelper)) {
        $session = [Guid]::NewGuid().ToString('N')
        $env:HUMANBOTS_VOICE_SESSION = $session
    }
    $gameProcess = Start-Process -FilePath $exe -ArgumentList $argsList -WorkingDirectory (Split-Path $exe) -PassThru
}
finally { $env:HUMANBOTS_VOICE_SESSION = $previousSession }
if ($session) {
    try {
        Start-Process -FilePath $voicePython.Source -WindowStyle Hidden -ArgumentList ('"{0}" --pid {1} --session {2}' -f $voiceHelper, $gameProcess.Id, $session)
    }
    catch { Write-Warning "Voice orders off: $($_.Exception.Message)" }
}
