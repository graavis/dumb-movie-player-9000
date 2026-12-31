# Installs the finished installer, plays a sample in the installed copy, then uninstalls it.
$ErrorActionPreference = 'Stop'
$setup = Get-Item "$PSScriptRoot/../dist/*Setup.exe"
"Installer: $([math]::Round($setup.Length / 1MB)) MB"
$p = Start-Process $setup '/VERYSILENT /SUPPRESSMSGBOXES /CURRENTUSER' -PassThru; if (-not $p.WaitForExit(120000)) { throw 'Installing took too long' }
$folder = "$env:LOCALAPPDATA\Programs\Dumb Movie Player 9000"; $exe = "$folder\Dumb Movie Player 9000.exe"
if (-not (Test-Path $exe)) { throw 'Not installed' }
if (-not (Test-Path "$env:APPDATA\Microsoft\Windows\Start Menu\Programs\Dumb Movie Player 9000.lnk")) { throw 'Not in the Start menu' }
foreach ($f in 'msvcp140.dll', 'vcruntime140.dll', 'vcruntime140_1.dll', 'licenses\THIRD-PARTY.txt', 'licenses\LGPL-2.1.txt', 'tessdata\eng.traineddata') { if (-not (Test-Path "$folder\$f")) { throw "$f is missing" } }
if (Get-ChildItem -Recurse "$folder\libvlc" -Filter '*x264*') { throw 'A GPL part of VLC got in' }
"Installed: $([math]::Round((Get-ChildItem -Recurse $folder | Measure-Object Length -Sum).Sum / 1MB)) MB"

$app = Start-Process $exe "`"$(Resolve-Path "$PSScriptRoot/../samples/pictures.mkv")`"" -PassThru
Start-Sleep 7
$app.Refresh()
if ($app.HasExited) { throw "The installed copy quit with $($app.ExitCode)" }
"Window title: $($app.MainWindowTitle)"
if ($app.MainWindowTitle -ne 'pictures') { throw 'The movie from the command line did not open' }
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds; $shot = New-Object System.Drawing.Bitmap $b.Width, $b.Height
[System.Drawing.Graphics]::FromImage($shot).CopyFromScreen(0, 0, 0, 0, $shot.Size)
New-Item -ItemType Directory -Force "$PSScriptRoot/../shots" | Out-Null; $shot.Save("$PSScriptRoot/../shots/installed.png".Replace('/', '\'))
$app.CloseMainWindow() | Out-Null; if (-not $app.WaitForExit(10000)) { throw 'It does not quit' }

$p = Start-Process "$folder\unins000.exe" '/VERYSILENT /SUPPRESSMSGBOXES' -PassThru; $p.WaitForExit(60000) | Out-Null; Start-Sleep 4
if (Test-Path $exe) { throw 'Uninstalling left the player behind' }
'Installed, played and uninstalled'
