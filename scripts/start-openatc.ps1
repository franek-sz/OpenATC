<#
.SYNOPSIS
  Starts OpenATC and a private OpenCode server, opens the ATC chat, and stops both when you leave the chat.
.PARAMETER Mock
  Use a simulated parked aircraft instead of MSFS 2024.
#>
param([switch]$Mock)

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

if (-not (Get-Command opencode -ErrorAction SilentlyContinue)) { throw 'OpenCode is not installed or not on PATH.' }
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
    $serverArgs = @("--OpenAtc:Url=$url", "--OpenAtc:OpenCodeUrl=$openCodeUrl", "`"--OpenAtc:OpenCodeDirectory=$chat`"")
    if ($Mock) { $serverArgs += '--OpenAtc:Mode=Mock' }
    $server = Start-Process (Join-Path $project 'bin\Release\net9.0\OpenATC.Server.exe') -ArgumentList $serverArgs `
        -WorkingDirectory $root -WindowStyle Hidden -RedirectStandardOutput $log -PassThru
    $status = Wait-Service 'OpenATC' "$url/status" $server $log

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
