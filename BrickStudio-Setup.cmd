@echo off
rem Brick Studio - one-click setup. Double-click for the menu, or:
rem   BrickStudio-Setup.cmd install
rem   BrickStudio-Setup.cmd uninstall
rem   BrickStudio-Setup.cmd status
rem   BrickStudio-Setup.cmd check      (only verifies that every file needed for the install is present)
setlocal
chcp 65001 >nul
set "PCMON_SELF=%~f0"
set "PCMON_ARGS=%*"
powershell -NoProfile -ExecutionPolicy Bypass -Command "$t=[IO.File]::ReadAllText($env:PCMON_SELF,[Text.Encoding]::UTF8); iex ($t.Substring($t.LastIndexOf('#PS1-BEGIN#')+11))"
exit /b %errorlevel%
#PS1-BEGIN#
# ---------------------------------------------------------------------------------------------
# Everything below is PowerShell. What "install" does, and nothing more:
#   1. Copies BrickStudio.exe (tray program + window), the agent script, adb and the Brick app
#      to C:\Program Files\Brick Studio. Only administrators can modify files there, so the
#      elevated start-up task cannot be hijacked by editing a file in Documents.
#   2. If the Brick is plugged in, copies the app to /mnt/SDCARD/Tools/tg5040/BrickStudio.pak.
#   3. Registers ONE scheduled task "BrickStudio": at sign-in of the current user, start
#      BrickStudio.exe with administrator rights, quietly in the tray. Adds a Start menu shortcut.
# An upgrade never deletes %APPDATA%\BrickStudio (your themes, pictures and settings).
# "uninstall" removes exactly those things again and asks before deleting your themes.
#
# Coming from the version that was called PCMonitor: its program folder, start-up task and shortcut
# are replaced by the new names, its settings folder %APPDATA%\PCMonitor is renamed to BrickStudio,
# and PCMonitor.pak on the Brick is renamed to BrickStudio.pak. Themes and settings are moved, not copied.
# ---------------------------------------------------------------------------------------------
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [Text.Encoding]::UTF8 } catch { }

$Self     = $env:PCMON_SELF
$Root     = Split-Path -Parent $Self
$Dest     = Join-Path $env:ProgramFiles 'Brick Studio'
$Exe      = Join-Path $Dest 'BrickStudio.exe'
$TaskName = 'BrickStudio'
$OldDest  = Join-Path $env:ProgramFiles 'PCMonitor'          # names used before the rename
$OldExe   = Join-Path $OldDest 'PCMonitor.exe'
$OldTask  = 'PCMonitor'
$Data     = Join-Path $env:APPDATA 'BrickStudio'
$OldData  = Join-Path $env:APPDATA 'PCMonitor'
$Programs = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs'
$Shortcut = Join-Path $Programs 'Brick Studio.lnk'
$OldShortcut = Join-Path $Programs 'PCMonitor.lnk'
$PakDir   = '/mnt/SDCARD/Tools/tg5040/BrickStudio.pak'
$OldPak   = '/mnt/SDCARD/Tools/tg5040/PCMonitor.pak'
$PakFiles = 'pcmon.elf', 'fonts.bin', 'launch.sh', 'autolaunch.sh'

function Say($m, $c = 'Gray') { Write-Host $m -ForegroundColor $c }
function Test-Admin { ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) }
function Stop-Here { Say ''; Say 'Press Enter to close...' DarkGray; $null = Read-Host; exit }

$mode = (($env:PCMON_ARGS -split '\s+') | Where-Object { $_ } | Select-Object -First 1)
if ($mode) { $mode = $mode.ToLower() }
if (-not $mode) {
    Say '=== Brick Studio for the TrimUI Brick Pro ===' Cyan
    Say '  1  Install / update   (starts with Windows, icon in the system tray)'
    Say '  2  Uninstall'
    Say '  3  Status'
    Say '  Q  Quit'
    switch ((Read-Host 'Choose').Trim().ToLower()) { '1' { $mode = 'install' } '2' { $mode = 'uninstall' } '3' { $mode = 'status' } default { exit } }
}

# ---- payload check (before asking for admin rights) ----
$payload = @{
    exe   = Join-Path $Root 'pcmon\build\BrickStudio.exe'
    agent = Join-Path $Root 'pcmon\pc\pcmon-agent.ps1'
    adb   = Join-Path $Root 'tools\platform-tools'
    build = Join-Path $Root 'pcmon\build'
}
if ($mode -in 'install', 'check') {
    $missing = @()
    if (-not (Test-Path -LiteralPath $payload.exe)) { $missing += 'pcmon\build\BrickStudio.exe' }
    foreach ($x in 'BrickStudio.exe.config', 'LibreHardwareMonitorLib.dll', 'scenehost.exe') { if (-not (Test-Path -LiteralPath (Join-Path $payload.build $x))) { $missing += "pcmon\build\$x" } }
    if (-not (Test-Path -LiteralPath $payload.agent)) { $missing += 'pcmon\pc\pcmon-agent.ps1' }
    foreach ($f in 'adb.exe', 'AdbWinApi.dll', 'AdbWinUsbApi.dll') { if (-not (Test-Path -LiteralPath (Join-Path $payload.adb $f))) { $missing += "tools\platform-tools\$f" } }
    foreach ($f in $PakFiles) { if (-not (Test-Path -LiteralPath (Join-Path $payload.build $f))) { $missing += "pcmon\build\$f" } }
    if ($missing) {
        Say 'Files are missing (this setup file must sit next to the pcmon and tools folders):' Red
        $missing | ForEach-Object { Say "  $_" }
        Stop-Here
    }
    if ($mode -eq 'check') { Say 'All files needed for the install are present.' Green; exit }
}

# ---- elevate once for install / uninstall ----
if ($mode -in 'install', 'uninstall' -and -not (Test-Admin)) {
    Say 'Administrator rights are needed - Windows will ask (UAC)...' Yellow
    try { Start-Process -FilePath $env:ComSpec -Verb RunAs -ArgumentList "/c `"`"$Self`" $mode`"" }
    catch { Say 'Permission was declined; nothing changed.' Red; Stop-Here }
    exit
}

function Stop-All {
    # Ask the running copy to leave the way its Exit menu does, so fan curves are released to automatic
    # first. Versions before the single-window build do not listen; they are stopped the old way.
    $running = @(Get-Process BrickStudio, PCMonitor -ErrorAction SilentlyContinue)
    if ($running.Count -gt 0) {
        foreach ($x in $payload.exe, $Exe, $OldExe) {
            if ($x -and (Test-Path -LiteralPath $x)) {
                try { $p = Start-Process -FilePath $x -ArgumentList '--exit' -Wait -PassThru -WindowStyle Hidden; if ($p.ExitCode -eq 0) { break } } catch { }
            }
        }
    }
    Get-Process BrickStudio, PCMonitor -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" | Where-Object { $_.CommandLine -like '*pcmon-agent.ps1*' } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    Get-Process scenehost -ErrorAction SilentlyContinue | Where-Object { $_.Path -and ($_.Path.StartsWith($Dest, [StringComparison]::OrdinalIgnoreCase) -or $_.Path.StartsWith($OldDest, [StringComparison]::OrdinalIgnoreCase)) } |
        ForEach-Object { Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue }
    # an adb server started from the install folder would keep adb.exe locked
    Get-Process adb -ErrorAction SilentlyContinue | Where-Object { $_.Path -and ($_.Path.StartsWith($Dest, [StringComparison]::OrdinalIgnoreCase) -or $_.Path.StartsWith($OldDest, [StringComparison]::OrdinalIgnoreCase)) } |
        ForEach-Object { Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue }
    Start-Sleep -Milliseconds 1000
}

function Find-Brick($adb) {
    # adb reports "daemon not running; starting now" on stderr; that must not abort the install
    $ErrorActionPreference = 'Continue'
    & $adb start-server 2>$null | Out-Null
    foreach ($line in (& $adb devices 2>$null)) {
        if ($line -match '^(\S+)\s+device\s*$') {
            $s = $Matches[1]
            if (((& $adb -s $s shell 'test -d /mnt/SDCARD/Tools/tg5040 && echo yes') -join '').Trim() -eq 'yes') { return $s }
        }
    }
    return $null
}

# turn on "start with Windows" + "full sensor access" in the program's own settings file; every other line is kept
function Set-StartupConfig {
    $dir = $Data
    if (-not (Test-Path -LiteralPath $Data) -and (Test-Path -LiteralPath $OldData)) { $dir = $OldData }   # the rename did not happen: the old folder is still the one in use
    $file = Join-Path $dir 'config.ini'
    New-Item -ItemType Directory -Force $dir | Out-Null
    $lines = @(); if (Test-Path -LiteralPath $file) { $lines = @(Get-Content -LiteralPath $file | Where-Object { $_ -notmatch '^(StartWithWindows|RunAsAdmin)=' }) }
    $lines += 'StartWithWindows=1', 'RunAsAdmin=1'
    Set-Content -LiteralPath $file -Value $lines -Encoding UTF8
}

try {
switch ($mode) {
    'install' {
        Say '=== Installing Brick Studio ===' Cyan
        Stop-All

        # keep the previous program files so a bad update can be undone (see "Go back to the previous version" in INSTALL.md)
        $from = $null
        if (Test-Path -LiteralPath $Exe) { $from = $Dest } elseif (Test-Path -LiteralPath $OldExe) { $from = $OldDest }
        if ($from) {
            $prev = Join-Path $Dest 'previous'
            if (Test-Path -LiteralPath $prev) { Remove-Item -LiteralPath $prev -Recurse -Force }
            New-Item -ItemType Directory -Force $prev, (Join-Path $prev 'pak') | Out-Null
            Get-ChildItem -LiteralPath $from -File | Copy-Item -Destination $prev -Force
            if (Test-Path (Join-Path $from 'pak')) { Copy-Item -Path (Join-Path $from 'pak\*') -Destination (Join-Path $prev 'pak') -Force }
        }

        # coming from the version called PCMonitor: one program, one name
        if (Test-Path -LiteralPath $OldDest) {
            Say "     Replacing the earlier install in $OldDest"
            $ErrorActionPreference = 'Continue'
            & schtasks.exe /Query /TN $OldTask 2>$null | Out-Null
            if ($LASTEXITCODE -eq 0) { & schtasks.exe /Delete /TN $OldTask /F | Out-Null }
            $ErrorActionPreference = 'Stop'
            Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name $OldTask -ErrorAction SilentlyContinue
            try { Remove-Item -LiteralPath $OldDest -Recurse -Force } catch { Say "     Could not remove $OldDest ($($_.Exception.Message)) - delete it by hand later." Yellow }
        }
        if ((Test-Path -LiteralPath $OldData) -and -not (Test-Path -LiteralPath $Data)) {
            $moved = $false; $why = ''
            foreach ($try in 1..5) {       # the app that just closed can hold the folder for a moment
                try { Rename-Item -LiteralPath $OldData -NewName 'BrickStudio'; $moved = $true; break } catch { $why = $_.Exception.Message; Start-Sleep -Seconds 1 }
            }
            if ($moved) { Say "     Your themes and settings moved to $Data" }
            else { Say "     Your themes and settings stay in $OldData (could not rename: $why). They are still used." Yellow }
        }

        Say "1/3  Copying files to $Dest"
        New-Item -ItemType Directory -Force $Dest, (Join-Path $Dest 'adb'), (Join-Path $Dest 'pak') | Out-Null
        Copy-Item -LiteralPath $payload.exe -Destination $Exe -Force
        # sensor / fan-control libraries (LibreHardwareMonitorLib and what it loads) + runtime config
        Copy-Item -Path (Join-Path $payload.build '*.dll') -Destination $Dest -Force
        Copy-Item -LiteralPath (Join-Path $payload.build 'BrickStudio.exe.config') -Destination $Dest -Force
        Copy-Item -LiteralPath $payload.agent -Destination (Join-Path $Dest 'pcmon-agent.ps1') -Force
        Copy-Item -Path (Join-Path $payload.adb '*') -Destination (Join-Path $Dest 'adb') -Recurse -Force
        foreach ($f in $PakFiles) { Copy-Item -LiteralPath (Join-Path $payload.build $f) -Destination (Join-Path $Dest "pak\$f") -Force }
        # Studio: the renderer built for this PC (live preview) and the editor fonts
        if (Test-Path (Join-Path $payload.build 'scenehost.exe')) { Copy-Item -LiteralPath (Join-Path $payload.build 'scenehost.exe') -Destination $Dest -Force }
        if (Test-Path (Join-Path $payload.build 'uifonts')) { Copy-Item -Path (Join-Path $payload.build 'uifonts') -Destination $Dest -Recurse -Force }
        $adb = Join-Path $Dest 'adb\adb.exe'

        Say '2/3  Installing the display app on the Brick'
        $ErrorActionPreference = 'Continue'     # adb writes progress to stderr
        $dev = Find-Brick $adb
        if ($dev) {
            & $adb -s $dev shell "if [ -d $OldPak ] && [ ! -d $PakDir ]; then killall pcmon.elf 2>/dev/null; sleep 1; mv $OldPak $PakDir; sync; fi" | Out-Null
            & $adb -s $dev shell "mkdir -p $PakDir" | Out-Null
            foreach ($f in $PakFiles) {
                & $adb -s $dev push (Join-Path $Dest "pak\$f") "$PakDir/$f.new" 2>&1 | Out-Null
                if ($LASTEXITCODE -ne 0) { $ErrorActionPreference = 'Stop'; throw "Could not copy $f to the Brick" }
            }
            & $adb -s $dev shell "cd $PakDir && for f in $($PakFiles -join ' '); do mv -f `$f.new `$f; done; chmod 755 pcmon.elf launch.sh autolaunch.sh; sync; killall pcmon.elf 2>/dev/null; true" | Out-Null
            Say "     Installed on the Brick ($dev). Themes already on it are kept." Green
        } else {
            Say '     No Brick on USB - skipped. Plug it in later and use the Device page in Brick Studio.' Yellow
        }

        $ErrorActionPreference = 'Stop'
        Say '3/3  Start with Windows + Start menu shortcut'
        $user = (Get-CimInstance Win32_ComputerSystem).UserName
        if (-not $user) { $user = "$env:USERDOMAIN\$env:USERNAME" }
        $p = Start-Process -FilePath $Exe -ArgumentList '--register-task', "`"$user`"" -Wait -PassThru
        if ($p.ExitCode -ne 0) { throw "Could not create the start-up task (code $($p.ExitCode))" }
        Set-StartupConfig
        $ws = New-Object -ComObject WScript.Shell
        if (Test-Path -LiteralPath $OldShortcut) { Remove-Item -LiteralPath $OldShortcut -Force }
        $lnk = $ws.CreateShortcut($Shortcut); $lnk.TargetPath = $Exe; $lnk.WorkingDirectory = $Dest; $lnk.Description = 'Brick Studio - PC stats on the TrimUI Brick'; $lnk.Save()
        & schtasks.exe /Run /TN $TaskName | Out-Null
        Start-Sleep -Seconds 4
        Start-Process -FilePath $Exe            # a second launch only asks the running copy to show its window
        Say "     Task '$TaskName' registered for $user; the program is running." Green
        Say ''
        Say 'Done. The Brick Studio window is opening: Device > Templates > Studio > Apply.' Green
        Say 'Closing the window keeps monitoring running; the tray icon (three stripes) opens it again.'
        Say 'This window closes by itself.' DarkGray
        Start-Sleep -Seconds 4
        exit
    }
    'uninstall' {
        Say '=== Removing Brick Studio ===' Cyan
        Stop-All
        $ErrorActionPreference = 'Continue'
        foreach ($tn in $TaskName, $OldTask) {
            & schtasks.exe /Query /TN $tn 2>$null | Out-Null
            if ($LASTEXITCODE -eq 0) { & schtasks.exe /Delete /TN $tn /F | Out-Null; Say "Removed the task '$tn'." }
            Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name $tn -ErrorAction SilentlyContinue
        }
        foreach ($s in $Shortcut, $OldShortcut) { if (Test-Path -LiteralPath $s) { Remove-Item -LiteralPath $s -Force } }
        $adb = Join-Path $Dest 'adb\adb.exe'
        if (-not (Test-Path -LiteralPath $adb)) { $adb = Join-Path $OldDest 'adb\adb.exe' }
        if (Test-Path -LiteralPath $adb) {
            $dev = Find-Brick $adb
            if ($dev -and (Read-Host 'Also remove the display app from the Brick? (y/N)').Trim().ToLower() -eq 'y') {
                & $adb -s $dev shell "killall pcmon.elf 2>/dev/null; rm -rf $PakDir $OldPak; sync" | Out-Null
                Say 'Removed the display app from the Brick.'
            }
            & $adb kill-server 2>$null | Out-Null
            Start-Sleep -Milliseconds 800
        }
        foreach ($d in $Dest, $OldDest) { if (Test-Path -LiteralPath $d) { Remove-Item -LiteralPath $d -Recurse -Force; Say "Removed $d" } }
        foreach ($data in $Data, $OldData) {
            if (Test-Path -LiteralPath $data) {
                if ((Read-Host "Also delete your themes, pictures and settings in $data ? (y/N)").Trim().ToLower() -eq 'y') { Remove-Item -LiteralPath $data -Recurse -Force; Say "Removed $data" }
                else { Say "Kept your themes and settings in $data" }
            }
        }
        Say 'Uninstall finished.' Green
    }
    'status' {
        & schtasks.exe /Query /TN $TaskName 2>$null | Out-Null
        if ($LASTEXITCODE -eq 0) { Say "Start-up task '$TaskName': present" } else { Say "Start-up task '$TaskName': not present" Yellow }
        Say "Install folder $Dest : $(if (Test-Path -LiteralPath $Exe) { 'present' } else { 'not present' })"
        if (Test-Path -LiteralPath $OldExe) { Say "Earlier install (PCMonitor) still present in $OldDest - run install to replace it" Yellow }
        $run = @(Get-Process BrickStudio, PCMonitor -ErrorAction SilentlyContinue)
        Say "Program running: $(if ($run.Count) { 'yes (' + ($run | ForEach-Object { $_.Path }) + ')' } else { 'no' })"
    }
    default { Say "Unknown command '$mode'. Use: install | uninstall | status" Red }
}
} catch {
    Say ''
    Say "Setup stopped: $($_.Exception.Message)" Red
    Say 'Nothing else was changed. Your themes and settings are untouched; the previous program files are in the "previous" folder.' Yellow
    try { Set-Content -LiteralPath (Join-Path $env:TEMP 'BrickStudio-Setup-error.txt') -Value ($_ | Out-String) } catch { }
}
Stop-Here