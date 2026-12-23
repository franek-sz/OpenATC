<#
.SYNOPSIS
  Downloads the free neural voices ATC speaks with (about 360 MB for all of them).
.PARAMETER Region
  Which voices to get: GB (used wherever there is no local accent), US (North America), PL (Poland), DE (Germany, Austria, Switzerland).
.PARAMETER Destination
  Where to put them. If you change it, set OpenAtc:Voice:VoicesPath in config/openatc.json to the same folder.
#>
param(
    [ValidateSet('GB', 'US', 'PL', 'DE')][string[]]$Region = @('GB', 'US', 'PL', 'DE'),
    [string]$Destination = (Join-Path $env:LOCALAPPDATA 'OpenATC\voices')
)

$ErrorActionPreference = 'Stop'
$source = 'https://github.com/k2-fsa/sherpa-onnx/releases/download/tts-models'
# Name and SHA-256 of each archive, so a changed or damaged download is refused.
$voices = @{
    GB = @(, @('vits-piper-en_GB-vctk-medium', 'abafd35bdab0a72a3c6b947228ae3cccdf3624db83313c77d1abb5cbc75e1f64'))
    US = @(, @('vits-piper-en_US-libritts_r-medium', '10dc268f3e371696d721486123e2705a9fc1faa113491979fde4d88dba1f1b1c'))
    PL = @(
        @('vits-piper-pl_PL-gosia-medium', '75bd34dcbdc4dd98d763954756b4b34b4208100497c836381542e4d73dcefa9c'),
        @('vits-piper-pl_PL-darkman-medium', '444727aa46eb6db645a2bc88fe73868e4bd7596b7f56ca39fad5ef53c41210d4'))
    DE = @(, @('vits-piper-de_DE-thorsten-medium', '50487d9c95fdf2191f31d2588569381063ba1591dcd4c7d4bdd30f12b2191714'))
}

# The versions that come with Windows; tools of the same name from Git Bash do not take Windows paths.
$curl = Join-Path $env:SystemRoot 'System32\curl.exe'
$tar = Join-Path $env:SystemRoot 'System32\tar.exe'

New-Item -ItemType Directory -Force $Destination | Out-Null
foreach ($voice in $Region | ForEach-Object { $voices[$_] }) {
    $name, $hash = $voice
    $folder = Join-Path $Destination $name
    if (Test-Path $folder) { Write-Host "$name is already installed"; continue }

    $archive = Join-Path $Destination "$name.tar.bz2"
    # Unpacked under another name first, so an interrupted run never leaves half a voice behind.
    $unpacking = Join-Path $Destination "$name.partial"
    Write-Host "Downloading $name"
    & $curl --fail --location --silent --show-error --retry 3 --output $archive "$source/$name.tar.bz2"
    if ($LASTEXITCODE -ne 0) { throw "The download of $name failed." }
    if ((Get-FileHash $archive -Algorithm SHA256).Hash -ne $hash) {
        Remove-Item $archive
        throw "$name is not the expected file, so it was not installed."
    }
    if (Test-Path $unpacking) { Remove-Item $unpacking -Recurse }
    New-Item -ItemType Directory $unpacking | Out-Null
    & $tar -xjf $archive -C $unpacking --strip-components=1
    if ($LASTEXITCODE -ne 0) { throw "$name could not be unpacked." }
    Rename-Item $unpacking $folder
    Remove-Item $archive
}
Write-Host "Voices are in $Destination"
Write-Host 'Hear them with .\scripts\start-openatc.ps1 -TestVoice'
