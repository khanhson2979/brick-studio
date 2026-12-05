# Import an asset onto the Brick: pick -> (download if a URL) -> fit -> optimise -> push.
# Preprocessing happens here (GDI+); the Brick needs no image decoder.
#   -Type wallpaper : opaque full-screen, cover-fit 1024x768, RGB565 + ordered dither -> wallpaper.pbimg (PBI1)
#   -Type logo      : transparent, contain-fit, alpha preserved                        -> logo.pba       (PBA1)
#   -Type anim      : animated GIF -> frames + per-frame delay, alpha preserved         -> logo.pban      (PBAN)
# Only import assets you are entitled to use. Nothing is bundled in the repo; no source is scraped.
#
#   import-asset.ps1 -Source my.jpg
#   import-asset.ps1 -Source logo.png -Type logo
#   import-asset.ps1 -Source spin.gif -Type anim
#   import-asset.ps1 -Clear [-Type logo|anim]
param(
    [string]$Source,
    [ValidateSet('wallpaper', 'logo', 'anim')][string]$Type = 'wallpaper',
    [switch]$Clear,
    [string]$Adb = "$PSScriptRoot\..\..\tools\platform-tools\adb.exe",
    [string]$PakDir = '/mnt/SDCARD/Tools/tg5040/BrickStudio.pak',
    [switch]$NoLaunch
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$W = 1024; $H = 768; $LMAXW = 520; $LMAXH = 340
$file = switch ($Type) { 'logo' { 'logo.pba' } 'anim' { 'logo.pban' } default { 'wallpaper.pbimg' } }
if (-not (Test-Path $Adb)) { throw "adb not found: $Adb" }
function Relaunch { if (-not $NoLaunch) { & $Adb shell "sync; killall pcmon.elf 2>/dev/null; sleep 1; sh $PakDir/autolaunch.sh" | Out-Null } }
function Push-Local($local) {
    if ((& $Adb get-state 2>$null) -ne 'device') { throw 'Brick not connected over adb.' }
    # a static logo and an animated logo are mutually exclusive; clear the other
    if ($Type -eq 'logo') { & $Adb shell "rm -f $PakDir/logo.pban" | Out-Null }
    if ($Type -eq 'anim') { & $Adb shell "rm -f $PakDir/logo.pba" | Out-Null }
    & $Adb push $local "$PakDir/$file" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'push failed' }
    Relaunch
}

if ($Clear) {
    & $Adb shell "rm -f $PakDir/$file; sync" | Out-Null
    Relaunch; Write-Host "$Type removed." -ForegroundColor Green; return
}
if (-not $Source) { throw 'Pass -Source <file or https URL>, or -Clear.' }

$tmp = $null; $path = $Source
if ($Source -match '^https?://') {
    if ($Source -notmatch '^https://') { throw 'Only https URLs are fetched.' }
    $tmp = Join-Path $env:TEMP ("pcmon-asset-" + [guid]::NewGuid().ToString('N'))
    Write-Host "Downloading $Source ..."
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    Invoke-WebRequest -UseBasicParsing -Uri $Source -OutFile $tmp -MaximumRedirection 3
    $path = $tmp
}
if (-not (Test-Path -LiteralPath $path)) { throw "File not found: $path" }

if (-not ('Pbi' -as [type])) {
    Add-Type -TypeDefinition @'
public static class Pbi {
  static readonly int[] B = {0,8,2,10,12,4,14,6,3,11,1,9,15,7,13,5};
  static int C(int v){ return v<0?0:(v>255?255:v); }
  public static byte[] To565(byte[] s, int stride, int w, int h){      // ordered-dither RGB565
    byte[] o=new byte[w*h*2]; int oi=0;
    for(int y=0;y<h;y++){ int row=y*stride; for(int x=0;x<w;x++){ int i=row+x*4;
      int t=B[(y&3)*4+(x&3)]-8;
      int b=C(s[i]+(t>>1)),g=C(s[i+1]+(t>>2)),r=C(s[i+2]+(t>>1));
      int v=((r>>3)<<11)|((g>>2)<<5)|(b>>3); o[oi++]=(byte)(v&0xff); o[oi++]=(byte)(v>>8); } }
    return o; }
  public static byte[] To8888(byte[] s, int stride, int w, int h){     // BGRA -> 0xAARRGGBB LE
    byte[] o=new byte[w*h*4]; int oi=0;
    for(int y=0;y<h;y++){ int row=y*stride; for(int x=0;x<w;x++){ int i=row+x*4;
      o[oi++]=s[i]; o[oi++]=s[i+1]; o[oi++]=s[i+2]; o[oi++]=s[i+3]; } }
    return o; }
}
'@
}
function Pack-Bgra($bmp, $w, $h) {
    $rc = New-Object System.Drawing.Rectangle(0, 0, $w, $h)
    $d = $bmp.LockBits($rc, [System.Drawing.Imaging.ImageLockMode]::ReadOnly, $bmp.PixelFormat)
    $by = New-Object byte[] ($d.Stride * $h); [System.Runtime.InteropServices.Marshal]::Copy($d.Scan0, $by, 0, $by.Length)
    $st = $d.Stride; $bmp.UnlockBits($d)
    return , @($by, $st)
}
$outDir = Join-Path $PSScriptRoot '..\build'; New-Item -ItemType Directory -Force $outDir | Out-Null
$local = Join-Path $outDir $file

try {
    if ($Type -eq 'anim') {
        $img = [System.Drawing.Image]::FromFile($path)
        try {
            $fd = New-Object System.Drawing.Imaging.FrameDimension($img.FrameDimensionsList[0])
            $n = [Math]::Min(120, $img.GetFrameCount($fd))
            $delays = @(); try { $pv = $img.GetPropertyItem(0x5100).Value; for ($i = 0; $i -lt $n; $i++) { $delays += [BitConverter]::ToInt32($pv, $i * 4) } } catch { }
            $img.SelectActiveFrame($fd, 0)
            $scale = [Math]::Min($LMAXW / $img.Width, $LMAXH / $img.Height); if ($scale -gt 1) { $scale = 1 }
            $dw = [Math]::Max(1, [int]($img.Width * $scale)); $dh = [Math]::Max(1, [int]($img.Height * $scale))
            $ms = New-Object IO.MemoryStream; $bw = New-Object IO.BinaryWriter($ms)
            $bw.Write([Text.Encoding]::ASCII.GetBytes('PBAN')); $bw.Write([uint16]$dw); $bw.Write([uint16]$dh); $bw.Write([uint16]$n); $bw.Write([uint16]0)
            for ($i = 0; $i -lt $n; $i++) {
                $img.SelectActiveFrame($fd, $i)
                $fb = New-Object System.Drawing.Bitmap($dw, $dh, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
                $g = [System.Drawing.Graphics]::FromImage($fb); $g.InterpolationMode = 'HighQualityBicubic'; $g.Clear([System.Drawing.Color]::Transparent)
                $g.DrawImage($img, 0, 0, $dw, $dh); $g.Dispose()
                $pk = Pack-Bgra $fb $dw $dh; $fb.Dispose()
                $delayMs = if ($i -lt $delays.Count -and $delays[$i] -gt 0) { $delays[$i] * 10 } else { 80 }
                $bw.Write([uint16]([Math]::Min(65535, $delayMs)))
                $bw.Write([Pbi]::To8888($pk[0], $pk[1], $dw, $dh))
            }
            $bw.Flush(); [IO.File]::WriteAllBytes($local, $ms.ToArray())
            Push-Local $local
            "anim imported: $n frames, $dw x $dh, $([int]($ms.Length/1024)) KB. hide: token logo=0, remove: -Clear -Type anim"
        } finally { $img.Dispose() }
        return
    }

    # static wallpaper / logo
    $src = [System.Drawing.Image]::FromFile($path)
    try {
        if ($Type -eq 'logo') {
            $scale = [Math]::Min($LMAXW / $src.Width, $LMAXH / $src.Height); if ($scale -gt 1) { $scale = 1 }
            $w2 = [Math]::Max(1, [int]($src.Width * $scale)); $h2 = [Math]::Max(1, [int]($src.Height * $scale))
            $canvas = New-Object System.Drawing.Bitmap($w2, $h2, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
            $g = [System.Drawing.Graphics]::FromImage($canvas); $g.InterpolationMode = 'HighQualityBicubic'; $g.Clear([System.Drawing.Color]::Transparent)
            $g.DrawImage($src, 0, 0, $w2, $h2); $g.Dispose()
        } else {
            $w2 = $W; $h2 = $H
            $canvas = New-Object System.Drawing.Bitmap($W, $H, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
            $g = [System.Drawing.Graphics]::FromImage($canvas); $g.InterpolationMode = 'HighQualityBicubic'
            $scale = [Math]::Max($W / $src.Width, $H / $src.Height)
            $dw = [int][Math]::Ceiling($src.Width * $scale); $dh = [int][Math]::Ceiling($src.Height * $scale)
            $g.DrawImage($src, [int](($W - $dw) / 2), [int](($H - $dh) / 2), $dw, $dh); $g.Dispose()
        }
    } finally { $src.Dispose() }
    $pk = Pack-Bgra $canvas $w2 $h2; $canvas.Dispose()
    $ms = New-Object IO.MemoryStream; $bw = New-Object IO.BinaryWriter($ms)
    if ($Type -eq 'logo') { $bw.Write([Text.Encoding]::ASCII.GetBytes('PBA1')); $bw.Write([uint16]$w2); $bw.Write([uint16]$h2); $bw.Write([Pbi]::To8888($pk[0], $pk[1], $w2, $h2)) }
    else { $bw.Write([Text.Encoding]::ASCII.GetBytes('PBI1')); $bw.Write([uint16]$w2); $bw.Write([uint16]$h2); $bw.Write([Pbi]::To565($pk[0], $pk[1], $w2, $h2)) }
    $bw.Flush(); [IO.File]::WriteAllBytes($local, $ms.ToArray())
    Push-Local $local
    "$Type imported: $([int]($ms.Length/1024)) KB ($w2 x $h2). hide: token $(if($Type -eq 'logo'){'logo=0'}else{'wall=0'}), remove: -Clear"
} finally { if ($tmp) { Remove-Item $tmp -Force -ErrorAction SilentlyContinue } }
