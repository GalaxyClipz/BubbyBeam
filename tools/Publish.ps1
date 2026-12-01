<#
.SYNOPSIS
  Builds the portable BubbyBeam package: a self-contained single BubbyBeam.exe (no .NET install needed),
  zipped to artifacts\BubbyBeam-<version>-win-x64-portable.zip. Runs the full test suite first unless -SkipTests.
#>
param([switch] $SkipTests)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    if (-not $SkipTests) {
        dotnet test BubbyBeam.slnx -c Release
        if ($LASTEXITCODE -ne 0) { throw "Tests failed; not packaging." }
    }
    $out = Join-Path $root 'artifacts\publish'
    Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue
    dotnet publish src\BubbyBeam.App\BubbyBeam.App.csproj -c Release -r win-x64 --self-contained true `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=embedded -o $out
    if ($LASTEXITCODE -ne 0) { throw "Publish failed." }
    Copy-Item README.md, docs\USER_GUIDE.md, docs\KNOWN_LIMITATIONS.md -Destination $out
    [xml] $proj = Get-Content src\BubbyBeam.App\BubbyBeam.App.csproj
    $ver = $proj.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
    $zip = Join-Path $root "artifacts\BubbyBeam-$ver-win-x64-portable.zip"
    Remove-Item $zip -ErrorAction SilentlyContinue
    Compress-Archive -Path "$out\*" -DestinationPath $zip
    # Housekeeping: older packages and the intermediate publish build (≈ 230 MB) are not needed any more.
    Get-ChildItem (Join-Path $root 'artifacts') -Filter 'BubbyBeam-*-win-x64-portable.zip' | Where-Object { $_.FullName -ne $zip } | Remove-Item -Force
    foreach ($tmp in 'src\BubbyBeam.App\bin\Release\win-x64', 'src\BubbyBeam.App\obj\Release\win-x64') {
        Remove-Item (Join-Path $root $tmp) -Recurse -Force -ErrorAction SilentlyContinue
    }
    $setup = & (Join-Path $PSScriptRoot 'Build-Installer.ps1') -Zip $zip -Version $ver
    Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue      # unzipped copy (≈ 220 MB): the zip and Setup.exe have it
    Get-Item $zip, $setup | Select-Object Name, @{ n = 'SizeMB'; e = { [math]::Round($_.Length / 1MB, 1) } }
}
finally { Pop-Location }
