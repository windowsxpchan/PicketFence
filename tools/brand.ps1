# Regenerates logo PNGs, the .ico and the banner from their SVG/HTML sources, using headless Edge.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$assets = Join-Path $root 'assets'
$edge = "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe"
$tmp = Join-Path $env:TEMP ('picketbrand-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $tmp | Out-Null
Add-Type -AssemblyName System.Drawing

function Convert-Page([string]$source, [string]$png, [int]$w, [int]$h) {
    $uri = ([uri]$source).AbsoluteUri
    $p = Start-Process $edge -PassThru -Wait -WindowStyle Hidden -ArgumentList '--headless=new', '--disable-gpu', '--hide-scrollbars', '--allow-file-access-from-files',
        '--force-device-scale-factor=1', '--default-background-color=00000000', "--user-data-dir=`"$tmp\profile`"", "--window-size=$w,$h", "--screenshot=`"$png`"", "`"$uri`""
    if (-not (Test-Path $png)) { throw "Edge did not render $source" }
}

try {
    $svg = Get-Content "$assets\logo.svg" -Raw
    Set-Content "$tmp\logo.html" "<style>*{margin:0}svg{display:block;width:512px;height:512px}</style>$svg" -Encoding utf8
    Convert-Page "$tmp\logo.html" "$assets\logo.png" 512 512

    $src = [Drawing.Image]::FromFile("$assets\logo.png")
    $images = foreach ($s in 16, 20, 24, 32, 48, 64, 256) {
        $b = New-Object Drawing.Bitmap $s, $s
        $g = [Drawing.Graphics]::FromImage($b)
        $g.InterpolationMode = 'HighQualityBicubic'; $g.PixelOffsetMode = 'HighQuality'
        $g.DrawImage($src, 0, 0, $s, $s); $g.Dispose()
        $ms = New-Object IO.MemoryStream
        if ($s -eq 256) { $b.Save($ms, [Drawing.Imaging.ImageFormat]::Png) }
        else {
            # Classic 32-bit DIB entries: every Windows version and .NET 2.0 can read these.
            $bw = New-Object IO.BinaryWriter $ms
            $bw.Write(40); $bw.Write($s); $bw.Write($s * 2); $bw.Write([int16]1); $bw.Write([int16]32)
            1..6 | ForEach-Object { $bw.Write(0) }
            for ($y = $s - 1; $y -ge 0; $y--) { for ($x = 0; $x -lt $s; $x++) { $bw.Write($b.GetPixel($x, $y).ToArgb()) } }
            $bw.Write((New-Object byte[] ([int]([math]::Ceiling($s / 32) * 4 * $s)))); $bw.Flush()
        }
        , @($s, $ms.ToArray())
    }
    $src.Dispose()
    $f = New-Object IO.BinaryWriter ([IO.File]::Create("$assets\PicketFence.ico"))
    $f.Write([int16]0); $f.Write([int16]1); $f.Write([int16]$images.Count)
    $offset = 6 + 16 * $images.Count
    foreach ($i in $images) {
        $f.Write([byte]($i[0] % 256)); $f.Write([byte]($i[0] % 256)); $f.Write([int16]0); $f.Write([int16]1); $f.Write([int16]32)
        $f.Write([int]$i[1].Length); $f.Write([int]$offset); $offset += $i[1].Length
    }
    foreach ($i in $images) { $f.Write([byte[]]$i[1]) }
    $f.Close()

    if (Test-Path "$assets\banner.html") { Convert-Page "$assets\banner.html" "$assets\banner.png" 1280 640 }
}
finally { Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue }
Get-ChildItem $assets
