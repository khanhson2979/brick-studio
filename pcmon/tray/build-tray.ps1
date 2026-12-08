# Builds pcmon\build\BrickStudio.exe with the C# compiler that ships with Windows (.NET Framework 4).
# No SDK needed. Sensor access and fan control come from LibreHardwareMonitorLib, taken from the
# LibreHardwareMonitor package installed with winget (winget install LibreHardwareMonitor.LibreHardwareMonitor).
# The icon artwork is drawn by the program itself (TrayApp.DrawIcon), so the build compiles once
# without an icon, lets it write the PNGs, packs them into an .ico, then compiles again with it.
param([string]$LhmDir)
$ErrorActionPreference = 'Stop'
$build = Join-Path $PSScriptRoot '..\build'
New-Item -ItemType Directory -Force $build | Out-Null
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "C# compiler not found: $csc" }
$src = @((Join-Path $PSScriptRoot 'BrickStudio.cs'), (Join-Path $PSScriptRoot 'Sensors.cs'))
$src += @(Get-ChildItem $PSScriptRoot -Filter '*.cs' | Where-Object { $_.Name -notin 'BrickStudio.cs', 'Sensors.cs' } | ForEach-Object { $_.FullName })
$exe = Join-Path $build 'BrickStudio.exe'
$ico = Join-Path $build 'BrickStudio.ico'

# ---- LibreHardwareMonitorLib and the libraries it loads at run time ----
if (-not $LhmDir) {
    $pk = Get-ChildItem "$env:LOCALAPPDATA\Microsoft\WinGet\Packages" -Directory -ErrorAction SilentlyContinue | Where-Object { $_.Name -like 'LibreHardwareMonitor*' } | Select-Object -First 1
    if ($pk) { $LhmDir = $pk.FullName }
}
if (-not $LhmDir -or -not (Test-Path (Join-Path $LhmDir 'LibreHardwareMonitorLib.dll'))) {
    throw 'LibreHardwareMonitorLib.dll not found. Install it with: winget install LibreHardwareMonitor.LibreHardwareMonitor  (or pass -LhmDir)'
}
$skip = 'Aga.Controls.dll', 'OxyPlot.dll', 'OxyPlot.WindowsForms.dll', 'Microsoft.Win32.TaskScheduler.dll'   # UI-only parts of the LHM app
Get-Process BrickStudio -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path -eq (Join-Path (Resolve-Path $build).Path 'BrickStudio.exe') } | Stop-Process -Force
Start-Sleep -Milliseconds 300
Get-ChildItem $LhmDir -Filter '*.dll' -File | Where-Object { $_.Name -notin $skip } | Copy-Item -Destination $build -Force

$refs = '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:System.Web.Extensions.dll', '/r:System.Management.dll',
        "/r:$(Join-Path $build 'LibreHardwareMonitorLib.dll')"
# Brick Studio is WPF (part of .NET Framework 4, compiled by the same csc.exe)
$wpf = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\WPF'
$refs += "/r:$wpf\PresentationFramework.dll", "/r:$wpf\PresentationCore.dll", "/r:$wpf\WindowsBase.dll", "/r:$wpf\WindowsFormsIntegration.dll", '/r:System.Xaml.dll'
# editor fonts (SIL OFL): Inter, Space Grotesk, IBM Plex Mono
New-Item -ItemType Directory -Force (Join-Path $build 'uifonts') | Out-Null
Copy-Item (Join-Path $PSScriptRoot 'uifonts\*') (Join-Path $build 'uifonts') -Force      # the fonts and their licence text

# Brick Studio previews with the production renderer built for this PC (same code as the Brick)
$zig = Get-ChildItem (Join-Path $PSScriptRoot '..\..\tools') -Filter zig.exe -Recurse -Depth 2 -ErrorAction SilentlyContinue | Select-Object -First 1
if ($zig) {
    & $zig.FullName cc -target x86_64-windows-gnu -O2 -std=c11 -o (Join-Path $build 'scenehost.exe') (Join-Path $PSScriptRoot '..\device\scenehost.c') 2>$null
    if ($LASTEXITCODE -ne 0) { throw 'scenehost build failed' }
}

function Invoke-Csc([string[]]$extra) {
    $out = & $csc /nologo /target:winexe /optimize+ /codepage:65001 /platform:anycpu "/out:$exe" @refs @extra @src
    if ($LASTEXITCODE -ne 0) { $out | ForEach-Object { Write-Host $_ }; throw 'compile failed' }
    $out | Where-Object { $_ -match 'warning' } | ForEach-Object { Write-Host $_ }
}
Invoke-Csc @()

# run on the installed .NET Framework 4.7.2+ (needed by LibreHardwareMonitorLib)
Set-Content -LiteralPath "$exe.config" -Encoding UTF8 -Value @'
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <startup>
    <supportedRuntime version="v4.0" sku=".NETFramework,Version=v4.7.2" />
  </startup>
</configuration>
'@

# icon: PNG-compressed entries (supported since Windows Vista)
$tmp = Join-Path $env:TEMP ("pcmon-icon-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force $tmp | Out-Null
$p = Start-Process -FilePath $exe -ArgumentList '--write-icon', "`"$tmp`"" -Wait -PassThru
if ($p.ExitCode -ne 0) { throw 'icon export failed' }
$sizes = 16, 32, 48, 256
$pngs = $sizes | ForEach-Object { , [IO.File]::ReadAllBytes((Join-Path $tmp "icon-$_.png")) }
$ms = New-Object IO.MemoryStream
$bw = New-Object IO.BinaryWriter($ms)
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]
    $bw.Write([byte]($s % 256)); $bw.Write([byte]($s % 256)); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$pngs[$i].Length); $bw.Write([uint32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($png in $pngs) { $bw.Write([byte[]]$png) }
$bw.Flush()
[IO.File]::WriteAllBytes($ico, $ms.ToArray())
Remove-Item $tmp -Recurse -Force

Invoke-Csc @("/win32icon:$ico")
"BrickStudio.exe: $((Get-Item $exe).Length) bytes  (+ $(@(Get-ChildItem $build -Filter '*.dll').Count) library DLLs)"
