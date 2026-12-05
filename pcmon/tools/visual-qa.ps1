# Brick visual-QA gate (see .claude/skills/brick-visual-qa).
# Builds the production renderer as a host offscreen harness (device/qa.c -> qa.exe), renders every
# theme x every page x edge-case fixtures to native 1024x768 PNGs, asserts layout invariants from
# real glyph ink (clipping, divider-vs-text gap, text overlap), writes a contact sheet, and exits
# non-zero if any check fails or a screenshot is missing. No device, hardware or RGB access.
param(
    [string]$Zig,
    [switch]$KeepBmp
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$root = Split-Path -Parent $PSScriptRoot            # pcmon/
$dev = Join-Path $root 'device'
$fonts = Join-Path $root 'build\fonts.bin'
$outDir = Join-Path $root 'build\qa'
$exe = Join-Path $root 'build\qa.exe'
New-Item -ItemType Directory -Force $outDir | Out-Null

if (-not (Test-Path $fonts)) { & (Join-Path $root 'pc\gen-font.ps1') -OutFile $fonts | Out-Null }
if (-not $Zig) {
    $z = Get-ChildItem (Join-Path $root '..\tools') -Filter zig.exe -Recurse -Depth 2 -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($z) { $Zig = $z.FullName } else { $Zig = 'zig' }
}

Write-Host "Building host QA harness..." -ForegroundColor Cyan
& $Zig cc -target x86_64-windows-gnu -O2 -std=c11 -o $exe (Join-Path $dev 'qa.c')
if ($LASTEXITCODE -ne 0) { throw 'qa.c build failed' }

# theme names must match themes[] order in device/pcmon.c
$themes = 'plank', 'midnight', 'synthwave', 'amber', 'matrix', 'crimson', 'arctic', 'mono', 'crt'
$fixtures = [ordered]@{
    normal = 'pcmon1 host=PLANK-QA time=12:00:00 cpun=AMD_Ryzen_7_7800X3D thr=16 cpu=23 cpuf=4.80 cput=48 ramu=12.4 ramt=32.0 gpun=RTX_4070 gpu=46 gput=54 gpuw=160 cpuw=96 sysw=412 xt=ENERGY xs=COST xv=1.84 xd=2 xu=$ xb=1 xr=NOW:412_W xr=TODAY:6.2_kWh xr=THIS_MONTH:186.4_kWh xr=BILL:$31.20 xr=LAST_MONTH:$28.75 gpufan=38 vramu=6.2 vramt=12.0 dn=1180000 up=94000 upt=15200 disk=C:455:500 disk=D:600:1000 disk=E:1880:2000 pump=3200 wtemp=30.5 flow=150 fan=CPU_Fan:1100 fan=Chassis_1:800 cplan=Pro meter=5-hour:37:133 meter=Weekly:92:4010 mt=Midnight_City ma=M83 mapp=Spotify mpos=137 mdur=243 mplay=1'
    max    = 'pcmon1 host=VERY-LONG-HOSTNAME-MACHINE time=23:59:59 cpun=AMD_Ryzen_Threadripper_PRO_7995WX thr=128 cpu=100 cpuf=5.95 cput=100 ramu=255.9 ramt=256.0 gpun=NVIDIA_RTX_4080_SUPER_Founders_Edition gpu=100 gput=92 gpuw=599 cpuw=320 sysw=1999 xt=A_LONG_BLOCK_TITLE xs=a_long_subtitle_text_goes_here xv=1234567.89 xd=2 xu=units xr=A_VERY_LONG_ROW_LABEL:1,234,567.89_units xr=SECOND:99,999.99 xr=THIRD:n/a xr=FOURTH:100% xr=FIFTH:0 gpufan=100 vramu=24.0 vramt=24.0 dn=1258000000 up=1258000000 upt=950400 disk=C:999:1000 disk=D:9999:10000 disk=E:50:9314 pump=9999 wtemp=100.0 flow=999 fan=CPU_Pump_Header:9999 fan=Front_Intake_Top:3200 cplan=Team_Premium_Annual meter=5-hour:100:5 meter=Weekly:100:14400 mt=A_Really_Long_Track_Title_That_Goes_On_And_On_(Extended_... ma=An_Artist_With_A_Very_Long_Name_feat._Others mapp=MediaPlayerLongName mpos=35999 mdur=36000 mplay=0'
    min    = 'pcmon1 host=PC time=00:00:00 cpun=CPU thr=1 cpu=0 cpuf=0 ramu=0.1 ramt=8.0 gpu=-1 dn=0 up=0 upt=0 disk=C:1:500 xt=EMPTY xn=No_answer_from_the_address_set_up_on_the_PC cnote=Off_-_turn_on_in_Brick_Studio_settings_please'
}

$cases = @()
$totalFail = 0
foreach ($ti in 0..($themes.Count - 1)) {
    foreach ($page in $(if ($ti -eq 0) { 0, 1, 2, 3, 4, 5 } else { 0, 1 })) {    # page 2 = PLAN K Media screen, 3 = custom block, 4 / 5 = power block
        foreach ($fx in $fixtures.Keys) {
            $name = "{0}_p{1}_{2}" -f $themes[$ti], $page, $fx
            $bmp = Join-Path $outDir "$name.bmp"
            $png = Join-Path $outDir "$name.png"
            $log = & $exe $fonts $ti $page $bmp $fixtures[$fx] 2>&1
            $code = $LASTEXITCODE
            if (Test-Path $bmp) {
                $img = [System.Drawing.Image]::FromFile($bmp)
                $img.Save($png, [System.Drawing.Imaging.ImageFormat]::Png); $img.Dispose()
                if (-not $KeepBmp) { Remove-Item $bmp -Force }
            }
            $fail = $code -ne 0
            if ($fail) { $totalFail++ }
            $cases += [pscustomobject]@{ Name = $name; Theme = $themes[$ti]; Page = $page; Fixture = $fx; Png = $png; Fail = $fail; Log = ($log -join "`n") }
            $line = ($log | Where-Object { $_ -match 'PASS|FAIL' }) -join '; '
            Write-Host ("{0,-22} {1}" -f $name, $line) -ForegroundColor ($(if ($fail) { 'Red' } else { 'DarkGray' }))
        }
    }
}

# system screens (waiting for the PC, PC shutting down): one fixed look, rendered once
$sys = @(@(90, 'sys_waiting'), @(91, 'sys_waiting_no_usb'), @(92, 'sys_countdown_5'), @(93, 'sys_countdown_1'), @(94, 'sys_boom'))
foreach ($entry in $sys) {
    $pg = $entry[0]; $name = $entry[1]
    $bmp = Join-Path $outDir "$name.bmp"; $png = Join-Path $outDir "$name.png"
    $log = & $exe $fonts 0 $pg $bmp 'pcmon1 host=PC' 2>&1
    $code = $LASTEXITCODE
    if (Test-Path $bmp) { $img = [System.Drawing.Image]::FromFile($bmp); $img.Save($png, [System.Drawing.Imaging.ImageFormat]::Png); $img.Dispose(); if (-not $KeepBmp) { Remove-Item $bmp -Force } }
    $fail = $code -ne 0 -or -not (Test-Path $png)
    if ($fail) { $totalFail++ }
    $cases += [pscustomobject]@{ Name = $name; Theme = 'system'; Page = $pg; Fixture = ''; Png = $png; Fail = $fail; Log = ($log -join "`n") }
    Write-Host ("{0,-22} {1}" -f $name, (($log | Where-Object { $_ -match 'PASS|FAIL' }) -join '; ')) -ForegroundColor ($(if ($fail) { 'Red' } else { 'DarkGray' }))
}

# screen changes: every effect caught early, half-way and late going forward, and half-way going back.
# Composites of two finished screens - nothing is measured, they are rendered to be looked at.
$effects = 'slide', 'depth', 'fade', 'zoom', 'sweep', 'blinds', 'glitch'      # order of TR_* in device/scene.inc
$steps = '20', '50', '80', 'back50'
$trCases = @()
foreach ($ei in 0..($effects.Count - 1)) {
    foreach ($si in 0..($steps.Count - 1)) {
        $name = "tr_{0}_{1}" -f $effects[$ei], $steps[$si]
        $bmp = Join-Path $outDir "$name.bmp"; $png = Join-Path $outDir "$name.png"
        if (Test-Path $png) { Remove-Item $png -Force }
        $log = & $exe $fonts 0 (100 + $ei * 10 + $si) $bmp $fixtures['normal'] 2>&1
        $code = $LASTEXITCODE
        if (Test-Path $bmp) { $img = [System.Drawing.Image]::FromFile($bmp); $img.Save($png, [System.Drawing.Imaging.ImageFormat]::Png); $img.Dispose(); if (-not $KeepBmp) { Remove-Item $bmp -Force } }
        $fail = $code -ne 0 -or -not (Test-Path $png)
        if ($fail) { $totalFail++ }
        $c = [pscustomobject]@{ Name = $name; Theme = 'change'; Page = 100 + $ei * 10 + $si; Fixture = ''; Png = $png; Fail = $fail; Log = ($log -join "`n") }
        $cases += $c; $trCases += $c
        Write-Host ("{0,-22} {1}" -f $name, $(if ($fail) { 'FAIL (not rendered)' } else { 'rendered' })) -ForegroundColor ($(if ($fail) { 'Red' } else { 'DarkGray' }))
    }
}
$trW = 384; $trH = 288
$trSheet = New-Object System.Drawing.Bitmap((96 + $steps.Count * ($trW + 6)), (28 + $effects.Count * ($trH + 6)))
$tg = [System.Drawing.Graphics]::FromImage($trSheet)
$tg.Clear([System.Drawing.Color]::FromArgb(24, 26, 24))
$tFont = New-Object System.Drawing.Font('Segoe UI', 9, [System.Drawing.FontStyle]::Bold)
for ($si = 0; $si -lt $steps.Count; $si++) { $tg.DrawString($steps[$si], $tFont, [System.Drawing.Brushes]::Gainsboro, 96 + $si * ($trW + 6), 6) }
for ($ei = 0; $ei -lt $effects.Count; $ei++) {
    $ry = 28 + $ei * ($trH + 6)
    $tg.DrawString($effects[$ei], $tFont, [System.Drawing.Brushes]::Gainsboro, 6, $ry + $trH / 2)
    for ($si = 0; $si -lt $steps.Count; $si++) {
        $c = $trCases[$ei * $steps.Count + $si]
        if (Test-Path $c.Png) { $im = [System.Drawing.Image]::FromFile($c.Png); $tg.DrawImage($im, 96 + $si * ($trW + 6), $ry, $trW, $trH); $im.Dispose() }
    }
}
$trSheetPath = Join-Path $outDir '_transitions.png'
$trSheet.Save($trSheetPath, [System.Drawing.Imaging.ImageFormat]::Png)
$tg.Dispose(); $trSheet.Dispose()

# contact sheet: rows = theme, columns = page x fixture
$cols = $fixtures.Count * 6
$tw = 320; $thh = 240; $padL = 96; $padT = 28; $gap = 6
$sheetW = $padL + $cols * ($tw + $gap)
$sheetH = $padT + $themes.Count * ($thh + $gap + 16)
$sheet = New-Object System.Drawing.Bitmap($sheetW, $sheetH)
$g = [System.Drawing.Graphics]::FromImage($sheet)
$g.Clear([System.Drawing.Color]::FromArgb(24, 26, 24))
$fontS = New-Object System.Drawing.Font('Segoe UI', 8)
$fontH = New-Object System.Drawing.Font('Segoe UI', 9, [System.Drawing.FontStyle]::Bold)
$white = [System.Drawing.Brushes]::Gainsboro
$ci = 0
foreach ($page in 0, 1, 2, 3, 4, 5) { foreach ($fx in $fixtures.Keys) {
    $g.DrawString("p$page/$fx", $fontS, $white, $padL + $ci * ($tw + $gap), 8); $ci++
} }
for ($r = 0; $r -lt $themes.Count; $r++) {
    $ry = $padT + $r * ($thh + $gap + 16)
    $g.DrawString($themes[$r], $fontH, $white, 6, $ry + $thh / 2)
    $ci = 0
    foreach ($page in 0, 1, 2, 3, 4, 5) { foreach ($fx in $fixtures.Keys) {
        $c = $cases | Where-Object { $_.Theme -eq $themes[$r] -and $_.Page -eq $page -and $_.Fixture -eq $fx } | Select-Object -First 1
        $x = $padL + $ci * ($tw + $gap)
        if ($c -and (Test-Path $c.Png)) {
            $im = [System.Drawing.Image]::FromFile($c.Png)
            $g.DrawImage($im, $x, $ry, $tw, $thh); $im.Dispose()
        }
        if (-not $c) { $ci++; continue }
        $pen = New-Object System.Drawing.Pen(([System.Drawing.Color]::FromArgb(($(if ($c.Fail) { 255 } else { 90 })), ($(if ($c.Fail) { 90 } else { 120 })), 90)), ($(if ($c.Fail) { 3 } else { 1 })))
        $g.DrawRectangle($pen, $x, $ry, $tw, $thh)
        if ($c -and $c.Fail) { $g.DrawString('FAIL', $fontH, [System.Drawing.Brushes]::OrangeRed, $x + 6, $ry + 6) }
        $ci++
    } }
}
$sheetPath = Join-Path $outDir '_contact-sheet.png'
$sheet.Save($sheetPath, [System.Drawing.Imaging.ImageFormat]::Png)
$g.Dispose(); $sheet.Dispose()

Write-Host ''
Write-Host ("Cases: {0}  Failures: {1}" -f $cases.Count, $totalFail) -ForegroundColor ($(if ($totalFail) { 'Red' } else { 'Green' }))
Write-Host "Contact sheet: $sheetPath"
Write-Host "Screen changes: $trSheetPath"
if ($totalFail -gt 0) { exit 1 }
