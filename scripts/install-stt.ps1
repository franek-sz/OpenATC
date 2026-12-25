<#
.SYNOPSIS
  Downloads the free model that understands what you say to ATC, so you can talk instead of type.
.PARAMETER Model
  Parakeet (default): understands accents well and answers fast. 460 MB to download, 640 MB on disk, about 0.8 GB of memory while OpenATC runs.
  ParakeetV3: the same size, trained on 25 European languages. Worth a try if Parakeet does not get along with your accent.
  WhisperTurbo: the best model without help from the flight plan, but takes several seconds per call. 540 MB to download, 1 GB on disk, about 1.8 GB of memory.
  WhisperSmall: between Whisper and WhisperTurbo. 610 MB to download, 380 MB on disk, about 0.9 GB of memory.
  Whisper: the smallest and least accurate. 200 MB to download, 160 MB on disk, about 0.5 GB of memory.
  With more than one installed, choose under Mic & PTT in the Radio Web UI.
.PARAMETER Destination
  Where to put it. If you change it, set OpenAtc:Stt:ModelsPath in config/openatc.json to the same folder.
#>
param(
    [ValidateSet('Parakeet', 'ParakeetV3', 'WhisperTurbo', 'WhisperSmall', 'Whisper')][string[]]$Model = @('Parakeet'),
    [string]$Destination = (Join-Path $env:LOCALAPPDATA 'OpenATC\stt')
)

$ErrorActionPreference = 'Stop'
$source = 'https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models'
# Name and SHA-256 of each archive, so a changed or damaged download is refused, and what in it is not needed.
$models = @{
    Parakeet     = @('sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8', '32138e576b4f074155bb3c51f3a7c242c741948b5fce2c6e670cfbf43ccd4775', @('*/test_wavs'))
    ParakeetV3   = @('sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8', '45894326b0394a80b928be7f80dad937e94275acd0ebbd8de356c95f4d539f9d', @('*/test_wavs'))
    WhisperTurbo = @('sherpa-onnx-whisper-turbo', 'b11acbbcd660b44a8e0df33724feb5aaa709cf65668f2823d59f656312544f22', @('*/test_wavs'))
    WhisperSmall = @('sherpa-onnx-whisper-small', '486a46afbb7ba798507190ffe02fea2dd726049af212e774537efac6afb210a6', @('*/test_wavs', '*coder.onnx'))
    Whisper      = @('sherpa-onnx-whisper-base.en', '475bc7052ce299c007f6d5d5407ba8601f819a2867f6eecee510ed17df581542', @('*/test_wavs', '*coder.onnx'))
}

# The versions that come with Windows; tools of the same name from Git Bash do not take Windows paths.
$curl = Join-Path $env:SystemRoot 'System32\curl.exe'
$tar = Join-Path $env:SystemRoot 'System32\tar.exe'

New-Item -ItemType Directory -Force $Destination | Out-Null
foreach ($choice in $Model) {
    $name, $hash, $unneeded = $models[$choice]
    $folder = Join-Path $Destination $name
    if (Test-Path $folder) { Write-Host "$name is already installed"; continue }

    $archive = Join-Path $Destination "$name.tar.bz2"
    # Unpacked in a folder of its own first, so an interrupted run never leaves half a model where OpenATC looks.
    $unpacking = Join-Path $Destination "$name.partial"
    Write-Host "Downloading $name"
    & $curl --fail --location --progress-bar --retry 3 --output $archive "$source/$name.tar.bz2"
    if ($LASTEXITCODE -ne 0) { throw "The download of $name failed." }
    if ((Get-FileHash $archive -Algorithm SHA256).Hash -ne $hash) {
        Remove-Item $archive
        throw "$name is not the expected file, so it was not installed."
    }
    Write-Host 'Unpacking'
    if (Test-Path $unpacking) { Remove-Item $unpacking -Recurse }
    New-Item -ItemType Directory $unpacking | Out-Null
    & $tar -xjf $archive -C $unpacking ($unneeded | ForEach-Object { "--exclude=$_" })
    if ($LASTEXITCODE -ne 0) { throw "$name could not be unpacked." }
    Move-Item (Join-Path $unpacking $name) $folder
    Remove-Item $unpacking, $archive -Recurse
}
Write-Host "Speech models are in $Destination"
Write-Host 'Start OpenATC again, then pick your microphone and push-to-talk button under Mic & PTT in the Radio Web UI.'
