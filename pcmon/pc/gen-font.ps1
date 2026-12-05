# Rasterizes TrueType fonts into fonts.bin for the Brick app (anti-aliased alpha glyphs).
# Format: "PCF2", u32 nfonts, then per font:
#   u32 height, u32 ascent (baseline offset from top), u32 count (chars 32..32+count-1),
#   per glyph: u16 advance, u16 bitmapWidth; then for each glyph bitmapWidth*height alpha bytes.
#   Glyphs are drawn at x - PAD. Char 127 is the degree sign.
# The slot order below must match the F_* enum in device/pcmon.c.
#
# The big digits (slots F_XL, F_C, F_N) sit in a fixed box - line height, baseline, digit height and the
# width of a zero - so the layout does not depend on which font fills it. The default, Stalinist One, is
# narrowed to that width and slanted 8 degrees. -DigitFont <file> puts any other font in the same box,
# drawn as designed (no narrowing, no slant).
param(
    [string]$OutFile = "$PSScriptRoot\..\build\fonts.bin",
    [string]$FontDir,
    [string]$DigitFont
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

if (-not $FontDir) {
    foreach ($c in "$PSScriptRoot\..\..\fonts", "$PSScriptRoot\..\fonts") { if (Test-Path -LiteralPath $c) { $FontDir = $c; break } }
}
if (-not $FontDir -or -not (Test-Path -LiteralPath $FontDir)) { throw 'Font folder not found. Pass -FontDir <folder with the .ttf files>.' }

$slots = @(
    @{ File = 'SpaceMono-Regular.ttf'; Px = 21 },   # F_S   small labels
    @{ File = 'SpaceMono-Bold.ttf';    Px = 30 },   # F_M   values
    @{ File = 'Orbitron-Bold.ttf';     Px = 50 },   # F_L   percent sign, big title
    @{ Digit = $true; Px = 104; H = 122 },          # F_XL  big digits
    @{ File = 'Orbitron-Bold.ttf';     Px = 28 },   # F_T   card titles, host name
    @{ Digit = $true; Px = 38;  H = 46 },           # F_C   clock
    @{ Digit = $true; Px = 60;  H = 72 }            # F_N   medium digits (page 2)
)
# the digit box, as fractions of the slot's pixel size
$DigitTop = 0.1543; $DigitBase = 0.8379; $DigitZero = 0.7324
$digitFile = Join-Path $FontDir 'StalinistOne-Regular.ttf'; $digitSlant = 8.0; $digitFit = $true
if ($DigitFont) { $digitFile = $DigitFont; $digitSlant = 0.0; $digitFit = $false }

$PAD = 3
$chars = @(32..126 | ForEach-Object { [string][char]$_ }) + @([string][char]0xB0)

$ms = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter($ms)
$bw.Write([Text.Encoding]::ASCII.GetBytes('PCF2'))
$bw.Write([uint32]$slots.Count)

$fmt = [System.Drawing.StringFormat]::GenericTypographic.Clone()
$fmt.FormatFlags = $fmt.FormatFlags -bor [System.Drawing.StringFormatFlags]::MeasureTrailingSpaces
$scratch = New-Object System.Drawing.Bitmap(8, 8)
$gs = [System.Drawing.Graphics]::FromImage($scratch)
$gs.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAlias

foreach ($slot in $slots) {
    $path = if ($slot.Digit) { $digitFile } else { Join-Path $FontDir $slot.File }
    if (-not (Test-Path -LiteralPath $path)) { throw "Missing font file: $path" }
    $pfc = New-Object System.Drawing.Text.PrivateFontCollection
    $pfc.AddFontFile((Resolve-Path -LiteralPath $path).Path)
    $fam = $pfc.Families[0]
    $style = [System.Drawing.FontStyle]::Regular
    if (-not $fam.IsStyleAvailable($style)) { $style = [System.Drawing.FontStyle]::Bold }
    $px = $slot.Px
    $font = New-Object System.Drawing.Font($fam, $px, $style, [System.Drawing.GraphicsUnit]::Pixel)
    $h = [int][math]::Ceiling($font.GetHeight()) + 2
    $ascent = [int][math]::Round($px * $fam.GetCellAscent($style) / $fam.GetEmHeight($style))
    $sx = 1.0; $tan = 0.0; $dy = 0.0; $base = 0.0; $extra = 0
    if ($slot.Digit) {
        # size the font so its zero is as tall as the box, then seat it on the box's baseline
        $origin = New-Object System.Drawing.PointF 0, 0
        $gp = New-Object System.Drawing.Drawing2D.GraphicsPath
        $gp.AddString('0', $fam, [int]$style, [single]$px, $origin, $fmt); $b = $gp.GetBounds(); $gp.Dispose()
        $size = $px * (($DigitBase - $DigitTop) * $px) / $b.Height
        $font.Dispose()
        $font = New-Object System.Drawing.Font($fam, [single]$size, $style, [System.Drawing.GraphicsUnit]::Pixel)
        $gp = New-Object System.Drawing.Drawing2D.GraphicsPath
        $gp.AddString('0', $fam, [int]$style, [single]$size, $origin, $fmt); $b = $gp.GetBounds(); $gp.Dispose()
        $h = $slot.H; $base = $DigitBase * $px; $ascent = [int][math]::Round($base); $dy = $base - $b.Bottom
        if ($digitFit) { $sx = $DigitZero * $px / $gs.MeasureString('0', $font, 10000, $fmt).Width }
        $tan = [math]::Tan($digitSlant * [math]::PI / 180)
        $extra = [int][math]::Ceiling($tan * $b.Height) + 1
    }

    $bw.Write([uint32]$h)
    $bw.Write([uint32]$ascent)
    $bw.Write([uint32]$chars.Count)
    $glyphs = @()
    foreach ($c in $chars) {
        $adv = [int][math]::Round($gs.MeasureString($c, $font, 10000, $fmt).Width * $sx)
        if ($adv -lt 1) { $adv = 1 }
        $w = $adv + 2 * $PAD + $extra
        $bmp = New-Object System.Drawing.Bitmap($w, $h, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.Clear([System.Drawing.Color]::Black)
        $g.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAlias
        if ($slot.Digit) {
            $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
            $g.Transform = New-Object System.Drawing.Drawing2D.Matrix([single]$sx, [single]0, [single](-$tan), [single]1, [single]($PAD + $tan * ($base - $dy)), [single]$dy)
            $gp = New-Object System.Drawing.Drawing2D.GraphicsPath
            $gp.AddString($c, $fam, [int]$style, [single]$font.Size, (New-Object System.Drawing.PointF 0, 0), $fmt)
            $g.FillPath([System.Drawing.Brushes]::White, $gp); $gp.Dispose()
        } else {
            $g.DrawString($c, $font, [System.Drawing.Brushes]::White, [single]$PAD, [single]0, $fmt)
        }
        $g.Dispose()
        $rect = New-Object System.Drawing.Rectangle(0, 0, $w, $h)
        $data = $bmp.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::ReadOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $raw = New-Object byte[] ($data.Stride * $h)
        [System.Runtime.InteropServices.Marshal]::Copy($data.Scan0, $raw, 0, $raw.Length)
        $bmp.UnlockBits($data)
        $alpha = New-Object byte[] ($w * $h)
        for ($y = 0; $y -lt $h; $y++) {
            $row = $y * $data.Stride
            for ($x = 0; $x -lt $w; $x++) { $alpha[$y * $w + $x] = $raw[$row + $x * 4 + 1] }  # green channel
        }
        $bmp.Dispose()
        $glyphs += , @($adv, $w, $alpha)
    }
    foreach ($gl in $glyphs) { $bw.Write([uint16]$gl[0]); $bw.Write([uint16]$gl[1]) }
    foreach ($gl in $glyphs) { $bw.Write([byte[]]$gl[2]) }
    "  {0,-28} {1,3}px  height {2}  ascent {3}  digit advance {4}" -f (Split-Path -Leaf $path), $px, $h, $ascent, $glyphs[16][0]
    $font.Dispose(); $pfc.Dispose()
}
$gs.Dispose(); $scratch.Dispose()
$bw.Flush()
$dir = Split-Path -Parent $OutFile
if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Force $dir | Out-Null }
[System.IO.File]::WriteAllBytes($OutFile, $ms.ToArray())
"fonts.bin: $($ms.Length) bytes from $FontDir"
