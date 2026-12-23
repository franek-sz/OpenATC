<#
.SYNOPSIS
  Starts OpenATC and a private OpenCode server, opens the ATC chat, and stops both when you leave the chat.
.PARAMETER Mock
  Use a simulated parked aircraft instead of MSFS 2024.
.PARAMETER TestVoice
  Only play a sample of every controller and list the sound devices. Needs neither OpenCode nor the simulator.
.PARAMETER Airport
  With -TestVoice: whose controllers to hear, e.g. KJFK. Decides the accent and phraseology.
#>
param([switch]$Mock, [switch]$TestVoice, [string]$Airport = 'EPWA')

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

if (-not $TestVoice -and -not (Get-Command opencode -ErrorAction SilentlyContinue)) { throw 'OpenCode is not installed or not on PATH.' }
foreach ($port in 5210, 5211) {
    if (Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue) {
        throw "Port $port is in use. Is OpenATC already running?"
    }
}

dotnet build $project -c Release --nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw 'The build failed.' }

# Only programs started from here know the password of this OpenCode server.
$previousPassword = $env:OPENCODE_PASSWORD
$env:OPENCODE_PASSWORD = [guid]::NewGuid().ToString('N')
$auth = @{ Authorization = 'Basic ' + [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes("opencode:$env:OPENCODE_PASSWORD")) }

try {
    $serverArgs = @("--OpenAtc:Url=$url")
    if ($TestVoice) { $serverArgs += '--OpenAtc:Voice:Enabled=true' }
    else { $serverArgs += "--OpenAtc:OpenCodeUrl=$openCodeUrl", "`"--OpenAtc:OpenCodeDirectory=$chat`"" }
    if ($Mock -or $TestVoice) { $serverArgs += '--OpenAtc:Mode=Mock' }
    $server = Start-Process (Join-Path $project 'bin\Release\net9.0\OpenATC.Server.exe') -ArgumentList $serverArgs `
        -WorkingDirectory $root -WindowStyle Hidden -RedirectStandardOutput $log -PassThru
    $status = Wait-Service 'OpenATC' "$url/status" $server $log
    if ($TestVoice) { Test-Voice; return }

    $openCode = Start-Process cmd.exe -ArgumentList '/c opencode serve --hostname 127.0.0.1 --port 5211' `
        -WorkingDirectory $chat -WindowStyle Hidden -RedirectStandardOutput $openCodeLog -PassThru
    Wait-Service 'OpenCode' "$openCodeUrl/api/session?limit=1" $openCode $openCodeLog $auth | Out-Null

    Write-Host "OpenATC is running ($($status.mode)): $($status.detail)"
    Write-Host "Service log: $log"
    Push-Location $chat
    try { opencode --server $openCodeUrl } finally { Pop-Location }
}
finally {
    Stop-Tree $openCode
    Stop-Tree $server
    $env:OPENCODE_PASSWORD = $previousPassword
}
