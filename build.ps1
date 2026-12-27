# Builds PicketFence with the C# compiler that ships inside Windows. No SDK needed.
#   .\build.ps1          build
#   .\build.ps1 -Test    build and run the tests
#   .\build.ps1 -Package build, test and zip a release
param([switch]$Test, [switch]$Package)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$out = Join-Path $root 'bin'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'

# Reference the 2.0/3.5 assemblies so the exe also runs on a stock Windows 7.
$v2 = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v2.0.50727'
if (-not (Test-Path "$v2\mscorlib.dll")) {
    # .NET 3.5 isn't enabled (typical on build servers): fetch Microsoft's reference assemblies instead.
    $pkg = Join-Path $root 'obj\net20'
    if (-not (Test-Path $pkg)) {
        New-Item -ItemType Directory -Force $pkg | Out-Null
        [Net.ServicePointManager]::SecurityProtocol = 'Tls12'
        Invoke-WebRequest -UseBasicParsing 'https://www.nuget.org/api/v2/package/Microsoft.NETFramework.ReferenceAssemblies.net20/1.0.3' -OutFile "$pkg.zip"
        Expand-Archive "$pkg.zip" $pkg
    }
    $v2 = (Get-ChildItem $pkg -Recurse -Filter mscorlib.dll | Select-Object -First 1).DirectoryName
}

New-Item -ItemType Directory -Force $out | Out-Null
$common = @('/nologo', '/noconfig', '/nostdlib', '/optimize+', '/warnaserror+', '/platform:anycpu', '/codepage:65001')
$common += 'mscorlib', 'System', 'System.Drawing', 'System.Windows.Forms', 'System.Xml' | ForEach-Object { "/reference:$v2\$_.dll" }

& $csc $common /target:winexe "/out:$out\PicketFence.exe" "/win32icon:$root\assets\PicketFence.ico" "/win32manifest:$root\src\app.manifest" `
    "/resource:$root\assets\PicketFence.ico,PicketFence.ico" "$root\src\*.cs"
if ($LASTEXITCODE) { throw 'Build failed' }
Copy-Item "$root\src\app.config" "$out\PicketFence.exe.config" -Force
Write-Host "Built $out\PicketFence.exe"

if ($Test -or $Package) {
    & $csc $common /target:exe "/out:$out\Tests.exe" "$root\tests\Tests.cs" "$root\src\Model.cs" "$root\src\Logic.cs"
    if ($LASTEXITCODE) { throw 'Test build failed' }
    Copy-Item "$root\src\app.config" "$out\Tests.exe.config" -Force
    & "$out\Tests.exe"
    if ($LASTEXITCODE) { throw 'Tests failed' }
}

if ($Package) {
    $v = (Get-Item "$out\PicketFence.exe").VersionInfo.FileVersion -replace '\.0$'
    $zip = "$out\PicketFence-$v.zip"
    if (Test-Path $zip) { Remove-Item $zip }
    Compress-Archive "$out\PicketFence.exe", "$out\PicketFence.exe.config", "$root\LICENSE" $zip
    Write-Host "Packaged $zip"

    # IExpress ships with Windows. Its small native wrapper unpacks the app and runs its own --install.
    $setup = "$out\PicketFence-$v-Setup.exe"
    if (Test-Path $setup) { Remove-Item $setup }
    $sed = "$out\setup.sed"
    Set-Content $sed -Encoding Default @"
[Version]
Class=IEXPRESS
SEDVersion=3
[Options]
PackagePurpose=InstallApp
ShowInstallProgramWindow=0
HideExtractAnimation=1
UseLongFileName=1
InsideCompressed=0
CAB_FixedSize=0
CAB_ResvCodeSigning=0
RebootMode=N
InstallPrompt=
DisplayLicense=
FinishMessage=
TargetName=$setup
FriendlyName=PicketFence setup
AppLaunched=PicketFence.exe --install
PostInstallCmd=<None>
AdminQuietInstCmd=PicketFence.exe --install --quiet
UserQuietInstCmd=PicketFence.exe --install --quiet
SourceFiles=SourceFiles
[Strings]
FILE0="PicketFence.exe"
FILE1="PicketFence.exe.config"
[SourceFiles]
SourceFiles0=$out\
[SourceFiles0]
%FILE0%=
%FILE1%=
"@
    $iexpress = "$env:WINDIR\SysWOW64\iexpress.exe" # the 32-bit wrapper runs on every Windows
    if (-not (Test-Path $iexpress)) { $iexpress = "$env:WINDIR\System32\iexpress.exe" }
    Start-Process $iexpress -ArgumentList "/N", "/Q", "setup.sed" -WorkingDirectory $out -Wait # it rejects quoted paths
    if (-not (Test-Path $setup)) { throw 'The installer was not created' }
    Write-Host "Packaged $setup"
}
