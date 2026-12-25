<#
  Builds dist\Reband.exe with the C# compiler that ships with Windows (.NET Framework 4.x).
  Nothing to install: no Visual Studio, no .NET SDK.

    .\build.ps1                 build
    .\build.ps1 -Icon           also rebuild assets\reband.ico and the README images from the pictures in assets\icons
#>
param([switch]$Icon)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path $csc)) { throw 'csc.exe of .NET Framework 4.x not found.' }

$dist = Join-Path $root 'dist'
$exe  = Join-Path $dist 'Reband.exe'
$ico  = Join-Path $root 'assets\reband.ico'
New-Item -ItemType Directory -Force $dist, (Join-Path $root 'assets') | Out-Null

function Compile([bool]$withIcon) {
    $a = @('/nologo', '/target:winexe', '/optimize+', '/platform:anycpu', '/warn:4', "/out:$exe",
           "/win32manifest:$(Join-Path $root 'src\app.manifest')",
           '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:System.Xml.dll', '/r:System.Management.dll')
    # The tray pictures (assets\icons, rendered from assets\source by tools\render-icons.py) are embedded in the .exe.
    $a += (Get-ChildItem (Join-Path $root 'assets\icons\*.png') | ForEach-Object { "/resource:$($_.FullName),Reband.icons.$($_.Name)" })
    if ($withIcon) { $a += "/win32icon:$ico" }
    $a += (Get-ChildItem (Join-Path $root 'src\*.cs') | ForEach-Object FullName)
    & $csc @a
    if ($LASTEXITCODE -ne 0) { throw "Compilation failed ($LASTEXITCODE)." }
}

if ($Icon -or -not (Test-Path $ico)) {
    # The .ico is assembled by the program from its embedded pictures: build once without it, let the program write it, build again.
    Compile $false
    Start-Process -FilePath $exe -ArgumentList '/export-icon', "`"$ico`"" -Wait
    Start-Process -FilePath $exe -ArgumentList '/export-frames', "`"$(Join-Path $root 'assets\frames')`"" -Wait
    if (-not (Test-Path $ico)) { throw 'The icon was not written.' }
}
Compile $true
$f = Get-Item $exe
"Built $($f.FullName) ($([math]::Round($f.Length / 1KB)) KB)"
"SHA-256 $((Get-FileHash $exe -Algorithm SHA256).Hash)"
