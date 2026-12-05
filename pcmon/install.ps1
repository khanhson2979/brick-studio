# Builds the Brick app and copies it to the SD card as a NextUI tool pak.
# Touches exactly one folder on the device: /mnt/SDCARD/Tools/tg5040/BrickStudio.pak
# (no system files, no firmware, nothing on internal storage). Uninstall = delete that folder.
param(
    [string]$Adb = "$PSScriptRoot\..\tools\platform-tools\adb.exe",
    [string]$Zig,
    [string]$FontDir,        # folder with the .ttf files; default: ..\fonts next to this project
    [switch]$BuildOnly
)
$ErrorActionPreference = 'Stop'
$PakDir = '/mnt/SDCARD/Tools/tg5040/BrickStudio.pak'
$OldPakDir = '/mnt/SDCARD/Tools/tg5040/PCMonitor.pak'   # name before the rename: the folder is renamed, with its themes
$build = Join-Path $PSScriptRoot 'build'
New-Item -ItemType Directory -Force $build | Out-Null

if (-not $Zig) {
    $z = Get-ChildItem (Join-Path $PSScriptRoot '..\tools') -Filter zig.exe -Recurse -Depth 1 -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $z) {
        # the compiler is kept as one zip to keep this folder small; unpack it on first build
        $zip = Join-Path $PSScriptRoot '..\tools\zig.zip'
        if (Test-Path -LiteralPath $zip) {
            'Unpacking tools\zig.zip (first build only)...'
            tar -xf $zip -C (Join-Path $PSScriptRoot '..\tools')
            $z = Get-ChildItem (Join-Path $PSScriptRoot '..\tools') -Filter zig.exe -Recurse -Depth 1 -ErrorAction SilentlyContinue | Select-Object -First 1
        }
    }
    if ($z) { $Zig = $z.FullName } else { $Zig = 'zig' }
}

$fontArgs = @{ OutFile = (Join-Path $build 'fonts.bin') }
if ($FontDir) { $fontArgs.FontDir = $FontDir }
& (Join-Path $PSScriptRoot 'pc\gen-font.ps1') @fontArgs

& $Zig cc -target aarch64-linux-musl -static -O2 -s -Wall -Wextra `
    -o (Join-Path $build 'pcmon.elf') (Join-Path $PSScriptRoot 'device\pcmon.c')
if ($LASTEXITCODE -ne 0) { throw 'build failed' }
"pcmon.elf: $((Get-Item (Join-Path $build 'pcmon.elf')).Length) bytes"

# shell scripts must have LF line endings on the device
foreach ($f in 'launch.sh', 'autolaunch.sh') {
    $t = [IO.File]::ReadAllText((Join-Path $PSScriptRoot "device\$f")) -replace "`r", ''
    [IO.File]::WriteAllText((Join-Path $build $f), $t, (New-Object Text.UTF8Encoding($false)))
}
if ($BuildOnly) { return }

$state = (& $Adb get-state 2>$null)
if ($state -ne 'device') { throw 'Brick not found over adb (is the USB cable connected?)' }
& $Adb shell "test -d /mnt/SDCARD/Tools/tg5040 || { echo 'not a NextUI tg5040 card'; exit 1; }"
if ($LASTEXITCODE -ne 0) { throw 'unexpected device layout, nothing was copied' }

& $Adb shell "if [ -d $OldPakDir ] && [ ! -d $PakDir ]; then killall pcmon.elf 2>/dev/null; sleep 1; mv $OldPakDir $PakDir; sync; fi"
# copy under temporary names, then swap in, so a running app never sees half-written files
foreach ($f in 'pcmon.elf', 'fonts.bin', 'launch.sh', 'autolaunch.sh') {
    & $Adb push (Join-Path $build $f) "$PakDir/$f.new" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "push $f failed" }
}
& $Adb shell "cd $PakDir && for f in pcmon.elf fonts.bin launch.sh autolaunch.sh; do mv -f `$f.new `$f; done; chmod 755 pcmon.elf launch.sh autolaunch.sh; sync; ls -la"
# if the app is open, close it (back to the NextUI menu) so the next start uses the new build
& $Adb shell 'killall pcmon.elf 2>/dev/null; true'
'Installed. On the Brick: Tools > BrickStudio'
