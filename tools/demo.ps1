# Builds a throwaway pretend desktop and renders the README screenshot from the real app.
param([string]$Out = "$(Split-Path $PSScriptRoot)\assets\screenshot.png", [switch]$Live)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$tmp = Join-Path $env:TEMP 'PicketFenceDemo'
if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force }
$desk = "$tmp\Desktop"; $portal = "$tmp\Projects"
New-Item -ItemType Directory $desk, $portal, "$tmp\data" | Out-Null
$edge = "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe"
Start-Process $edge -Wait -WindowStyle Hidden -ArgumentList '--headless=new', '--hide-scrollbars', '--force-device-scale-factor=1', "--user-data-dir=`"$tmp\profile`"", '--window-size=1920,1080', "--screenshot=`"$tmp\wall.png`"", "`"$(([uri]"$root\assets\wallpaper.html").AbsoluteUri)`""

$sh = New-Object -ComObject WScript.Shell
@{ 'Notepad' = 'notepad.exe'; 'Paint' = 'mspaint.exe'; 'Calculator' = 'calc.exe'; 'Character Map' = 'charmap.exe'; 'Command Prompt' = 'cmd.exe'; 'Task Manager' = 'taskmgr.exe'; 'Registry Editor' = "$env:WINDIR\regedit.exe"; 'Remote Desktop' = 'mstsc.exe' }.GetEnumerator() | ForEach-Object {
    $l = $sh.CreateShortcut("$desk\$($_.Key).lnk"); $l.TargetPath = if ($_.Value -match '\\') { $_.Value } else { "$env:WINDIR\System32\$($_.Value)" }; $l.Save()
}
'Garden plans', 'Recipes', 'Taxes', 'Holiday 2026' | ForEach-Object { New-Item -ItemType Directory "$desk\$_" | Out-Null }
'Shopping list.txt', 'Seed inventory.txt', 'Letter to the council.rtf', 'Budget.csv', 'Fence quotes.txt' | ForEach-Object { Set-Content "$desk\$_" 'demo' }
'Backup.zip', 'mystery.dat' | ForEach-Object { Set-Content "$desk\$_" 'demo' }
'src', 'docs', 'assets' | ForEach-Object { New-Item -ItemType Directory "$portal\$_" | Out-Null }
'README.txt', 'notes.txt', 'build.cmd', 'settings.ini', 'todo.txt' | ForEach-Object { Set-Content "$portal\$_" 'demo' }
Add-Type -AssemblyName System.Drawing
$wall = [Drawing.Image]::FromFile("$tmp\wall.png")
$crops = @{ 'Sunset.png' = '900,400,800,560'; 'Hills.png' = '0,560,800,520'; 'Dusk.png' = '0,0,900,600'; 'Lake.png' = '1100,700,700,380' }
foreach ($k in $crops.Keys) { $n = $crops[$k] -split ','; $r = New-Object Drawing.Rectangle $n; $b = $wall.Clone($r, 'Format24bppRgb'); $b.Save("$desk\$k"); $b.Dispose() }
$wall.Dispose()

# This script is not DPI aware, so compare physical and virtual widths to find the scale.
Add-Type -Namespace Demo -Name Gdi -MemberDefinition '[DllImport("gdi32.dll")] public static extern int GetDeviceCaps(IntPtr dc, int i);'
$g = [Drawing.Graphics]::FromHwnd([IntPtr]::Zero); $dc = $g.GetHdc()
$k = [Demo.Gdi]::GetDeviceCaps($dc, 118) / [Demo.Gdi]::GetDeviceCaps($dc, 8) * [Demo.Gdi]::GetDeviceCaps($dc, 88) / 96
$g.ReleaseHdc($dc); $g.Dispose()
function Fence($id, $title, $x, $y, $w, $h, $attrs, $inner) { "<Fence Id=`"$id`" Title=`"$title`" X=`"$([int]($x*$k))`" Y=`"$([int]($y*$k))`" W=`"$([int]($w*$k))`" H=`"$([int]($h*$k))`" $attrs>$inner</Fence>" }
$xml = '<?xml version="1.0"?><Config Version="3"><Fences>' +
    (Fence 'apps' 'Apps' 124 32 420 262 'Rule="@apps" Color="#1F4D3A" Opacity="28" Pickets="true" Sort="Name"') +
    (Fence 'pics' 'Pictures' 562 32 420 200 'Rule="@images" Color="#4A2C5E" Opacity="28" IconSize="96" Sort="Name"') +
    (Fence 'docs' 'Documents' 124 306 420 252 'Group="g1" Front="true" Rule="@documents" Color="#1D4F73" Opacity="28" Sort="Name"') +
    (Fence 'code' 'Code' 124 306 420 252 'Group="g1" Rule="@code" Color="#1D4F73" Opacity="28" Sort="Name"') +
    (Fence 'todo' 'To do' 124 306 420 252 'Group="g1" Color="#1D4F73" Opacity="28"' '<Note>Mend the gate</Note>') +
    (Fence 'dirs' 'Folders' 562 244 420 156 'Rule="@folders" Color="#B9791F" Opacity="28" Pickets="true" Sort="Name"') +
    (Fence 'proj' 'Projects (live folder)' 1120 32 300 330 "Folder=`"$portal`" View=`"List`" Color=`"#F2F4F1`" Opacity=`"22`"") +
    (Fence 'roll' 'Rolled up' 1120 380 300 200 'RolledUp="true" Rule="@archives" Color="#7A2A2A" Opacity="28"') +
    (Fence 'note' 'Weekend' 1120 424 300 176 'Color="#B9791F" Opacity="34" TextSize="11"' "<Note>Paint the back fence`n`nBuy:`n  - 2 tins of white`n  - a wide brush`n`nReturn the ladder</Note>") +
    "<Fence Id=`"inbox`" Inbox=`"true`"><Items>$(-join ('::{645FF040-5081-101B-9F08-00AA002F954E}', "$desk\Taxes", "$desk\Shopping list.txt", "$desk\Paint.lnk", "$desk\mystery.dat" | ForEach-Object { "<string>$_</string>" }))</Items></Fence>" + '</Fences></Config>'
[IO.File]::WriteAllText("$tmp\data\layout.xml", $xml)
$a = '--data', "`"$tmp\data`"", '--desktop', "`"$desk`"", '--wallpaper', "`"$tmp\wall.png`""
if ($Live) { Start-Process "$root\bin\PicketFence.exe" -ArgumentList $a; return }
Start-Process "$root\bin\PicketFence.exe" -Wait -ArgumentList ($a + '--shot', "`"$Out`"")
if (Test-Path "$tmp\data\log.txt") { Get-Content "$tmp\data\log.txt" }
