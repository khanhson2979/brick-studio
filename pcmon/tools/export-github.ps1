# Makes the copy of the project that is safe to publish, and refuses to if anything private is found in it.
#
#   powershell -ExecutionPolicy Bypass -File pcmon\tools\export-github.ps1
#
# What it does
#   1. Copies every file of the project that .gitignore does not exclude to dist\BrickStudio-GitHub.
#      Only known kinds of file are let through (source, scripts, text, fonts): a picture or a program cannot be
#      checked for what it shows or contains, so one that turns up is reported instead of copied. The one
#      exception is docs\images, the README's pictures: they are copied and listed, and it is up to you to look
#      at each of them. A photo that still carries its camera data (EXIF) is refused.
#   2. Searches every copied file - and the setup package, if it has been built - for things that belong to the
#      PC it runs on: the Windows account and computer name, paths inside a user profile, e-mail addresses,
#      network addresses, hardware addresses, access keys, the address your own custom block asks (server, path,
#      request headers), and the names and serial numbers of the PC's own parts (processor, graphics card, board,
#      memory, drives).
#   3. Exits with an error, naming file and line, if it found anything. Publish only when it says "nothing found".
#
# More words of your own to search for (one per line, plain text, upper/lower case ignored) can be put in
#   %APPDATA%\BrickStudio\private-words.txt
# That file stays on your PC; it is not part of the project.
#
# What you have decided to publish (your public name, your website - one per line) goes in
#   %APPDATA%\BrickStudio\public-words.txt
# A private word that only turns up inside one of those is not reported: a website named after its owner would
# otherwise stop every export. Anywhere else the same word is still found.
param(
    [string]$Out,
    [string]$PrivateWords = (Join-Path $env:APPDATA 'BrickStudio\private-words.txt'),
    [string]$PublicWords = (Join-Path $env:APPDATA 'BrickStudio\public-words.txt'),
    [string]$CustomBlock = (Join-Path $env:APPDATA 'BrickStudio\custom-block.json'),
    [string]$Package,
    [switch]$ShowWords      # print the words that are searched for (they are private: for your own eyes)
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if (-not $Out) { $Out = Join-Path $root 'dist\BrickStudio-GitHub' }
if (-not $Package) { $Package = Join-Path $root 'dist\BrickStudio-Setup.zip' }

# ---- 1. which files are published: everything .gitignore lets through ------------------------------------------
# The forms used in this project's .gitignore: "dir/", "/dir/", "path/to/file", "*.ext". Anything else stops the
# export rather than being guessed at.
$rules = @()
foreach ($line in [IO.File]::ReadAllLines((Join-Path $root '.gitignore'))) {
    $p = $line.Trim()
    if ($p -eq '' -or $p.StartsWith('#')) { continue }
    if ($p -match '^[!]|\*\*|[\[\]?]') { throw ".gitignore: this script does not understand '$p'" }
    $anch = $p.StartsWith('/'); $dir = $p.EndsWith('/'); $core = $p.Trim('/')
    if ($core -match '^\*\.[A-Za-z0-9]+$') { $rules += , @('ext', $core.Substring(1).ToLower()) }
    elseif ($core.Contains('*')) { throw ".gitignore: this script does not understand '$p'" }
    elseif ($anch -or $core.Contains('/')) { $rules += , @($(if ($dir) { 'dir-at' } else { 'file-at' }), $core.ToLower()) }
    else { $rules += , @($(if ($dir) { 'dir-any' } else { 'name-any' }), $core.ToLower()) }
}
function Test-Ignored([string]$rel) {
    $r = $rel.Replace('\', '/').ToLower(); $parts = $r.Split('/')
    foreach ($rule in $rules) {
        $v = $rule[1]
        switch ($rule[0]) {
            'ext'      { if ($r.EndsWith($v)) { return $true } }
            'dir-at'   { if ($r.StartsWith($v + '/')) { return $true } }
            'file-at'  { if ($r -eq $v -or $r.StartsWith($v + '/')) { return $true } }
            'dir-any'  { for ($i = 0; $i -lt $parts.Length - 1; $i++) { if ($parts[$i] -eq $v) { return $true } } }
            'name-any' { if ($parts -contains $v) { return $true } }
        }
    }
    return $false
}
$text = '.md', '.txt', '.cs', '.c', '.h', '.inc', '.ps1', '.cmd', '.sh', '.json', '.gitignore', '.gitattributes', '.config', '.manifest', 'license'
$fonts = '.ttf', '.otf'
$pictures = '.png', '.jpg', '.jpeg'                 # only inside docs\images
$files = @(); $refused = @()
foreach ($f in Get-ChildItem -LiteralPath $root -Recurse -File -Force) {
    $rel = $f.FullName.Substring($root.Length + 1)
    if ($rel -match '^\.git\\' -or (Test-Ignored $rel)) { continue }
    $ext = $f.Extension.ToLower(); if ($ext -eq '') { $ext = $f.Name.ToLower() }
    if ($text -contains $ext -or $fonts -contains $ext -or ($pictures -contains $ext -and $rel -match '^docs\\images\\[^\\]+$')) { $files += $rel } else { $refused += $rel }
}
if ($refused.Count) {
    'Not a kind of file this script can check - move it, add it to .gitignore, or look at it and extend the list:'
    $refused | ForEach-Object { "  $_" }
    exit 2
}

if (Test-Path -LiteralPath $Out) {
    if (-not (Split-Path -Parent $Out).ToLower().StartsWith((Join-Path $root 'dist').ToLower())) { throw "refusing to clear a folder outside dist: $Out" }
    Remove-Item -LiteralPath $Out -Recurse -Force
}
foreach ($rel in $files) {
    $dst = Join-Path $Out $rel
    New-Item -ItemType Directory -Force (Split-Path -Parent $dst) | Out-Null
    Copy-Item -LiteralPath (Join-Path $root $rel) -Destination $dst
}

# ---- 2. what to look for ----------------------------------------------------------------------------------------
# Exact words (searched in every file, also inside fonts and programs, as plain text and as UTF-16).
$words = New-Object Collections.Generic.List[string]
function Add-Word([string]$w) { if ($w) { $w = $w.Trim(); if ($w.Length -ge 4 -and -not $words.Contains($w)) { $words.Add($w) } } }
Add-Word $env:USERNAME; Add-Word $env:COMPUTERNAME; Add-Word (Split-Path -Leaf $env:USERPROFILE)
if (Test-Path -LiteralPath $PrivateWords) { foreach ($w in [IO.File]::ReadAllLines($PrivateWords)) { if (-not $w.Trim().StartsWith('#')) { Add-Word $w } } }
# What the owner publishes on purpose. Every occurrence is blanked out before the private words are searched for.
$public = @()
if (Test-Path -LiteralPath $PublicWords) { $public = @([IO.File]::ReadAllLines($PublicWords) | ForEach-Object { $_.Trim() } | Where-Object { $_.Length -ge 6 -and -not $_.StartsWith('#') }) }
function Hide-Public([string]$s) { foreach ($p in $public) { $s = [regex]::Replace($s, [regex]::Escape($p), ('#' * $p.Length), 'IgnoreCase') }; return $s }
# Softer words: ordinary words and product names that are private only here - the parts of this PC, the path of
# your custom block's address. They are searched in the project's own files only: a hardware library names every
# part there is, and a big program contains every ordinary word somewhere.
$parts = New-Object Collections.Generic.List[string]
function Add-Part([string]$w) {
    if (-not $w) { return }
    $w = ($w -replace '\s+', ' ').Trim()
    if ($w.Length -lt 5 -or $w -match '^(0+|[ .x-]+|default string|to be filled.*|system serial number|system product name|none|unknown|not specified|not available|n/a|microsoft basic.*)$') { return }
    if (-not $parts.Contains($w)) { $parts.Add($w) }
}
if (Test-Path -LiteralPath $CustomBlock) {
    # your own custom block: the server it asks. Only its name is taken; the file is not printed. (What the block
    # is called is not taken - a title like ENERGY would match the examples. Put a private title in private-words.txt.)
    try {
        $cb = [IO.File]::ReadAllText($CustomBlock) | ConvertFrom-Json
        if ($cb.url) {
            $u = [Uri]$cb.url; Add-Word $u.Host
            if ($u.HostNameType -eq 'Dns') {
                $lab = $u.Host.Split('.')
                if ($lab.Length -ge 3) { Add-Word (($lab[1..($lab.Length - 1)]) -join '.'); if ($lab[0].Length -ge 5) { Add-Word $lab[0] }; if ($lab[1].Length -ge 8) { Add-Word $lab[1] } }
            }
            # what comes after the server's name can be as private as the name: a path, a key in the address
            foreach ($seg in $u.AbsolutePath.Split('/')) { Add-Part ([Uri]::UnescapeDataString($seg)) }
            if ($u.Query.Length -gt 1) { foreach ($kv in $u.Query.TrimStart('?').Split('&')) { $v = ($kv -split '=', 2)[-1]; if ($v.Length -ge 6) { Add-Word ([Uri]::UnescapeDataString($v)) } } }
        }
        if ($cb.headers) {
            foreach ($p in $cb.headers.PSObject.Properties) { $v = [string]$p.Value; if ($v.Length -ge 6) { Add-Word $v; if ($v -match '^\S+\s+(\S{6,})$') { Add-Word $Matches[1] } } }
        }
    } catch { "note: could not read the custom block setup ($($_.Exception.Message)); its address is not searched for" }
}
$adb = Join-Path $root 'tools\platform-tools\adb.exe'
if (Test-Path -LiteralPath $adb) { try { foreach ($l in (& $adb devices)) { if ($l -match '^(\S+)\s+device$') { Add-Word $Matches[1] } } } catch { } }

# The parts this PC is built from, as Windows names them: a test fixture or a comment copied from real readings
# would carry them.
try {
    foreach ($c in Get-CimInstance Win32_Processor) {
        Add-Part (($c.Name -replace '\((R|TM)\)|\bCPU\b|\bProcessor\b|@.*$|\d+-Core', ''))
        if ($c.Name -match '\b(i[3579]-\d{4,5}[A-Z]{0,2}|Ryzen \d \d{4}\w*|Ultra \d \d{3}\w*)') { Add-Part $Matches[1]; Add-Part ($Matches[1] -replace ' ', '_') }
    }
    foreach ($g in Get-CimInstance Win32_VideoController) {
        Add-Part $g.Name; Add-Part ($g.Name -replace ' ', '_')
        if ($g.Name -match '\b((?:RTX|GTX|RX|Arc)\s?[A-Z]?\d{3,4}(?:\s?(?:Ti|SUPER|XTX|XT))*)') { $m = $Matches[1]; Add-Part $m; Add-Part ($m -replace ' ', '_'); Add-Part ($m -replace ' ', '') }
    }
    foreach ($b in Get-CimInstance Win32_BaseBoard) { Add-Part $b.Product; Add-Part $b.SerialNumber }
    foreach ($m in Get-CimInstance Win32_PhysicalMemory) { Add-Part $m.PartNumber; Add-Part $m.SerialNumber }
    foreach ($d in Get-CimInstance Win32_DiskDrive) { Add-Part $d.Model; Add-Part $d.SerialNumber }
    foreach ($b in Get-CimInstance Win32_BIOS) { Add-Part $b.SerialNumber }
} catch { "note: this PC's parts could not be listed ($($_.Exception.Message)); their names are not searched for" }

# Patterns (searched in text files, line by line). name, regular expression, what is allowed to match.
$ipOk ='^(127\.0\.0\.1|0\.0\.0\.0|192\.168\.1\.10)$'                 # loopback, and the address used as the example
$patterns = @(
    @('path inside a user profile', '(?i)\b[a-z]:[\\/]+users[\\/]+(?!public\b|default\b|all users\b)[^\\/\s"''<>%$*]+', $null),
    @('home folder',                '(?<![\w.])/(?:home|Users)/(?!\$|<|%)[A-Za-z0-9._-]+', $null),
    @('e-mail address',             '[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)+', $null),
    @('network address',            '(?<![\d.])(?:\d{1,3}\.){3}\d{1,3}(?![\d.])', $ipOk),
    @('private network name',       '(?i)\b[a-z0-9-]+\.(?:ts\.net|lan|internal|home\.arpa)\b', $null),
    @('hardware address',           '(?i)(?<![0-9a-f:-])(?:[0-9a-f]{2}[:-]){5}[0-9a-f]{2}(?![0-9a-f:-])', $null),
    @('Windows account id',         'S-1-5-21(?:-\d+){3,}', $null),
    @('access key',                 '(?i)sk-ant-[a-z0-9_-]{8,}|sk-[a-z0-9]{32,}|gh[pousr]_[a-z0-9]{20,}|github_pat_[a-z0-9_]{20,}|AKIA[0-9A-Z]{16}|xox[baprs]-[a-z0-9-]{10,}|AIza[0-9a-z_-]{30,}', $null),
    @('signed token',               'eyJ[A-Za-z0-9_-]{10,}\.eyJ[A-Za-z0-9_-]{10,}', $null),
    @('private key',                '-----BEGIN [A-Z ]*PRIVATE KEY-----', $null),
    @('key sent with a request',    '(?i)\b(?:bearer|authorization:\s*basic)\s+[a-z0-9._~+/=-]{20,}', $null)
)
# Licence texts name their authors; that is what they are for.
$mailFiles = '^(fonts\\OFL[^\\]*\.txt|licenses\\[^\\]+\.txt)$'

$latin = [Text.Encoding]::GetEncoding(28591)
$found = New-Object Collections.Generic.List[string]
function Search-Bytes([byte[]]$b, [string]$label, [bool]$ours) {
    $forms = @($latin.GetString($b), [Text.Encoding]::UTF8.GetString($b), [Text.Encoding]::Unicode.GetString($b))
    if ($b.Length -gt 1) { $forms += [Text.Encoding]::Unicode.GetString($b, 1, $b.Length - 1) }
    if ($public.Count) { $forms = @($forms | ForEach-Object { Hide-Public $_ }) }
    # a hit names the word only by its number (-ShowWords prints the two lists): the words are private themselves
    foreach ($w in $words) {
        foreach ($hay in $forms) { if ($hay.IndexOf($w, [StringComparison]::OrdinalIgnoreCase) -ge 0) { $found.Add("$label : contains a private word (#$($words.IndexOf($w) + 1) in the list)"); break } }
    }
    if (-not $ours) { return }
    foreach ($w in $parts) {
        foreach ($hay in $forms) { if ($hay.IndexOf($w, [StringComparison]::OrdinalIgnoreCase) -ge 0) { $found.Add("$label : contains a word that is private here (#$($parts.IndexOf($w) + 1) of the softer words)"); break } }
    }
}
function Search-Text([string]$content, [string]$label, [bool]$mailAllowed) {
    $n = 0
    foreach ($line in $content -split "`n") {
        $n++
        foreach ($p in $patterns) {
            if ($mailAllowed -and $p[0] -eq 'e-mail address') { continue }
            foreach ($m in [regex]::Matches($line, $p[1])) {
                if ($p[2] -and $m.Value -match $p[2]) { continue }
                if ($p[0] -eq 'network address' -and ($m.Value.Split('.') | Where-Object { [int]$_ -gt 255 })) { continue }
                $found.Add(('{0}:{1} : {2}' -f $label, $n, $p[0]))
            }
        }
    }
}
foreach ($rel in $files) {
    $b = [IO.File]::ReadAllBytes((Join-Path $Out $rel))
    Search-Bytes $b $rel $true
    if ($text -contains ([IO.Path]::GetExtension($rel).ToLower()) -or $rel -eq '.gitignore' -or $rel -eq '.gitattributes' -or $rel -eq 'LICENSE') { Search-Text ([Text.Encoding]::UTF8.GetString($b)) $rel ($rel -match $mailFiles) }
    if ($pictures -contains ([IO.Path]::GetExtension($rel).ToLower())) {
        # camera data travels inside the picture: where and when it was taken, with what, sometimes by whom
        $head = $latin.GetString($b, 0, [Math]::Min($b.Length, 262144))
        if ($head.Contains("Exif`0`0") -or $head.Contains('http://ns.adobe.com/xap/') -or $head.Contains('eXIf')) { $found.Add("$rel : still carries camera data (EXIF / XMP) - save it again without") }
    }
}

# ---- the setup package: programs are searched for the exact words, its scripts and notes for the patterns too --
$inPackage = 0
if (Test-Path -LiteralPath $Package) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $z = [IO.Compression.ZipFile]::OpenRead($Package)
    try {
        foreach ($e in $z.Entries) {
            if ($e.Length -eq 0) { continue }
            $ms = New-Object IO.MemoryStream; $s = $e.Open(); $s.CopyTo($ms); $s.Dispose(); $b = $ms.ToArray(); $inPackage++
            $label = 'setup package > ' + $e.FullName
            # ours: what this project builds or writes. Google's adb and the sensor libraries are other people's:
            # they carry their own notices and addresses and name every piece of hardware there is.
            $isText = $text -contains ([IO.Path]::GetExtension($e.Name).ToLower())
            $ours = $e.FullName -notmatch '[\\/]tools[\\/]' -and ($isText -or $e.Name -match '^(BrickStudio\.exe|scenehost\.exe|pcmon\.elf|fonts\.bin)$')
            Search-Bytes $b $label $ours
            if ($ours -and $isText) { Search-Text ([Text.Encoding]::UTF8.GetString($b)) $label ($e.FullName -match '[\\/]OFL[^\\/]*\.txt$|[\\/]licenses[\\/]') }
        }
    } finally { $z.Dispose() }
}

# ---- 3. the verdict ---------------------------------------------------------------------------------------------
"Export       : $Out"
$pics = @($files | Where-Object { $pictures -contains [IO.Path]::GetExtension($_).ToLower() })
"Files        : $($files.Count) ($(($files | Where-Object { $fonts -contains [IO.Path]::GetExtension($_).ToLower() }).Count) fonts, $($pics.Count) pictures, the rest text)"
if ($pics.Count) { 'Pictures     : not searched for what they show - look at each one: ' + (($pics | ForEach-Object { Split-Path -Leaf $_ }) -join ', ') }
if ($public.Count) { "Published on purpose: $($public.Count) entr$(if ($public.Count -eq 1) { 'y' } else { 'ies' }) from public-words.txt" }
"Searched for : $($words.Count) private words (this PC's account and computer name, your custom block, private-words.txt), $($parts.Count) softer words (this PC's parts, the path of your custom block) and $($patterns.Count) patterns"
if ($ShowWords) { 'Private words:'; $n = 0; $words | ForEach-Object { $n++; "  #$n  $_" }; 'Softer words:'; $n = 0; $parts | ForEach-Object { $n++; "  #$n  $_" } }
if ($inPackage) { "Setup package: $inPackage files searched in $Package" } else { 'Setup package: not built, not searched' }
if ($found.Count) {
    ''
    "FOUND $($found.Count) - do not publish:"
    $found | Select-Object -Unique | ForEach-Object { "  $_" }
    Remove-Item -LiteralPath $Out -Recurse -Force
    'The export folder was removed again.'
    exit 1
}
'Nothing private found.'
