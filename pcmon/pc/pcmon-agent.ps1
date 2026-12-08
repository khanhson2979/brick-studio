# Brick Studio agent: reads this PC's stats and pushes them to the TrimUI Brick over the USB cable.
#
# Safety model:
#   - No admin rights, nothing installed, no service, no firewall change.
#   - Data flows one way (PC -> Brick) through "adb forward", which listens on 127.0.0.1 only.
#   - The Brick app only parses numbers/short strings; it cannot ask the PC for anything.
#   - What is sent: hardware readings (CPU, GPU, memory, drives, network speed, fans, pump), the computer name
#     and the clock - and, only for what is switched on in Settings, the title of what is playing, Claude usage
#     percentages and the values picked for the custom block.
param(
    [int]$Port = 47800,
    [int]$IntervalMs = 1000,
    [string]$Adb,
    [string]$Serial,
    [switch]$AutoLaunch,     # open the app on the Brick when it is sitting in the NextUI menu
    [ValidateSet('', 'plank', 'midnight', 'synthwave', 'amber', 'matrix', 'crimson', 'arctic', 'mono', 'crt')]
    [string]$Theme = '',     # pick the color theme from the PC (otherwise: A / X / Y buttons on the Brick)
    [int]$Page = -1,         # 0 = system page, 1 = cooling + Claude page (otherwise: d-pad / L1 / R1)
    [switch]$ClaudeUsage,    # opt in: read Claude subscription usage (uses the Claude Code sign-in token, see Get-Claude)
    [switch]$NoMedia,        # do not read the Windows media session (title / artist of what is playing)
    [switch]$ReduceMotion,   # tone down theme effect layers (scanlines etc.) on the Brick
    [string]$Led = '',       # RRGGBB: colour for the Brick's LEDs while the display is open ('' = leave them to NextUI)
    [ValidateRange(1, 7)][int]$LedFx = 4,              # the LED driver's effect: 1 linear, 2 breath, 3 sniff, 4 static, 5-7 blink
    [ValidateRange(200, 10000)][int]$LedMs = 1000,     # length of one effect cycle, ms
    [ValidateRange(-1, 100)][int]$LedBright = -1,      # LED brightness in percent (-1 = leave it as the Brick has it)
    [string]$SensorFile,     # BrickStudio.exe writes CPU temp / fans / pump here (it reads them with admin rights)
    [string]$CommandFile,    # Brick Studio writes "show screen N" here; forwarded for a few seconds, one fixed token only
    [string]$FrameFile,      # the latest frame is mirrored here so Brick Studio can preview with live values
    [int]$ParentPid = 0,     # exit when this process is gone (set by BrickStudio.exe so no agent is left behind)
    [int]$DryRun = 0         # print N frames to the console and exit (no adb, nothing sent)
)
$ErrorActionPreference = 'Stop'
$PakDir = '/mnt/SDCARD/Tools/tg5040/BrickStudio.pak'
$OldPakDir = '/mnt/SDCARD/Tools/tg5040/PCMonitor.pak'      # name before the rename: moved once per connection, never copied
$inv = [cultureinfo]::InvariantCulture

function Write-Log($m) {
    $line = "[{0:yyyy-MM-dd HH:mm:ss}] {1}" -f (Get-Date), $m
    Write-Host $line
}
function F($v, $d = 1) { ([double]$v).ToString("F$d", $inv) }
function Tok($s) { (($s -replace '[^\x20-\x7E]', '') -replace '\s+', '_').Trim('_') }

# ---- locate adb ----
if (-not $Adb -and -not $DryRun) {
    $local = Join-Path $PSScriptRoot '..\..\tools\platform-tools\adb.exe'
    if (Test-Path $local) { $Adb = (Resolve-Path $local).Path }
    else {
        $c = Get-Command adb -ErrorAction SilentlyContinue
        if (-not $c) { throw 'adb.exe not found. Pass -Adb <path to adb.exe>.' }
        $Adb = $c.Source
    }
}

function Invoke-Adb {
    # returns stdout text, $null on failure
    $psi = New-Object Diagnostics.ProcessStartInfo
    $psi.FileName = $Adb
    $psi.Arguments = ($args -join ' ')
    $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true
    $p = [Diagnostics.Process]::Start($psi)
    $out = $p.StandardOutput.ReadToEnd(); $null = $p.StandardError.ReadToEnd()
    if (-not $p.WaitForExit(15000)) { try { $p.Kill() } catch {}; return $null }
    if ($p.ExitCode -ne 0) { return $null }
    return $out
}

# adb's background server on Windows can miss a device that is plugged in again: Windows lists its USB interface,
# "adb devices" stays empty until the server is restarted. This says whether Windows has such an interface now
# (any adb device: USB class FF, subclass 42, protocol 01), so the server is only restarted when there is one.
function Test-AdbUsbPresent {
    try {
        foreach ($d in Get-CimInstance Win32_PnPEntity -Filter "PNPDeviceID LIKE 'USB\\VID[_]%' AND ConfigManagerErrorCode = 0" -Property CompatibleID -ErrorAction Stop) {
            if ($d.CompatibleID -contains 'USB\Class_FF&SubClass_42&Prot_01') { return $true }
        }
    } catch { }
    return $false
}

function Find-Brick {
    $list = Invoke-Adb devices
    if (-not $list) { return $null }
    foreach ($line in ($list -split "`n")) {
        if ($line -match '^(\S+)\s+device\s*$') {
            $s = $Matches[1]
            if ($Serial -and $s -ne $Serial) { continue }
            $r = Invoke-Adb -s $s shell "test -d $PakDir && echo yes"
            if ($r -and $r.Trim() -eq 'yes') { return $s }
        }
    }
    return $null
}

# ---- metric sources ----
$cpuInfo = Get-CimInstance Win32_Processor | Select-Object -First 1
$cpuName = Tok (($cpuInfo.Name -replace '\((R|TM)\)', '') -replace '\s+CPU\s+@.*$', '')
$threads = [Environment]::ProcessorCount
$maxMHz = [double]$cpuInfo.MaxClockSpeed
$hostName = Tok $env:COMPUTERNAME

function New-Counter($cat, $name, $inst) {
    try {
        $c = New-Object Diagnostics.PerformanceCounter($cat, $name, $inst, $true)
        $null = $c.NextValue(); return $c
    } catch { return $null }
}
$cCpu = New-Counter 'Processor Information' '% Processor Utility' '_Total'     # matches Task Manager
if (-not $cCpu) { $cCpu = New-Counter 'Processor' '% Processor Time' '_Total' }
$cPerf = New-Counter 'Processor Information' '% Processor Performance' '_Total'

$smi = Get-Command nvidia-smi -ErrorAction SilentlyContinue
if ($smi) { $smi = $smi.Source }

function Get-Gpu {
    if (-not $smi) { return '' }
    try {
        $o = & $smi '--query-gpu=name,utilization.gpu,temperature.gpu,power.draw,memory.used,memory.total,fan.speed' '--format=csv,noheader,nounits' 2>$null |
            Select-Object -First 1
        $p = $o -split '\s*,\s*'
        if ($p.Count -lt 7) { return '' }
        $name = Tok ($p[0] -replace '^NVIDIA\s+', '' -replace '^GeForce\s+', '')
        $s = " gpun=$name gpu=$(F $p[1] 0) gput=$(F $p[2] 0) vramu=$(F ([double]$p[4] / 1024)) vramt=$(F ([double]$p[5] / 1024))"
        $w = 0.0
        if ([double]::TryParse($p[3], [Globalization.NumberStyles]::Float, $inv, [ref]$w)) { $s += " gpuw=$(F $w 0)" }
        if ([double]::TryParse($p[6], [Globalization.NumberStyles]::Float, $inv, [ref]$w)) { $s += " gpufan=$(F $w 0)" }
        return $s
    } catch { return '' }
}

# ---- Aquacomputer D5 Next (USB HID 0C70:F00E), read-only ----
# The pump broadcasts a sensor report (id 1) about once a second. We only listen: the handle is opened
# for reading and nothing is ever written, so pump settings cannot be changed from here.
# Offsets follow the Linux kernel driver (aquacomputer_d5next) and liquidctl; values are big-endian.
Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

public sealed class D5NextReader {
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);

    public volatile int PumpRpm = -1, FanRpm = -1;
    public double CoolantC = -1;
    public DateTime LastUpdate = DateTime.MinValue;
    Thread thread;
    readonly string[] paths;

    public D5NextReader(string[] devicePaths) { paths = devicePaths; }

    public void Start() {
        thread = new Thread(Run) { IsBackground = true };
        thread.Start();
    }

    static int Be16(byte[] b, int o) { return (b[o] << 8) | b[o + 1]; }

    void Run() {
        while (true) {
            foreach (string p in paths) {
                try {
                    // GENERIC_READ only, shared with other software (e.g. aquasuite), overlapped I/O
                    SafeFileHandle h = CreateFile(p, 0x80000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
                    if (h.IsInvalid) continue;
                    using (FileStream fs = new FileStream(h, FileAccess.Read, 1024, true)) {
                        byte[] buf = new byte[1024];
                        while (true) {
                            IAsyncResult ar = fs.BeginRead(buf, 0, buf.Length, null, null);
                            if (!ar.AsyncWaitHandle.WaitOne(5000)) break;      // silent interface: try the next one
                            int n = fs.EndRead(ar);
                            if (n < 0x76 || buf[0] != 0x01) continue;
                            int pump = Be16(buf, 0x6C + 8), fan = Be16(buf, 0x5F + 8), t = Be16(buf, 0x57);
                            PumpRpm = pump;
                            FanRpm = fan;
                            CoolantC = t == 0x7FFF ? -1 : t / 100.0;
                            LastUpdate = DateTime.UtcNow;
                        }
                    }
                } catch { }
            }
            Thread.Sleep(5000);
        }
    }
}
'@

$script:d5 = $null; $script:d5Tick = 0
function Get-D5Next {
    if (-not $script:d5 -and $script:d5Tick-- -le 0) {
        $script:d5Tick = 30
        try {
            $paths = @(Get-PnpDevice -PresentOnly -Class HIDClass -ErrorAction Stop |
                Where-Object { $_.InstanceId -match '^HID\\VID_0C70&PID_F00E' } |
                ForEach-Object { '\\?\' + ($_.InstanceId.ToLower() -replace '\\', '#') + '#{4d1e55b2-f16f-11cf-88cb-001111000030}' })
            if ($paths.Count -gt 0) {
                $script:d5 = New-Object D5NextReader (, [string[]]$paths)
                $script:d5.Start()
                Write-Log "D5 Next found ($($paths.Count) HID interface(s)), listening read-only."
            }
        } catch { }
    }
    $d = $script:d5
    if (-not $d -or ([DateTime]::UtcNow - $d.LastUpdate).TotalSeconds -gt 10) { return '' }
    $s = " pump=$($d.PumpRpm)"
    if ($d.CoolantC -ge 0) { $s += " wtemp=$(F $d.CoolantC)" }
    if ($d.FanRpm -gt 0) { $s += " fan=D5_fan:$($d.FanRpm)" }
    return $s
}

# ---- LibreHardwareMonitor (optional): motherboard fans + CPU temperature ----
# Windows gives no fan speeds to a normal user. If LibreHardwareMonitor is running (the user starts it,
# as admin), it publishes its sensors over WMI and we just read them. Nothing is installed from here.
$script:lhmStr = ''; $script:lhmTick = 0; $script:lhmOk = $true; $script:lhmRetry = 0
function Get-Lhm([bool]$havePump) {
    if (-not $script:lhmOk) {
        if ($script:lhmRetry-- -gt 0) { return '' }
        $script:lhmOk = $true
    }
    if ($script:lhmTick-- -gt 0) { return $script:lhmStr }
    $script:lhmTick = 1
    try {
        $sens = @(Get-CimInstance -Namespace root\LibreHardwareMonitor -ClassName Sensor -ErrorAction Stop)
    } catch { $script:lhmOk = $false; $script:lhmRetry = 30; $script:lhmStr = ''; return '' }
    $s = ''
    $cpuT = $sens | Where-Object { $_.SensorType -eq 'Temperature' -and $_.Identifier -match 'cpu' -and $_.Name -match 'Package|Tctl|Tdie|Core Max|Core Average' } |
        Sort-Object { $_.Name -notmatch 'Package|Tctl' } | Select-Object -First 1
    if ($cpuT) { $s += " cput=$(F $cpuT.Value 0)" }
    if (-not $havePump) {
        $pump = $sens | Where-Object { $_.SensorType -eq 'Fan' -and $_.Name -match 'pump' -and $_.Value -gt 0 } | Select-Object -First 1
        if ($pump) { $s += " pump=$(F $pump.Value 0)" }
        $water = $sens | Where-Object { $_.SensorType -eq 'Temperature' -and $_.Name -match 'coolant|water|liquid' -and $_.Value -gt 0 } | Select-Object -First 1
        if ($water) { $s += " wtemp=$(F $water.Value)" }
    }
    $flow = $sens | Where-Object { $_.SensorType -eq 'Flow' -and $_.Value -gt 0 } | Select-Object -First 1
    if ($flow) { $s += " flow=$(F $flow.Value 0)" }
    $fans = $sens | Where-Object { $_.SensorType -eq 'Fan' -and $_.Value -gt 0 -and $_.Name -notmatch 'pump' -and $_.Identifier -notmatch 'gpu' } |
        Sort-Object Identifier | Select-Object -First 6
    foreach ($f in $fans) {
        $n = Tok ($f.Name -replace ':', ''); if ($n.Length -gt 19) { $n = $n.Substring(0, 19) }
        $s += " fan=${n}:$(F $f.Value 0)"
    }
    $script:lhmStr = $s; return $s
}

# ---- Claude subscription usage (opt in with -ClaudeUsage) ----
# Reads the access token Claude Code keeps in ~/.claude/.credentials.json and asks Anthropic's own usage
# endpoint. Redirects are not followed, so the token cannot be carried to any other address.
#   - The token is only read. It is never refreshed, written, logged or printed.
#   - It is sent to https://api.anthropic.com only, nowhere else.
#   - One request every 3 minutes at most, with back-off when Anthropic says to slow down.
$script:cl = @{ Next = [DateTime]::MinValue; Fail = 0; Plan = ''; Note = ''; Limits = @() }
function Update-Claude {
    $file = Join-Path $env:USERPROFILE '.claude\.credentials.json'
    if (-not (Test-Path -LiteralPath $file)) { $script:cl.Note = 'No Claude Code sign-in on this PC'; $script:cl.Next = [DateTime]::UtcNow.AddMinutes(1); return }
    try {
        $o = (Get-Content -LiteralPath $file -Raw | ConvertFrom-Json).claudeAiOauth
        $token = [string]$o.accessToken
        if (-not $token) { $script:cl.Note = 'No Claude Code sign-in on this PC'; $script:cl.Next = [DateTime]::UtcNow.AddMinutes(1); return }
        $nowMs = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
        if ($o.expiresAt -and ([double]$o.expiresAt - 60000) -lt $nowMs) {
            $script:cl.Note = 'Token expired - open Claude Code'; $script:cl.Next = [DateTime]::UtcNow.AddMinutes(1); return
        }
        $plan = [string]$o.subscriptionType
        if ([string]$o.rateLimitTier -match 'max_(\d+x)') { $plan = "Max $($Matches[1])" }
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        $r = Invoke-RestMethod -Uri 'https://api.anthropic.com/api/oauth/usage' -Method Get -TimeoutSec 15 -MaximumRedirection 0 -UserAgent 'pcmon-agent' `
            -Headers @{ Authorization = "Bearer $token"; 'anthropic-beta' = 'oauth-2025-04-20' }
        $token = $null
        $lim = @()
        if ($r.limits) {
            foreach ($l in $r.limits) {
                $name = switch ([string]$l.kind) { 'session' { '5-hour' } 'weekly_all' { 'Weekly' } 'weekly_scoped' { "Wk $($l.scope.model.display_name)" } default { [string]$l.kind } }
                $lim += @{ Name = $name; Used = [double]$l.percent; Reset = $l.resets_at }
            }
        } else {
            if ($r.five_hour) { $lim += @{ Name = '5-hour'; Used = [double]$r.five_hour.utilization; Reset = $r.five_hour.resets_at } }
            if ($r.seven_day) { $lim += @{ Name = 'Weekly'; Used = [double]$r.seven_day.utilization; Reset = $r.seven_day.resets_at } }
        }
        if ($lim.Count -eq 0) { throw 'unrecognized reply' }
        $script:cl.Limits = $lim; $script:cl.Plan = $plan; $script:cl.Note = ''; $script:cl.Fail = 0
        $script:cl.Next = [DateTime]::UtcNow.AddMinutes(3)
    } catch {
        $code = 0; try { $code = [int]$_.Exception.Response.StatusCode } catch { }
        $script:cl.Fail++
        $wait = [math]::Min(15, [math]::Pow(2, $script:cl.Fail - 1))
        if ($code -eq 401) { $wait = 30; $script:cl.Note = 'Sign-in refused - open Claude Code' }
        elseif ($code -eq 429 -or $code -eq 503) { $wait = [math]::Max($wait, 5); $script:cl.Note = 'Usage check rate-limited' }
        else { $script:cl.Note = 'Usage check failed' }
        $script:cl.Next = [DateTime]::UtcNow.AddMinutes($wait)
    }
}
function Get-Claude {
    if (-not $ClaudeUsage) { return ' cnote=' + (Tok 'Off - turn on in Settings') }
    if ([DateTime]::UtcNow -ge $script:cl.Next) { Update-Claude }
    $s = ''
    if ($script:cl.Plan) { $s += ' cplan=' + (Tok $script:cl.Plan) }
    foreach ($l in $script:cl.Limits) {
        $min = -1; $used = $l.Used
        if ($l.Reset) {
            try {
                $t = if ($l.Reset -is [DateTime]) { $l.Reset.ToUniversalTime() } else { [DateTimeOffset]::Parse([string]$l.Reset, $inv).UtcDateTime }
                $min = [int]($t - [DateTime]::UtcNow).TotalMinutes
                if ($min -lt 0) { $min = -1; $used = 0 }      # window already rolled over
            } catch { }
        }
        $n = Tok ($l.Name -replace ':', ''); if ($n.Length -gt 19) { $n = $n.Substring(0, 19) }
        $s += " meter=${n}:$(F $used 0):$min"
    }
    if ($script:cl.Note) { $s += ' cnote=' + (Tok $script:cl.Note) }
    return $s
}

# order must match themes[] in device/pcmon.c
$themeIdx = @('plank', 'midnight', 'synthwave', 'amber', 'matrix', 'crimson', 'arctic', 'mono', 'crt').IndexOf($Theme)
$fixed = ''
if ($themeIdx -ge 0) { $fixed += " theme=$themeIdx" }
if ($Page -ge 0) { $fixed += " page=$Page" }
$fixed += ' rmotion=' + [int][bool]$ReduceMotion
if ($Led -match '^[0-9A-Fa-f]{6}$') {
    $fixed += ' led=' + $Led.ToUpper()
    if ($LedFx -ne 4) { $fixed += " ledfx=$LedFx ledms=$LedMs" }
    if ($LedBright -ge 0) { $fixed += " ledb=$LedBright" }
}

$script:netPrev = @{}; $script:netTime = [DateTime]::UtcNow
function Get-Net {
    # busiest physical-ish interface (avoids double counting virtual switches)
    $now = [DateTime]::UtcNow
    $dt = ($now - $script:netTime).TotalSeconds; if ($dt -le 0) { $dt = 1 }
    $best = @(0.0, 0.0); $cur = @{}
    foreach ($n in [Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces()) {
        if ($n.OperationalStatus -ne 'Up' -or $n.NetworkInterfaceType -in 'Loopback', 'Tunnel') { continue }
        try { $s = $n.GetIPStatistics() } catch { continue }
        $cur[$n.Id] = @($s.BytesReceived, $s.BytesSent)
        if ($script:netPrev.ContainsKey($n.Id)) {
            $rx = ($s.BytesReceived - $script:netPrev[$n.Id][0]) / $dt
            $tx = ($s.BytesSent - $script:netPrev[$n.Id][1]) / $dt
            if ($rx -ge 0 -and $tx -ge 0 -and ($rx + $tx) -gt ($best[0] + $best[1])) { $best = @($rx, $tx) }
        }
    }
    $script:netPrev = $cur; $script:netTime = $now
    return " dn=$(F $best[0] 0) up=$(F $best[1] 0)"
}

# ---- what is playing on the PC (Windows media session: Spotify, browsers, players) ----
# Read-only: asks Windows which app holds the media session and for its title / artist / position.
# Nothing is controlled and no audio is captured. Missing API (old Windows) => the keys are simply not sent.
$script:media = @{ Ok = $true; Mgr = $null; AsTask = $null; Str = ''; Tick = 0; Retry = 0 }
function Await-Rt($op, [Type]$type) {
    $task = $script:media.AsTask.MakeGenericMethod($type).Invoke($null, @($op))
    if (-not $task.Wait(1500)) { throw 'timeout' }
    return $task.Result
}
function Fold([string]$s) {
    # the Brick font is ASCII: strip accents (Vietnamese included) instead of dropping the letters
    if (-not $s) { return '' }
    $s = $s.Replace([string][char]0x111, 'd').Replace([string][char]0x110, 'D')
    $sb = New-Object Text.StringBuilder
    foreach ($ch in $s.Normalize([Text.NormalizationForm]::FormD).ToCharArray()) {
        if ([Globalization.CharUnicodeInfo]::GetUnicodeCategory($ch) -ne [Globalization.UnicodeCategory]::NonSpacingMark) { [void]$sb.Append($ch) }
    }
    return $sb.ToString()
}
function Get-Media {
    if ($NoMedia) { return '' }
    if (-not $script:media.Ok) {
        if ($script:media.Retry-- -gt 0) { return '' }
        $script:media.Ok = $true
    }
    try {
        if (-not $script:media.Mgr) {
            Add-Type -AssemblyName System.Runtime.WindowsRuntime
            $script:media.AsTask = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
                $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' } | Select-Object -First 1
            $mt = [Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager, Windows.Media.Control, ContentType = WindowsRuntime]
            $script:media.Mgr = Await-Rt ($mt::RequestAsync()) $mt
        }
        $s = $script:media.Mgr.GetCurrentSession()
        if (-not $s) { return '' }
        $pt = [Windows.Media.Control.GlobalSystemMediaTransportControlsSessionMediaProperties, Windows.Media.Control, ContentType = WindowsRuntime]
        $p = Await-Rt ($s.TryGetMediaPropertiesAsync()) $pt
        $title = Tok (Fold $p.Title); if (-not $title) { return '' }
        if ($title.Length -gt 60) { $title = $title.Substring(0, 57).TrimEnd('_') + '...' }
        $artist = Tok (Fold $p.Artist); if ($artist.Length -gt 44) { $artist = $artist.Substring(0, 44) }
        $app = [string]$s.SourceAppUserModelId
        $app = ($app -replace '!.*$', '' -replace '\.exe$', '' -replace '^.*[\\.]', '' -replace '_.*$', '')
        $app = Tok $app; if ($app.Length -gt 20) { $app = $app.Substring(0, 20) }
        $play = [int]([string]$s.GetPlaybackInfo().PlaybackStatus -eq 'Playing')
        $tl = $s.GetTimelineProperties()
        $dur = ($tl.EndTime - $tl.StartTime).TotalSeconds; $pos = ($tl.Position - $tl.StartTime).TotalSeconds
        if ($play -and $dur -gt 0) { $pos += ([DateTimeOffset]::Now - $tl.LastUpdatedTime).TotalSeconds }
        if ($pos -lt 0) { $pos = 0 }; if ($dur -gt 0 -and $pos -gt $dur) { $pos = $dur }
        $r = " mt=$title"
        if ($artist) { $r += " ma=$artist" }
        if ($app) { $r += " mapp=$app" }
        if ($dur -gt 0) { $r += " mpos=$(F $pos 0) mdur=$(F $dur 0)" }
        return $r + " mplay=$play"
    } catch {
        $script:media.Ok = $false; $script:media.Retry = 30; $script:media.Mgr = $null
        return ''
    }
}

$script:diskStr = ''; $script:diskTick = 0
function Get-Disks {
    if ($script:diskTick-- -gt 0) { return $script:diskStr }
    $script:diskTick = 15
    $s = ''
    foreach ($d in [IO.DriveInfo]::GetDrives()) {
        if ($d.DriveType -ne 'Fixed' -or -not $d.IsReady) { continue }
        $t = $d.TotalSize / 1GB; $u = ($d.TotalSize - $d.TotalFreeSpace) / 1GB
        $s += ' disk=' + $d.Name.Substring(0, 1) + ':' + (F $u) + ':' + (F $t)
    }
    $script:diskStr = $s; return $s
}

function Get-Frame {
    $os = Get-CimInstance Win32_OperatingSystem
    $ramT = $os.TotalVisibleMemorySize / 1MB; $ramU = $ramT - $os.FreePhysicalMemory / 1MB
    $cpu = 0.0; if ($cCpu) { $cpu = [math]::Min(100, [math]::Max(0, $cCpu.NextValue())) }
    $ghz = 0.0; if ($cPerf -and $maxMHz -gt 0) { $ghz = $cPerf.NextValue() / 100 * $maxMHz / 1000 }
    $upt = [int]((Get-Date) - $os.LastBootUpTime).TotalSeconds
    return "pcmon1 host=$hostName time=$((Get-Date).ToString('HH:mm:ss')) cpun=$cpuName thr=$threads" +
        " cpu=$(F $cpu) cpuf=$(F $ghz 2) ramu=$(F $ramU) ramt=$(F $ramT) upt=$upt" + (Get-Gpu) + (Get-Net) + (Get-Disks) +
        (Get-Sensors) + (Get-Claude) + (Get-Media) + (Get-BrickRequest) + $fixed
}

# A request from Brick Studio for the display itself: go=<number>:<screen>, "show this screen now" (a double-click
# on a screen in the editor). Sent only while the file is fresh, and only if it is exactly that one token.
function Get-BrickRequest {
    if (-not $CommandFile) { return '' }
    try {
        $fi = Get-Item -LiteralPath $CommandFile -ErrorAction Stop
        if (((Get-Date) - $fi.LastWriteTime).TotalSeconds -lt 5) {
            $t = ([IO.File]::ReadAllText($CommandFile)).Trim()
            if ($t -cmatch '^go=[0-9]{1,9}:[0-7]$') { return ' ' + $t }
        }
    } catch { }
    return ''
}

# Sensor readings: from BrickStudio.exe when it is running (fresh file), otherwise our own fallbacks.
function Get-Sensors {
    if ($SensorFile) {
        try {
            $fi = Get-Item -LiteralPath $SensorFile -ErrorAction Stop
            if (((Get-Date) - $fi.LastWriteTime).TotalSeconds -lt 6) {
                $t = ([IO.File]::ReadAllText($SensorFile)).Trim()
                # accept only the tokens we expect, nothing else gets forwarded
                $ok = @($t -split '\s+' | Where-Object { $_ -cmatch '^(cput|pump|wtemp|flow|cpuw|sysw)=[0-9.]+$' -or $_ -cmatch '^fan=[\x21-\x7E]{1,19}:[0-9.]+$' -or
                    $_ -cmatch '^x[tsun]=[\x21-\x7E]{1,44}$' -or $_ -cmatch '^xv=-?[0-9.]+$' -or $_ -cmatch '^x[db]=[0-2]$' -or $_ -cmatch '^xr=[\x21-\x7E]{1,19}:[\x21-\x7E]{1,23}$' })   # x* = the custom block
                if ($ok.Count -gt 0) { return ' ' + ($ok -join ' ') }
                return ''
            }
        } catch { }
    }
    $d5s = Get-D5Next
    return $d5s + (Get-Lhm ([bool]$d5s))
}

if ($DryRun) {
    for ($i = 0; $i -lt $DryRun; $i++) { Start-Sleep -Milliseconds $IntervalMs; Get-Frame }
    return
}

# ---- main loop ----
Write-Log "Brick Studio agent. adb: $Adb"
Write-Log 'Ctrl+C to stop.'
$warned = ''; $launchedFor = ''; $migratedFor = ''
# Brick Studio signals this when it has a request for the display, so the next line goes out at once
$nudge = $null
try { $nudge = New-Object Threading.EventWaitHandle($false, [Threading.EventResetMode]::AutoReset, 'BrickStudio.AgentNudge') } catch { }
function Test-Parent {
    if ($ParentPid -gt 0 -and -not (Get-Process -Id $ParentPid -ErrorAction SilentlyContinue)) { Write-Log 'Brick Studio closed, agent exiting.'; exit 0 }
}
$noDevSince = $null; $lastAdbRestart = [DateTime]::MinValue; $adbRestarts = 0
while ($true) {
    Test-Parent
    $dev = Find-Brick
    if (-not $dev) {
        if ($warned -ne 'nodev') { Write-Log 'Waiting for the Brick (USB cable, display app installed)...'; $warned = 'nodev' }
        $launchedFor = ''; $migratedFor = ''      # cable unplugged: the next connection may auto-open again
        # Plugged in again but adb does not list it: restart adb's server. Only when adb lists nothing at all (no
        # other phone or tool is using it) and Windows has an adb interface; three quick tries, then every 5 minutes.
        $now = [DateTime]::UtcNow
        if (-not $noDevSince) { $noDevSince = $now }
        $gap = if ($adbRestarts -lt 3) { 20 } else { 300 }
        if (($now - $noDevSince).TotalSeconds -ge 6 -and ($now - $lastAdbRestart).TotalSeconds -ge $gap) {
            $list = Invoke-Adb devices
            $listed = @(("" + $list) -split "`n" | Where-Object { $_ -match '^\S+\t\S+' }).Count
            if ($listed -eq 0 -and (Test-AdbUsbPresent)) {
                Write-Log 'Windows has a device on USB that adb does not list. Restarting the adb server.'
                $null = Invoke-Adb kill-server; $null = Invoke-Adb start-server
                $lastAdbRestart = [DateTime]::UtcNow; $adbRestarts++
                Start-Sleep -Seconds 2; continue
            }
        }
        Start-Sleep -Seconds 3; continue
    }
    $noDevSince = $null; $adbRestarts = 0
    if ($migratedFor -ne $dev) {
        $null = Invoke-Adb -s $dev shell "if [ -d $OldPakDir ] && [ ! -d $PakDir ]; then killall pcmon.elf 2>/dev/null; sleep 1; mv $OldPakDir $PakDir; sync; fi"
        $migratedFor = $dev
    }
    # Auto-open only once per connection. After you leave the app with B it stays closed
    # until the Brick is re-plugged (or the agent restarts); open it by hand from Tools any time.
    if ($AutoLaunch -and $launchedFor -ne $dev) {
        $r = Invoke-Adb -s $dev shell "sh $PakDir/autolaunch.sh"
        if ($r) {
            $r = $r.Trim()
            if ($r -like 'launched*') { Write-Log 'Opened the display on the Brick.'; $launchedFor = $dev; Start-Sleep -Seconds 3 }
            elseif ($r -eq 'running') { $launchedFor = $dev }
        }
    }
    if ($null -eq (Invoke-Adb -s $dev forward "tcp:$Port" "tcp:$Port")) { Start-Sleep -Seconds 3; continue }

    $client = $null
    try {
        $client = New-Object Net.Sockets.TcpClient
        $client.NoDelay = $true
        $client.Connect([Net.IPAddress]::Loopback, $Port)
        $stream = $client.GetStream()
        $sent = 0
        while ($true) {
            $t0 = [DateTime]::UtcNow
            Test-Parent
            # adb accepts the local connection even if the app is not running, then closes it
            if ($client.Client.Poll(0, [Net.Sockets.SelectMode]::SelectRead) -and $client.Available -eq 0) { throw 'closed' }
            $frame = Get-Frame
            if ($FrameFile) { try { [IO.File]::WriteAllText($FrameFile, $frame) } catch { } }
            $bytes = [Text.Encoding]::ASCII.GetBytes($frame + "`n")
            $stream.Write($bytes, 0, $bytes.Length); $stream.Flush()
            if (++$sent -eq 3) { Write-Log "Connected to Brick ($dev). Sending stats every $IntervalMs ms."; $warned = '' }
            $left = $IntervalMs - ([DateTime]::UtcNow - $t0).TotalMilliseconds
            if ($left -gt 0) { if ($nudge) { [void]$nudge.WaitOne([int]$left) } else { Start-Sleep -Milliseconds $left } }
        }
    } catch {
        if ($warned -ne 'noapp') { Write-Log 'App is not open on the Brick (Tools > BrickStudio). Retrying...'; $warned = 'noapp' }
    } finally {
        if ($client) { $client.Close() }
    }
    Start-Sleep -Seconds 2
}
