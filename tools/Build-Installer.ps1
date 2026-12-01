<#
.SYNOPSIS
  Builds BubbyBeam-<version>-Setup.exe from the portable zip, using the C# compiler that ships with Windows
  (.NET Framework 4.x) — nothing to install. Run tools\Publish.ps1 first (it calls this automatically).
#>
param([Parameter(Mandatory)] [string] $Zip, [Parameter(Mandatory)] [string] $Version)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "C# compiler not found: $csc" }
$work = Join-Path ([IO.Path]::GetTempPath()) ('bubbybeam-setup-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $work | Out-Null
try {
    $src = Join-Path $root 'installer\Setup.cs'
    $icon = Join-Path $root 'src\BubbyBeam.App\Assets\BubbyBeam.ico'
    $man = Join-Path $root 'installer\setup.manifest'
    $refs = '/r:System.IO.Compression.dll', '/r:System.IO.Compression.FileSystem.dll', '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll'
    Set-Content (Join-Path $work 'version.txt') $Version -Encoding ascii -NoNewline
    $un = Join-Path $work 'Uninstall.exe'
    & $csc /nologo /optimize+ /target:winexe "/win32icon:$icon" "/win32manifest:$man" @refs "/out:$un" $src
    if ($LASTEXITCODE -ne 0) { throw 'Uninstaller build failed.' }
    $setup = Join-Path $root "artifacts\BubbyBeam-Setup-$Version.exe"
    & $csc /nologo /optimize+ /target:winexe "/win32icon:$icon" "/win32manifest:$man" @refs `
        "/resource:$Zip,payload.zip" "/resource:$(Join-Path $work 'version.txt'),version.txt" "/resource:$un,Uninstall.exe" "/out:$setup" $src
    if ($LASTEXITCODE -ne 0) { throw 'Setup build failed.' }
    Get-ChildItem (Join-Path $root 'artifacts') -Filter 'BubbyBeam-Setup-*.exe' | Where-Object { $_.FullName -ne $setup } | Remove-Item -Force
    Get-Item $setup
}
finally { Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue }
