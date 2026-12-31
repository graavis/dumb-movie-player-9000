# Builds the player into dist\app and, when Inno Setup 6 is there, the installer into dist.
# "build.ps1 -TessdataOnly" only fetches the language data that a plain "dotnet build" needs.
param([string]$Version = '1.0.0', [switch]$TessdataOnly)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

$data = 'App/tessdata'
New-Item -ItemType Directory -Force $data | Out-Null
foreach ($l in 'eng', 'lav', 'lit', 'est', 'deu', 'fra', 'spa', 'ita', 'por', 'rus') {
    if (-not (Test-Path "$data/$l.traineddata")) {
        Invoke-WebRequest "https://raw.githubusercontent.com/tesseract-ocr/tessdata_fast/4.1.0/$l.traineddata" -OutFile "$data/$l.tmp"
        Move-Item "$data/$l.tmp" "$data/$l.traineddata"
    }
}
if ($TessdataOnly) { return }

if (Test-Path dist) { Remove-Item -Recurse dist }
dotnet publish App -c Release -o dist/app "-p:Version=$Version" -p:DebugType=none
if ($LASTEXITCODE) { throw 'The build failed' }

# Tesseract needs the Visual C++ runtime, which a fresh Windows lacks. Visual Studio has a copy to hand out.
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$crt = if (Test-Path $vswhere) {
    & $vswhere -latest -products * -find 'VC\Redist\MSVC\*\x64\Microsoft.VC*.CRT' | Sort-Object | Select-Object -Last 1
}
if ($crt) { Copy-Item "$crt\msvcp140.dll", "$crt\vcruntime140.dll", "$crt\vcruntime140_1.dll" dist/app }
else { Write-Warning 'No Visual C++ runtime found to include. Picture subtitles will stay pictures on computers without it.' }

$iscc = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { Write-Warning 'Inno Setup 6 is not installed, so no installer was made. The player is in dist\app.'; return }
& $iscc /Qp "/DVersion=$Version" installer.iss
if ($LASTEXITCODE) { throw 'The installer failed' }
