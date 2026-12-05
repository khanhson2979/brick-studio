# Makes the pictures used by README.md (docs\images). Nothing in them comes from a real PC:
#   - Brick screens: the production renderer built for the PC (pcmon\build\qa.exe, made by visual-qa.cmd),
#     fed the sample line below.
#   - Application windows: BrickStudio.exe opened on an empty, temporary settings folder (its page-capture
#     self-test, which shows sample data and demo fans).
# Look at every picture before publishing it: the leak search in export-github.ps1 reads text, not pictures.
param(
    [string]$Out,
    [switch]$SkipApp          # only the renderer pictures (no window is opened)
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$pcmon = Split-Path -Parent $PSScriptRoot
$repo = Split-Path -Parent $pcmon
if (-not $Out) { $Out = Join-Path $repo 'docs\images' }
$qa = Join-Path $pcmon 'build\qa.exe'; $fontsBin = Join-Path $pcmon 'build\fonts.bin'; $exe = Join-Path $pcmon 'build\BrickStudio.exe'
if (-not (Test-Path $qa) -or -not (Test-Path $fontsBin)) { throw 'Run visual-qa.cmd first (it builds pcmon\build\qa.exe and fonts.bin).' }
New-Item -ItemType Directory -Force $Out | Out-Null
$tmp = Join-Path $env:TEMP ('brickstudio-readme-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force $tmp | Out-Null

# ---- the sample line: invented, round numbers ----
$sample = 'pcmon1 host=PLAN-K time=12:00:00 cpun=AMD_Ryzen_7_7800X3D thr=16 cpu=23 cpuf=4.80 cput=48 ramu=12.4 ramt=32.0 gpun=RTX_4070 gpu=46 gput=54 gpuw=160 cpuw=96 sysw=412 gpufan=38 vramu=6.2 vramt=12.0 dn=1180000 up=94000 upt=15200 disk=C:200:500 disk=D:600:1000 pump=3200 wtemp=30.5 flow=150 fan=CPU_Fan:1100 fan=Chassis_1:800 cplan=Pro meter=5-hour:37:133 meter=Weekly:62:4010 mt=Night_Drive ma=Sample_Artist mapp=Player mpos=137 mdur=243 mplay=1'

# ---- PLAN K colours ----
function Get-Rgb([string]$hex, [int]$a = 255) { [Drawing.Color]::FromArgb($a, [Convert]::ToInt32($hex.Substring(0, 2), 16), [Convert]::ToInt32($hex.Substring(2, 2), 16), [Convert]::ToInt32($hex.Substring(4, 2), 16)) }
$graphite = Get-Rgb '202320'; $matcha = Get-Rgb 'C3D2A5'; $offwhite = Get-Rgb 'E8E6DD'; $titanium = Get-Rgb '858B87'
$bezel = Get-Rgb '131513'; $edge = Get-Rgb '3A3F3B'

$script:fontFiles = @{}
function Get-Face([string]$file, [single]$px) {
    if (-not $script:fontFiles.ContainsKey($file)) { $c = New-Object Drawing.Text.PrivateFontCollection; $c.AddFontFile($file); $script:fontFiles[$file] = $c }
    New-Object Drawing.Font($script:fontFiles[$file].Families[0], $px, [Drawing.FontStyle]::Regular, [Drawing.GraphicsUnit]::Pixel)
}
$ui = Join-Path $pcmon 'tray\uifonts'
$fDisplay = Join-Path $ui 'space-grotesk-600.ttf'; $fHead = Join-Path $ui 'space-grotesk-500.ttf'; $fMono = Join-Path $ui 'ibm-plex-mono-500.ttf'; $fText = Join-Path $ui 'inter-400.ttf'

function Get-Screen([int]$theme, [int]$page, [string]$name) {
    $bmp = Join-Path $tmp "$name.bmp"
    & $qa $fontsBin $theme $page $bmp $sample | Out-Null
    if (-not (Test-Path $bmp)) { throw "the renderer did not draw $name" }
    $src = [Drawing.Image]::FromFile($bmp); $copy = New-Object Drawing.Bitmap($src); $src.Dispose(); Remove-Item $bmp -Force
    return $copy
}
function New-Canvas([int]$w, [int]$h) {
    $b = New-Object Drawing.Bitmap($w, $h, [Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $g = [Drawing.Graphics]::FromImage($b); $g.Clear($graphite)
    $g.SmoothingMode = 'AntiAlias'; $g.InterpolationMode = 'HighQualityBicubic'; $g.PixelOffsetMode = 'HighQuality'; $g.TextRenderingHint = 'AntiAliasGridFit'
    return $b, $g
}
function Add-Text($g, [string]$s, $font, $color, [single]$x, [single]$y) {
    $br = New-Object Drawing.SolidBrush($color); $fmt = [Drawing.StringFormat]::GenericTypographic
    $g.DrawString($s, $font, $br, $x, $y, $fmt); $br.Dispose()
}
function Add-Screen($g, $img, [int]$x, [int]$y, [int]$w, [int]$h) {
    $g.DrawImage($img, $x, $y, $w, $h)
    $pen = New-Object Drawing.Pen($edge, 1); $g.DrawRectangle($pen, $x, $y, $w - 1, $h - 1); $pen.Dispose()
}
function Add-Hatch($g, [int]$x, [int]$y, [int]$w, [int]$h, [int]$lit) {      # the slanted bar of the PLAN K screens
    $n = [int]($w / 14)
    for ($i = 0; $i -lt $n; $i++) {
        $c = if ($i -lt $lit) { $matcha } else { Get-Rgb '858B87' 70 }
        $br = New-Object Drawing.SolidBrush($c); $x0 = $x + $i * 14
        $g.FillPolygon($br, [Drawing.PointF[]]@((New-Object Drawing.PointF(($x0 + 6), $y)), (New-Object Drawing.PointF(($x0 + 14), $y)), (New-Object Drawing.PointF(($x0 + 8), ($y + $h))), (New-Object Drawing.PointF($x0, ($y + $h)))))
        $br.Dispose()
    }
}
function Save-Png($bmp, [string]$name) { $p = Join-Path $Out $name; $bmp.Save($p, [Drawing.Imaging.ImageFormat]::Png); "{0,-22} {1} x {2}  {3:N0} KB" -f $name, $bmp.Width, $bmp.Height, ((Get-Item $p).Length / 1KB) }

# ---- banner: wordmark, tagline, the first PLAN K screen ----
$p0 = Get-Screen 0 0 'plank0'; $p1 = Get-Screen 0 1 'plank1'; $p2 = Get-Screen 0 2 'plank2'
$b, $g = New-Canvas 1600 800
Add-Text $g 'PLAN K   /   TRIMUI BRICK PRO   /   1024 x 768' (Get-Face $fMono 19) $titanium 100 148
$br = New-Object Drawing.SolidBrush($matcha); $g.FillRectangle($br, 100, 190, 72, 3); $br.Dispose()
Add-Text $g 'Brick' (Get-Face $fDisplay 138) $offwhite 92 214
Add-Text $g 'Studio' (Get-Face $fDisplay 138) $offwhite 92 352
Add-Text $g 'Small screen. Bigger purpose.' (Get-Face $fHead 40) $matcha 100 540
Add-Text $g 'A customizable PC companion for the TrimUI Brick Pro.' (Get-Face $fText 23) $titanium 100 602
Add-Hatch $g 100 676 252 16 7
Add-Text $g 'khanhsson.com' (Get-Face $fMono 19) $titanium 376 672
$sx = 856; $sy = 152; $sw = 644; $sh = 483
$path = New-Object Drawing.Drawing2D.GraphicsPath; $r = 26; $bx = $sx - 22; $by = $sy - 22; $bw = $sw + 44; $bh = $sh + 44
$path.AddArc($bx, $by, $r * 2, $r * 2, 180, 90); $path.AddArc($bx + $bw - $r * 2, $by, $r * 2, $r * 2, 270, 90); $path.AddArc($bx + $bw - $r * 2, $by + $bh - $r * 2, $r * 2, $r * 2, 0, 90); $path.AddArc($bx, $by + $bh - $r * 2, $r * 2, $r * 2, 90, 90); $path.CloseFigure()
$br = New-Object Drawing.SolidBrush($bezel); $g.FillPath($br, $path); $br.Dispose()
$pen = New-Object Drawing.Pen($edge, 1.5); $g.DrawPath($pen, $path); $pen.Dispose(); $path.Dispose()
$g.DrawImage($p0, $sx, $sy, $sw, $sh)
Add-Text $g 'RENDERER OUTPUT, SAMPLE DATA' (Get-Face $fMono 15) $titanium ($sx - 22) ($sy + $sh + 44)
Save-Png $b 'banner.png'; $g.Dispose(); $b.Dispose()

# ---- the three PLAN K screens ----
$b, $g = New-Canvas 1600 470
$labels = '01   SYSTEM', '02   COOLING AND AI', '03   MEDIA'; $shots = $p0, $p1, $p2
for ($i = 0; $i -lt 3; $i++) { $x = 40 + $i * 512; Add-Screen $g $shots[$i] $x 36 496 372; Add-Text $g $labels[$i] (Get-Face $fMono 17) $titanium $x 424 }
Save-Png $b 'screens.png'; $g.Dispose(); $b.Dispose()

# ---- grids of eight / seven screens ----
function Save-Grid([string]$name, $items) {          # items: @{ Label; Image }
    $cw = 376; $ch = 282; $rows = [Math]::Ceiling($items.Count / 4)
    $b, $g = New-Canvas 1600 (36 + $rows * ($ch + 54))
    for ($i = 0; $i -lt $items.Count; $i++) {
        $x = 24 + ($i % 4) * ($cw + 16); $y = 36 + [Math]::Floor($i / 4) * ($ch + 54)
        Add-Screen $g $items[$i].Image $x $y $cw $ch; Add-Text $g $items[$i].Label (Get-Face $fMono 17) $titanium $x ($y + $ch + 12)
    }
    Save-Png $b $name; $g.Dispose(); $b.Dispose()
    foreach ($it in $items) { $it.Image.Dispose() }
}
$themeNames = 'MIDNIGHT', 'SYNTHWAVE', 'AMBER', 'MATRIX', 'CRIMSON', 'ARCTIC', 'MONO', 'CRT'      # themes[] 1..8 in device\pcmon.c
Save-Grid 'themes.png' @(1..8 | ForEach-Object { @{ Label = $themeNames[$_ - 1]; Image = (Get-Screen $_ 0 "theme$_") } })
$effects = 'SLIDE', 'DEPTH', 'FADE', 'ZOOM', 'SWEEP', 'PANELS', 'GLITCH'                           # TR_* in device\scene.inc
Save-Grid 'transitions.png' @(0..6 | ForEach-Object { @{ Label = $effects[$_] + '   half-way'; Image = (Get-Screen 0 (100 + $_ * 10 + 1) "tr$_") } })
$p0.Dispose(); $p1.Dispose(); $p2.Dispose()

# ---- the application: three pages, opened on an empty settings folder ----
if (-not $SkipApp) {
    if (-not (Test-Path $exe)) { throw 'Run pcmon\tray\build-tray.ps1 first.' }
    $cfg = Join-Path $tmp 'settings'; $shots = Join-Path $tmp 'app'
    $env:BRICKSTUDIO_TEST_DIR = $cfg
    try {
        foreach ($pass in 1, 2) {                        # the second pass has the small screen previews ready
            $p = Start-Process $exe -ArgumentList '--studio-shell', "`"$shots`"" -PassThru
            if (-not $p.WaitForExit(180000)) { $p.Kill(); throw 'the application did not finish its page captures' }
        }
    } finally { Remove-Item Env:\BRICKSTUDIO_TEST_DIR }
    foreach ($n in 'studio', 'templates', 'fans') {
        $src = Join-Path $shots "app-$n.png"; if (-not (Test-Path $src)) { throw "no capture of the $n page" }
        Copy-Item $src (Join-Path $Out "app-$n.png") -Force
        $im = [Drawing.Image]::FromFile((Join-Path $Out "app-$n.png")); "{0,-22} {1} x {2}  {3:N0} KB" -f "app-$n.png", $im.Width, $im.Height, ((Get-Item (Join-Path $Out "app-$n.png")).Length / 1KB); $im.Dispose()
    }
}
Remove-Item $tmp -Recurse -Force
"Pictures are in $Out - look at each one before publishing."
