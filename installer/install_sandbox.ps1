<#
.SYNOPSIS
    Creates a VAC-isolated CS2 sandbox outside your Steam library using NTFS hardlinks.
.DESCRIPTION
    NEVER modifies your real Steam Counter-Strike 2 installation.
    Only .vpk, .dll and .exe files are hardlinked; everything else is a real copy.
    A hardlink shares its content with the Steam file, so every write into the sandbox
    removes the target first and then creates a new file.
    Launch the sandbox exclusively via launch_offline.ps1 (-insecure +sv_lan 1).
.PARAMETER BotImproverDir
    Unpacked CS2-Bot-Improver release (the folder that contains "addons", or a parent "csgo"/"game\csgo").
.PARAMETER NoVoices
    Skips the download of the AI voices (about 190 MB).
.PARAMETER KeepNadeSystem
    Keeps the original NadeSystem instead of HumanNades.
.PARAMETER KeepBotRandomizer
    Keeps the original BotRandomizer instead of HumanSkins.
#>
[CmdletBinding()]
param(
    [string]$SteamCs2Dir,
    [string]$SandboxDir = (Join-Path $env:LOCALAPPDATA 'cs2-human-bots\sandbox'),
    [string]$BotImproverDir,
    [switch]$NoVoices,
    [switch]$KeepNadeSystem,
    [switch]$KeepBotRandomizer
)

$ErrorActionPreference = 'Stop'

function Get-NormalizedPath([string]$Path) {
    # Resolve against the PowerShell location, not the process working directory.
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
        if (Test-Path -LiteralPath (Join-Path $cand 'game\bin\win64\cs2.exe')) { return $cand }
    }
    return $null
}

function Test-PathInside([string]$Path, [string]$Root) {
    return ($Path + '\').StartsWith($Root.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)
}

function Assert-SafeSandboxPath([string]$Path, [string[]]$SteamDirs) {
    if ($Path.StartsWith('\\')) { throw "SAFETY ABORT: UNC or device paths are not allowed: $Path" }
    if (($Path + '\').IndexOf('\steamapps\', [StringComparison]::OrdinalIgnoreCase) -ge 0) {
        throw "SAFETY ABORT: SandboxDir must not be inside a Steam library (steamapps): $Path"
    }
    foreach ($steam in $SteamDirs) {
        if ((Test-PathInside $Path $steam) -or (Test-PathInside $steam $Path)) {
            throw "SAFETY ABORT: SandboxDir must not be inside or contain your Steam CS2 folder: $Path"
        }
    }
    $current = $Path
    while ($current) {
        if (Test-Path -LiteralPath $current) {
            $item = Get-Item -LiteralPath $current -Force
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw "SAFETY ABORT: junction/symlink in the sandbox path: $current"
            }
        }
        $current = [System.IO.Path]::GetDirectoryName($current)
    }
}

# A junction inside an existing sandbox could redirect writes back into Steam.
function Assert-NoReparsePointBelow([string]$Dir) {
    if (-not (Test-Path -LiteralPath $Dir)) { return }
    foreach ($item in Get-ChildItem -LiteralPath $Dir -Force) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "SAFETY ABORT: junction/symlink inside the sandbox: $($item.FullName). Remove it and re-run."
        }
        if ($item.PSIsContainer) { Assert-NoReparsePointBelow $item.FullName }
    }
}

# The only way files are copied into the sandbox: never write through an existing hardlink.
function Copy-Safe([string]$Source, [string]$Target) {
    if (Test-Path -LiteralPath $Target) { Remove-Item -LiteralPath $Target -Force }
    Copy-Item -LiteralPath $Source -Destination $Target
}

# Copies the contents of $Src into $Dst (also if $Dst already exists, so no cfg\cfg nesting).
function Copy-Tree([string]$Src, [string]$Dst, [string[]]$SkipNames = @()) {
    New-Item -ItemType Directory -Force -Path $Dst | Out-Null
    foreach ($item in Get-ChildItem -LiteralPath $Src -Force) {
        if ($SkipNames -contains $item.Name) { continue }
        $target = Join-Path $Dst $item.Name
        if ($item.PSIsContainer) { Copy-Tree $item.FullName $target $SkipNames }
        else { Copy-Safe $item.FullName $target }
    }
}

function Link-Tree([string]$Src, [string]$Dst, [string[]]$Skip = @()) {
    New-Item -ItemType Directory -Force -Path $Dst | Out-Null
    foreach ($item in Get-ChildItem -LiteralPath $Src -Force) {
        if ($Skip -contains $item.Name) { continue }
        if ($item.Name -eq 'gameinfo.gi' -or $item.Extension -in @('.log', '.mdmp', '.dem')) { continue }
        $target = Join-Path $Dst $item.Name
        if ($item.PSIsContainer) {
            Link-Tree $item.FullName $target
            continue
        }
        $mayLink = $item.Extension -in @('.vpk', '.dll', '.exe') -and $item.FullName -notmatch '\\game\\.*\\(cfg|addons)\\'
        if (-not $mayLink) {
            Copy-Safe $item.FullName $target
            continue
        }
        if (Test-Path -LiteralPath $target) {
            $old = Get-Item -LiteralPath $target -Force
            if ($old.Length -eq $item.Length -and $old.LastWriteTimeUtc -eq $item.LastWriteTimeUtc) { continue }
            # Outdated after a CS2 update: removing the sandbox name leaves the Steam file untouched.
            Remove-Item -LiteralPath $target -Force
        }
        $null = New-Item -ItemType HardLink -Path $target -Target $item.FullName
    }
}

function Add-MetamodSearchPath([string]$GameInfo) {
    $links = @(& fsutil.exe hardlink list $GameInfo)
    if ($LASTEXITCODE -ne 0 -or $links.Count -ne 1) {
        throw "SAFETY ABORT: cannot confirm that $GameInfo is a standalone file (not a hardlink). Not patching."
    }
    $text = [IO.File]::ReadAllText($GameInfo)
    if ($text -match '(?m)^[ \t]*Game[ \t]+csgo/addons/metamod[ \t]*\r?$') { return }
    $anchor = [regex]'(?m)^([ \t]*)Game([ \t]+)csgo[ \t]*(\r?)$'
    if (-not $anchor.IsMatch($text)) { throw "Could not find the 'Game csgo' search path in $GameInfo" }
    $text = $anchor.Replace($text, '${1}Game${2}csgo/addons/metamod${3}' + "`n" + '$0', 1)
    [IO.File]::WriteAllText($GameInfo, $text, (New-Object System.Text.UTF8Encoding($false)))
}

if (Get-Process cs2 -ErrorAction SilentlyContinue) {
    throw 'SAFETY ABORT: cs2.exe is running. Close CS2 and run this script again.'
}

$detected = Find-SteamCs2
if (-not $SteamCs2Dir) { $SteamCs2Dir = $detected }
if (-not $SteamCs2Dir) { throw 'Could not auto-detect Steam CS2 folder. Pass -SteamCs2Dir "<path-to-CS2>".' }
$SteamCs2Dir = Get-NormalizedPath $SteamCs2Dir
if (-not (Test-Path -LiteralPath (Join-Path $SteamCs2Dir 'game\bin\win64\cs2.exe'))) {
    throw "No CS2 installation found at $SteamCs2Dir"
}
$steamDirs = @($SteamCs2Dir)
if ($detected) { $steamDirs += Get-NormalizedPath $detected }

$SandboxDir = Get-NormalizedPath $SandboxDir
Assert-SafeSandboxPath $SandboxDir $steamDirs

# Hardlinks need the same NTFS volume.
$steamDrive = [System.IO.Path]::GetPathRoot($SteamCs2Dir)
if ($steamDrive -ne [System.IO.Path]::GetPathRoot($SandboxDir)) {
    $SandboxDir = Get-NormalizedPath (Join-Path $steamDrive 'cs2-human-bots-sandbox')
    Write-Host "Note: Using $SandboxDir so NTFS hardlinks stay on the same drive ($steamDrive) as CS2." -ForegroundColor Yellow
    Assert-SafeSandboxPath $SandboxDir $steamDirs
}
Assert-NoReparsePointBelow $SandboxDir

$improverRoot = $null
if ($BotImproverDir) {
    $BotImproverDir = Get-NormalizedPath $BotImproverDir
    $improverRoot = @($BotImproverDir, (Join-Path $BotImproverDir 'csgo'), (Join-Path $BotImproverDir 'game\csgo')) |
        Where-Object { Test-Path -LiteralPath (Join-Path $_ 'addons') } |
        Select-Object -First 1
    if (-not $improverRoot) { throw "No 'addons' folder found in -BotImproverDir $BotImproverDir" }
}

Write-Host "Source Steam CS2 (READ-ONLY): $SteamCs2Dir" -ForegroundColor Cyan
Write-Host "Isolated Sandbox target:      $SandboxDir" -ForegroundColor Green

Write-Host 'Building NTFS hardlink sandbox (Steam folder is never modified)...'
$csgo = Join-Path $SandboxDir 'game\csgo'
Link-Tree (Join-Path $SteamCs2Dir 'game\bin')  (Join-Path $SandboxDir 'game\bin')
Link-Tree (Join-Path $SteamCs2Dir 'game\core') (Join-Path $SandboxDir 'game\core')
Link-Tree (Join-Path $SteamCs2Dir 'game\csgo') $csgo -Skip @('addons','cfg','overrides','logs','replays','screenshots','shadercache')
Copy-Safe (Join-Path $SteamCs2Dir 'game\core\gameinfo.gi') (Join-Path $SandboxDir 'game\core\gameinfo.gi')
Copy-Tree (Join-Path $SteamCs2Dir 'game\csgo\cfg') (Join-Path $csgo 'cfg')
Copy-Safe (Join-Path $SteamCs2Dir 'game\csgo\gameinfo.gi') (Join-Path $csgo 'gameinfo.gi')
New-Item -ItemType Directory -Force -Path (Join-Path $csgo 'overrides') | Out-Null

if ($improverRoot) {
    Write-Host "Copying CS2-Bot-Improver files into sandbox from $improverRoot..."
    Copy-Tree $improverRoot $csgo @('gameinfo.gi')
}

# HumanBots plugin: release zip layout (.\HumanBots) or source build (.\dist\HumanBots)
$repoRoot = Split-Path -Parent $PSScriptRoot
$distDir = @((Join-Path $repoRoot 'HumanBots'), (Join-Path $repoRoot 'dist\HumanBots')) |
    Where-Object { Test-Path -LiteralPath (Join-Path $_ 'HumanBots.dll') } |
    Select-Object -First 1
$pluginDst = Join-Path $csgo 'addons\counterstrikesharp\plugins\HumanBots'
if ($distDir) {
    # BotControllerApi.dll belongs to CS2-Bot-Improver (shared folder) and must not sit next to the plugin.
    Copy-Tree $distDir $pluginDst @('BotControllerApi.dll')
    Write-Host "Installed HumanBots plugin -> $pluginDst" -ForegroundColor Green
} else {
    Write-Host 'Note: Build HumanBots first (dotnet build src/HumanBots/HumanBots.csproj -c Release -o dist/HumanBots) and re-run to copy HumanBots.dll.' -ForegroundColor Yellow
}

$gameInfo = Join-Path $csgo 'gameinfo.gi'
if (Test-Path -LiteralPath (Join-Path $csgo 'addons\metamod')) { Add-MetamodSearchPath $gameInfo }

# Save sandbox location marker
$meta = @{ sandbox = $SandboxDir; steamReadOnly = $SteamCs2Dir; created = (Get-Date -Format s) } | ConvertTo-Json
New-Item -ItemType Directory -Force -Path (Join-Path $env:LOCALAPPDATA 'cs2-human-bots') | Out-Null
$meta | Set-Content -LiteralPath (Join-Path $env:LOCALAPPDATA 'cs2-human-bots\sandbox.json') -Encoding UTF8

if (Test-Path -LiteralPath (Join-Path $csgo 'addons\counterstrikesharp\plugins')) {
    & (Join-Path $PSScriptRoot 'install_extras.ps1') -SandboxDir $SandboxDir -NoVoices:$NoVoices -KeepNadeSystem:$KeepNadeSystem -KeepBotRandomizer:$KeepBotRandomizer
}

Write-Host ''
Write-Host 'Smoke checklist:'
$checks = [ordered]@{
    'Metamod'                         = 'addons\metamod'
    'CounterStrikeSharp'              = 'addons\counterstrikesharp\api\CounterStrikeSharp.API.dll'
    'Bot-Improver (BotControllerApi)' = 'addons\counterstrikesharp\shared\BotControllerApi\BotControllerApi.dll'
    'HumanBots.dll'                   = 'addons\counterstrikesharp\plugins\HumanBots\HumanBots.dll'
    'personalities.json'              = 'addons\counterstrikesharp\plugins\HumanBots\personalities.json'
    'translations'                    = 'addons\counterstrikesharp\plugins\HumanBots\translations\de.json'
    'dialogue'                        = 'addons\counterstrikesharp\plugins\HumanBots\dialogue\tactical.en.json'
    'setups'                          = 'addons\counterstrikesharp\plugins\HumanBots\setups\de_mirage.json'
    'angles'                          = 'addons\counterstrikesharp\plugins\HumanBots\angles\de_mirage.json'
    'voicebank.json'                  = 'addons\counterstrikesharp\plugins\HumanBots\voicebank.json'
    'BotNav (bots follow site calls)' = 'addons\counterstrikesharp\plugins\BotNav\BotNav.dll'
    'HumanNades'                      = 'addons\counterstrikesharp\plugins\NadeSystem\HUMANNADES'
    'HumanSkins'                      = 'addons\counterstrikesharp\plugins\BotRandomizer\HUMANSKINS'
}
$missing = 0
foreach ($name in $checks.Keys) {
    if (Test-Path -LiteralPath (Join-Path $csgo $checks[$name])) { Write-Host "  [OK]      $name" -ForegroundColor Green }
    else { Write-Host "  [MISSING] $name  (game\csgo\$($checks[$name]))" -ForegroundColor Yellow; $missing++ }
}
if ([IO.File]::ReadAllText($gameInfo) -match 'csgo/addons/metamod') { Write-Host '  [OK]      sandbox gameinfo.gi loads Metamod' -ForegroundColor Green }
else { Write-Host '  [MISSING] sandbox gameinfo.gi has no Metamod search path' -ForegroundColor Yellow; $missing++ }
Write-Host '  In game (console): "meta list" and "css_plugins list" must show Bot-Improver and HumanBots.'

if ($missing) {
    Write-Warning "$missing item(s) missing. Re-run with -BotImproverDir <unpacked CS2-Bot-Improver including Metamod and CounterStrikeSharp>."
}
Write-Host 'DONE. Your Steam CS2 folder was NOT modified. Launch only via installer/launch_offline.ps1.' -ForegroundColor Green
