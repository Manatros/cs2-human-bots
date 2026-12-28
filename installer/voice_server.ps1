<#
.SYNOPSIS
    Starts or stops the local speech server for the AI voices. It listens on 127.0.0.1 only.
.PARAMETER LoadVoices
    Speaks one short word with every voice, so all files are on disk before the first match.
.PARAMETER WatchCs2
    Stays in the background and stops the server when cs2.exe has ended. Used by launch_offline.ps1.
.PARAMETER Model
    Language model of Pocket TTS. The default is the small English one: a third of the CPU time of 'english' at the same measured quality.
.PARAMETER Threads
    CPU threads for the speech. One is enough and leaves the other cores to the game. More makes a line faster, but the game stutters.
#>
[CmdletBinding()]
param(
    [switch]$Start,
    [switch]$Stop,
    [switch]$LoadVoices,
    [switch]$WatchCs2,
    [ValidatePattern('^[a-z0-9_-]+$')][string]$Model = 'english_18m_refl_2026-10',
    [ValidateRange(1, 32)][int]$Threads = 1,
    [string]$SandboxDir = ''
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = Join-Path $env:LOCALAPPDATA 'cs2-human-bots\voices'
$exe = Join-Path $root 'app\pocket-tts.exe'
$port = 8123
$base = "http://127.0.0.1:$port"

# True if the model was loaded before. A start before a match must not wait for a download.
function Test-Model([string]$Name) {
    $hub = Join-Path $root 'model\hub'
    if (-not (Test-Path -LiteralPath $hub)) { return $false }
    return [bool](Get-ChildItem -Path (Join-Path $hub "models--*\snapshots\*\languages\$Name\model*") -ErrorAction SilentlyContinue)
}
function Get-Server { Get-Process pocket-tts -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe } }
function Test-Server { try { $null = Invoke-WebRequest -Uri "$base/health" -UseBasicParsing -TimeoutSec 2; return $true } catch { return $false } }

if ($Start) {
    # A server that already runs has its own model and threads. Whoever asks for something else gets a new one.
    if (($LoadVoices -or $PSBoundParameters.ContainsKey('Model') -or $PSBoundParameters.ContainsKey('Threads')) -and (Get-Server)) {
        Get-Server | Stop-Process -Force
        Start-Sleep -Milliseconds 500
    }
    if (-not (Test-Path -LiteralPath $exe)) { throw "Speech server not installed: $exe. Run installer/install_extras.ps1." }
    if (-not (Test-Server)) {
        if (-not $LoadVoices -and -not $PSBoundParameters.ContainsKey('Model') -and -not (Test-Model $Model) -and (Test-Model 'english')) {
            Write-Host "  Voice model $Model is not downloaded yet, using 'english'. Run installer/install_extras.ps1 to get it." -ForegroundColor Yellow
            $Model = 'english'
        }
        $old = $env:HF_HOME, $env:RAYON_NUM_THREADS
        $env:HF_HOME = Join-Path $root 'model'
        $env:RAYON_NUM_THREADS = "$Threads" # the default of 4 threads takes cores from the game for every line
        try {
            $p = Start-Process -FilePath $exe -ArgumentList 'serve', '--host', '127.0.0.1', '--port', $port, '--language', $Model, '--quantize' -WindowStyle Hidden -PassThru `
                -RedirectStandardOutput (Join-Path $root 'server.log') -RedirectStandardError (Join-Path $root 'server.err.log')
        }
        finally { $env:HF_HOME, $env:RAYON_NUM_THREADS = $old }
        try { $p.PriorityClass = 'BelowNormal' } catch { } # the game comes first
        # The first start downloads the model.
        $until = (Get-Date).AddMinutes($(if ($LoadVoices -or -not (Test-Model $Model)) { 20 } else { 1 }))
        while (-not (Test-Server)) {
            if ($p.HasExited) { throw "Speech server ended with code $($p.ExitCode), see $root\server.err.log" }
            if ((Get-Date) -gt $until) { $p | Stop-Process -Force; throw 'Speech server did not answer in time' }
            Start-Sleep -Milliseconds 500
        }
    }
    if ($LoadVoices) {
        $list = Join-Path $SandboxDir 'game\csgo\addons\counterstrikesharp\plugins\HumanBots\voices.json'
        $names = [regex]::Matches([IO.File]::ReadAllText($list), '"voice":\s*"([a-z_]+)"') | ForEach-Object { $_.Groups[1].Value } | Select-Object -Unique
        foreach ($name in $names) {
            $null = Invoke-WebRequest -Uri "$base/tts" -Method Post -UseBasicParsing -TimeoutSec 300 -ContentType 'application/x-www-form-urlencoded' -Body @{ text = 'Okay.'; voice_url = $name }
        }
        Write-Host "  $(@($names).Count) voices ready"
    }
}
if ($WatchCs2) {
    Start-Sleep -Seconds 20
    while (Get-Process cs2 -ErrorAction SilentlyContinue) { Start-Sleep -Seconds 5 }
    Get-Server | Stop-Process -Force
}
if ($Stop) { Get-Server | Stop-Process -Force }
