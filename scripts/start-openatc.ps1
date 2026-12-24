<#
.SYNOPSIS
  Starts OpenATC and a private OpenCode server, opens the ATC chat, and stops both when you leave the chat.
.PARAMETER Web
  Open the Radio Web UI in the browser instead of the OpenCode chat. Any AI set up in config/openatc.json can answer there.
.PARAMETER Brain
  With -Web: which AI answers, instead of the one in config/openatc.json: Api, Claude, Codex, OpenCode or Agy.
.PARAMETER NoBrowser
  With -Web: do not open the browser.
.PARAMETER Mock
  Use a simulated parked aircraft instead of MSFS 2024.
.PARAMETER TestVoice
  Only play a sample of every controller and list the sound devices. Needs neither OpenCode nor the simulator.
.PARAMETER Airport
  With -TestVoice: whose controllers to hear, e.g. KJFK. Decides the accent and phraseology.
#>
param(
    [switch]$Mock, [switch]$TestVoice, [string]$Airport = 'EPWA',
    [switch]$Web, [ValidateSet('', 'Auto', 'Api', 'Claude', 'Codex', 'OpenCode', 'Agy')][string]$Brain = '', [switch]$NoBrowser
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'src\OpenATC.Server'
$chat = Join-Path $root 'prompts'
$url = 'http://127.0.0.1:5210'
$openCodeUrl = 'http://127.0.0.1:5211'
$log = Join-Path ([IO.Path]::GetTempPath()) 'openatc-server.log'
$openCodeLog = Join-Path ([IO.Path]::GetTempPath()) 'openatc-opencode.log'

function Wait-Service([string]$Name, [string]$Address, $Process, [string]$LogFile, $Headers = @{}) {
    for ($i = 0; $i -lt 80; $i++) {
        if ($Process.HasExited) { throw "$Name stopped during startup. See $LogFile" }
        try { return Invoke-RestMethod $Address -Headers $Headers -TimeoutSec 2 } catch { Start-Sleep -Milliseconds 250 }
    }
    throw "$Name did not answer at $Address. See $LogFile"
}

function Stop-Tree($Process) {
    # OpenCode runs behind a script shim, so its children have to go too.
    if ($Process -and -not $Process.HasExited) { taskkill /PID $Process.Id /T /F | Out-Null }
}

function Start-OpenCode {
    $script:openCode = Start-Process cmd.exe -ArgumentList '/c opencode serve --hostname 127.0.0.1 --port 5211' `
        -WorkingDirectory $chat -WindowStyle Hidden -RedirectStandardOutput $openCodeLog -PassThru
    Wait-Service 'OpenCode' "$openCodeUrl/api/session?limit=1" $script:openCode $openCodeLog $auth | Out-Null
}

function Start-Radio {
    # In this window, so that closing it stops everything and the log is there to read.
    $script:server = Start-Process (Join-Path $project 'bin\Release\net9.0\OpenATC.Server.exe') -ArgumentList $serverArgs `
        -WorkingDirectory $root -NoNewWindow -PassThru
    Wait-Service 'OpenATC' "$url/status" $script:server 'the messages above' | Out-Null
    $state = Invoke-RestMethod "$url/radio/state"
    if ($state.brain -like 'OpenCode*') {
        # The radio speaks the replies itself, so OpenCode gets the tools made for it instead of those in opencode.jsonc.
        $env:OPENCODE_CONFIG_CONTENT = @{ mcp = @{ servers = @{ openatc = @{
            type = 'remote'; url = "$url/radio/mcp"; oauth = $false; codemode = $false } } } } | ConvertTo-Json -Depth 5 -Compress
        Start-OpenCode
    }
    Write-Host ''
    Write-Host "OpenATC Radio: $url"
    if ($state.problem) { Write-Host $state.problem -ForegroundColor Yellow } else { Write-Host "ATC is answered by $($state.brain)." }
    Write-Host 'Close this window or press Ctrl+C to stop.'
    Write-Host ''
    if (-not $NoBrowser) { Start-Process $url }
    # In short steps: a wait without a limit would not notice Ctrl+C.
    while (-not $script:server.WaitForExit(500)) { }
}

function Test-Voice {
    $voice = Invoke-RestMethod "$url/voice"
    Write-Host "Sound devices: $($voice.devices -join '; ')"
    if (-not $voice.engines.Piper) { Write-Host 'No neural voices found, using Windows voices. Run .\scripts\install-voices.ps1 for better ones.' }
    $lines = [ordered]@{
        Delivery  = 'LOT 123, cleared to Frankfurt, runway 29, climb altitude 5000 feet, squawk 2341'
        Ground    = 'LOT 123, taxi to holding point runway 29 via A1, C, B3, QNH 1011'
        Tower     = 'LOT 123, wind 280 degrees 9 knots, runway 29, cleared for take-off'
        Departure = 'LOT 123, climb flight level 120'
        Center    = 'LOT 123, climb flight level 360'
        Approach  = 'LOT 123, cleared ILS approach runway 33, contact Tower 118.305'
    }
    foreach ($role in $lines.Keys) {
        Write-Host "${role}: $($lines[$role])"
        $body = @{ text = $lines[$role]; role = $role; airport = $Airport; callsign = 'LOT 123' } | ConvertTo-Json
        Invoke-RestMethod "$url/voice/say" -Method Post -ContentType application/json -Body $body | Out-Null
    }
}

if (-not $TestVoice -and -not $Web -and -not (Get-Command opencode -ErrorAction SilentlyContinue)) { throw 'OpenCode is not installed or not on PATH.' }
foreach ($port in 5210, 5211) {
    if (Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue) {
        throw "Port $port is in use. Is OpenATC already running?"
    }
}

dotnet build $project -c Release --nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw 'The build failed.' }

# Only programs started from here know the password of this OpenCode server.
$previousPassword = $env:OPENCODE_PASSWORD
$previousConfig = $env:OPENCODE_CONFIG_CONTENT
$server = $openCode = $null
$env:OPENCODE_PASSWORD = [guid]::NewGuid().ToString('N')
$auth = @{ Authorization = 'Basic ' + [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes("opencode:$env:OPENCODE_PASSWORD")) }

try {
    $serverArgs = @("--OpenAtc:Url=$url")
    if ($TestVoice) { $serverArgs += '--OpenAtc:Voice:Enabled=true' }
    else { $serverArgs += "--OpenAtc:OpenCodeUrl=$openCodeUrl", "`"--OpenAtc:OpenCodeDirectory=$chat`"" }
    if ($Mock -or $TestVoice) { $serverArgs += '--OpenAtc:Mode=Mock' }
    if ($Web -and -not $TestVoice) {
        $serverArgs += '--OpenAtc:Web=true'
        if ($Brain) { $serverArgs += "--OpenAtc:Brain:Type=$Brain" }
        Start-Radio
        return
    }
    $server = Start-Process (Join-Path $project 'bin\Release\net9.0\OpenATC.Server.exe') -ArgumentList $serverArgs `
        -WorkingDirectory $root -WindowStyle Hidden -RedirectStandardOutput $log -PassThru
    $status = Wait-Service 'OpenATC' "$url/status" $server $log
    if ($TestVoice) { Test-Voice; return }

    Start-OpenCode

    Write-Host "OpenATC is running ($($status.mode)): $($status.detail)"
    Write-Host "Service log: $log"
    Push-Location $chat
    try { opencode --server $openCodeUrl } finally { Pop-Location }
}
finally {
    Stop-Tree $openCode
    Stop-Tree $server
    $env:OPENCODE_PASSWORD = $previousPassword
    $env:OPENCODE_CONFIG_CONTENT = $previousConfig
}
