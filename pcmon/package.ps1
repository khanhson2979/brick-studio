# Builds the distributable: dist\BrickStudio-Setup.zip
# Contents: BrickStudio-Setup.cmd, INSTALL.md, THIRD_PARTY_ASSETS.md and only the files the installer copies.
# Nothing from %APPDATA% (user themes, downloaded pictures) is ever included.
#   -Version 1.0.0   also writes dist\BrickStudio-Setup-1.0.0.zip and dist\SHA256SUMS.txt for a release
param([string]$Version)
$ErrorActionPreference = 'Stop'
$root  = Split-Path -Parent $PSScriptRoot
$build = Join-Path $root 'pcmon\build'
$dist  = Join-Path $root 'dist'
$stage = Join-Path $dist 'BrickStudio-Setup'
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force $stage, (Join-Path $stage 'pcmon\build'), (Join-Path $stage 'pcmon\pc'), (Join-Path $stage 'tools\platform-tools') | Out-Null

$need = 'BrickStudio.exe', 'BrickStudio.exe.config', 'scenehost.exe', 'pcmon.elf', 'fonts.bin', 'launch.sh', 'autolaunch.sh'
foreach ($f in $need) { $p = Join-Path $build $f; if (-not (Test-Path $p)) { throw "missing build output: $f (run build-tray.ps1 / install.ps1 first)" }; Copy-Item $p (Join-Path $stage 'pcmon\build') }
Copy-Item (Join-Path $build '*.dll') (Join-Path $stage 'pcmon\build')
if (Test-Path (Join-Path $build 'uifonts')) { Copy-Item (Join-Path $build 'uifonts') (Join-Path $stage 'pcmon\build') -Recurse }
Copy-Item (Join-Path $root 'pcmon\pc\pcmon-agent.ps1') (Join-Path $stage 'pcmon\pc')
# adb only - what it needs to run and Google's notice file, not the rest of platform-tools (fastboot, sqlite3 ...)
foreach ($f in 'adb.exe', 'AdbWinApi.dll', 'AdbWinUsbApi.dll', 'NOTICE.txt') { Copy-Item (Join-Path $root "tools\platform-tools\$f") (Join-Path $stage 'tools\platform-tools') }
foreach ($f in 'BrickStudio-Setup.cmd', 'INSTALL.md', 'THIRD_PARTY_ASSETS.md', 'LICENSE') { Copy-Item (Join-Path $root $f) $stage }
# licence texts: the libraries shipped here (licenses\), the fonts drawn on the Brick (they are inside fonts.bin);
# the editor's fonts carry theirs in uifonts, adb its own in tools\platform-tools\NOTICE.txt
New-Item -ItemType Directory -Force (Join-Path $stage 'licenses') | Out-Null
Copy-Item (Join-Path $root 'licenses\*.txt') (Join-Path $stage 'licenses')
Copy-Item (Join-Path $root 'fonts\OFL*.txt') (Join-Path $stage 'licenses')

# the launcher must keep CRLF line endings or cmd.exe misreads it
$b = [IO.File]::ReadAllBytes((Join-Path $stage 'BrickStudio-Setup.cmd'))
for ($i = 1; $i -lt $b.Length; $i++) { if ($b[$i] -eq 10 -and $b[$i - 1] -ne 13) { throw 'BrickStudio-Setup.cmd has a bare LF line ending' } }

$zip = Join-Path $dist 'BrickStudio-Setup.zip'
if (Test-Path $zip) { Remove-Item $zip -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip, 'Optimal', $true)
$n = (Get-ChildItem $stage -Recurse -File | Measure-Object).Count
"{0}  ({1:N1} MB, {2} files)" -f $zip, ((Get-Item $zip).Length / 1MB), $n
if ($Version) {
    if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "version must look like 1.0.0, not '$Version'" }
    $named = Join-Path $dist "BrickStudio-Setup-$Version.zip"
    Copy-Item $zip $named -Force
    $sum = (Get-FileHash $named -Algorithm SHA256).Hash.ToLower()
    [IO.File]::WriteAllText((Join-Path $dist 'SHA256SUMS.txt'), "$sum  BrickStudio-Setup-$Version.zip`n", (New-Object Text.UTF8Encoding($false)))
    "{0}`nSHA-256  {1}" -f $named, $sum
}
