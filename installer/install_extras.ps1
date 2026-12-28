<#
.SYNOPSIS
    Adds the companions of HumanBots to an existing sandbox: BotNav (movement), HumanNades and the AI voices.
.DESCRIPTION
    Called by install_sandbox.ps1. Can also be run alone, for example after an update.
    Downloads are pinned to one version and checked by SHA256. Nothing is written into a Steam folder.
    BotNav.dll      43 KB   github.com/ed0ard/CS2-Bot-Nav          AGPL-3.0
    Pocket TTS       8 MB   github.com/kyutai-labs/pocket-tts      MIT (program), CC-BY-4.0 (model)
    Voice model   ~190 MB   huggingface.co/kyutai (first start)    voices: see THIRD_PARTY_NOTICES.md
.PARAMETER NoVoices
    Skips the AI voices. Bots then use chat and radio commands only.
.PARAMETER KeepNadeSystem
    Keeps the original NadeSystem of CS2-Bot-Improver instead of HumanNades.
.PARAMETER KeepBotRandomizer
    Keeps the original BotRandomizer of CS2-Bot-Improver instead of HumanSkins.
#>
[CmdletBinding()]
param(
    [string]$SandboxDir = '',
    [switch]$NoVoices,
    [switch]$KeepNadeSystem,
    [switch]$KeepBotRandomizer
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$dataDir = Join-Path $env:LOCALAPPDATA 'cs2-human-bots'

if (-not $SandboxDir) {
    $marker = Join-Path $dataDir 'sandbox.json'
    if (-not (Test-Path -LiteralPath $marker)) { throw 'Sandbox not configured. Run installer/install_sandbox.ps1 first.' }
    $SandboxDir = (Get-Content -LiteralPath $marker -Raw | ConvertFrom-Json).sandbox
}
$SandboxDir = [System.IO.Path]::GetFullPath($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($SandboxDir)).TrimEnd('\')
if ($SandboxDir.StartsWith('\\') -or ($SandboxDir + '\').IndexOf('\steamapps\', [StringComparison]::OrdinalIgnoreCase) -ge 0) {
    throw "SAFETY ABORT: this must not be a Steam library or UNC path: $SandboxDir"
}
$plugins = Join-Path $SandboxDir 'game\csgo\addons\counterstrikesharp\plugins'
if (-not (Test-Path -LiteralPath $plugins)) { throw "No CounterStrikeSharp plugins folder in $SandboxDir. Run install_sandbox.ps1 with -BotImproverDir first." }

function Save-Pinned([string]$Url, [string]$Sha256, [string]$Target) {
    if ((Test-Path -LiteralPath $Target) -and (Get-FileHash -LiteralPath $Target -Algorithm SHA256).Hash -eq $Sha256) { return }
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $Target) | Out-Null
    $temp = "$Target.download"
    Invoke-WebRequest -Uri $Url -OutFile $temp -UseBasicParsing
    $hash = (Get-FileHash -LiteralPath $temp -Algorithm SHA256).Hash
    if ($hash -ne $Sha256) { Remove-Item -LiteralPath $temp -Force; throw "SHA256 mismatch for $Url. Expected $Sha256, got $hash" }
    if (Test-Path -LiteralPath $Target) { Remove-Item -LiteralPath $Target -Force }
    Move-Item -LiteralPath $temp -Destination $Target
}

# HumanNades replaces the DLL of NadeSystem and keeps its lineup files.
$repoRoot = Split-Path -Parent $PSScriptRoot
$nades = @((Join-Path $repoRoot 'HumanNades'), (Join-Path $repoRoot 'dist\HumanNades')) |
    Where-Object { Test-Path -LiteralPath (Join-Path $_ 'NadeSystem.dll') } | Select-Object -First 1
$nadeDir = Join-Path $plugins 'NadeSystem'
if ($KeepNadeSystem) { Write-Host 'Kept the original NadeSystem.' }
elseif ($nades -and (Test-Path -LiteralPath $nadeDir)) {
    foreach ($file in Get-ChildItem -LiteralPath $nades -File) {
        $target = Join-Path $nadeDir $file.Name
        if (Test-Path -LiteralPath $target) {
            $backup = Join-Path $nadeDir 'NadeSystem.dll.original'
            if ($file.Name -eq 'NadeSystem.dll' -and -not (Test-Path -LiteralPath (Join-Path $nadeDir 'HUMANNADES'))) { Copy-Item -LiteralPath $target -Destination $backup -Force }
            Remove-Item -LiteralPath $target -Force
        }
        Copy-Item -LiteralPath $file.FullName -Destination $target
    }
    Write-Host 'Installed HumanNades.' -ForegroundColor Green
}
else { Write-Warning 'HumanNades not installed: NadeSystem of CS2-Bot-Improver or the HumanNades folder is missing.' }

# HumanSkins replaces BotRandomizer with rank-weighted inventories (AGPL-3.0 fork).
$skins = @((Join-Path $repoRoot 'HumanSkins'), (Join-Path $repoRoot 'dist\HumanSkins')) |
    Where-Object { Test-Path -LiteralPath (Join-Path $_ 'BotRandomizer.dll') } | Select-Object -First 1
$skinDir = Join-Path $plugins 'BotRandomizer'
if ($KeepBotRandomizer) { Write-Host 'Kept the original BotRandomizer.' }
elseif ($skins -and (Test-Path -LiteralPath $skinDir)) {
    foreach ($file in Get-ChildItem -LiteralPath $skins -File) {
        $target = Join-Path $skinDir $file.Name
        if (Test-Path -LiteralPath $target) {
            $backup = Join-Path $skinDir 'BotRandomizer.dll.original'
            if ($file.Name -eq 'BotRandomizer.dll' -and -not (Test-Path -LiteralPath (Join-Path $skinDir 'HUMANSKINS'))) { Copy-Item -LiteralPath $target -Destination $backup -Force }
            Remove-Item -LiteralPath $target -Force
        }
        Copy-Item -LiteralPath $file.FullName -Destination $target
    }
    Write-Host 'Installed HumanSkins.' -ForegroundColor Green
}
else { Write-Warning 'HumanSkins not installed: BotRandomizer of CS2-Bot-Improver or the HumanSkins folder is missing.' }

try {
    Save-Pinned 'https://github.com/ed0ard/CS2-Bot-Nav/releases/download/v1.2.0/BotNav.dll' '65412357f91de3dfcd48cb9b3282e8a48fda586e4581c594f8f03b15f49a6604' (Join-Path $plugins 'BotNav\BotNav.dll')
    Write-Host 'Installed BotNav 1.2.0.' -ForegroundColor Green
}
catch { Write-Warning "BotNav not installed, bots will not follow site calls: $($_.Exception.Message)" }

if ($NoVoices) { return }
$tts = Join-Path $dataDir 'voices'
$exe = Join-Path $tts 'app\pocket-tts.exe'
try {
    $zip = Join-Path $tts 'pocket-tts.zip'
    Save-Pinned 'https://github.com/kyutai-labs/pocket-tts/releases/download/v4.0.1/pocket-tts-3.3.0-x86_64-pc-windows-msvc.zip' '98753041f2e65744b989776f87bccb93f1f574a08afe1890c5427ec94cd6309c' $zip
    if (-not (Test-Path -LiteralPath $exe)) {
        $unpack = Join-Path $tts 'unpack'
        Expand-Archive -LiteralPath $zip -DestinationPath $unpack -Force
        $found = Get-ChildItem -LiteralPath $unpack -Recurse -Filter 'pocket-tts.exe' | Select-Object -First 1
        if (-not $found) { throw 'pocket-tts.exe is not in the archive' }
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $exe) | Out-Null
        Get-ChildItem -LiteralPath $found.DirectoryName | Move-Item -Destination (Split-Path -Parent $exe) -Force
        Remove-Item -LiteralPath $unpack -Recurse -Force
    }
    Write-Host 'Loading the voice model and all voices once (about 190 MB on the first run)...'
    & (Join-Path $PSScriptRoot 'voice_server.ps1') -Start -LoadVoices -SandboxDir $SandboxDir
    & (Join-Path $PSScriptRoot 'voice_server.ps1') -Stop
    Write-Host 'Installed the AI voices.' -ForegroundColor Green
}
catch { Write-Warning "AI voices not installed, bots keep chat and radio: $($_.Exception.Message)" }
