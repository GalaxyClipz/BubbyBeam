<#
.SYNOPSIS
  Measures BubbyBeam's real resource use on this PC. Starts an isolated copy (own data folder),
  projects a 6-cut-out demo setup, and samples CPU, memory, handles, GDI/USER objects and
  GPU memory/utilisation from Windows performance counters.

.EXAMPLE
  .\tools\Measure-Performance.ps1 -Configuration Release -Seconds 60
#>
param(
    [ValidateSet('Debug', 'Release')] [string] $Configuration = 'Release',
    [int] $Seconds = 30,
    [string] $Exe = '',
    # Adds 4 GPU content surfaces (test patterns, one bent with a mesh, one circle) to the measured setup.
    [switch] $WithContent,
    # Adds a looping H.264 video and an animated GIF (test fixtures) — measures the playback path.
    [switch] $WithMedia,
    # With -WithMedia: use this video instead of the small test clip (e.g. a 1080p file).
    [string] $VideoPath = '',
    # Wall Illusion mode: brick wall, 2 framed test pictures and a live clock (Milestone 5 studio).
    [switch] $WithStudio,
    # Leak check: sample memory, handles and GPU memory every 30 s for this many minutes and report the trend.
    [int] $SoakMinutes = 0
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (-not $Exe) { $Exe = Join-Path $root "src\BubbyBeam.App\bin\$Configuration\BubbyBeam.exe" }
if (-not (Test-Path $Exe)) { throw "Build first: $Exe not found" }

Add-Type @'
using System; using System.Runtime.InteropServices;
public static class BbPerf { [DllImport("user32.dll")] public static extern uint GetGuiResources(IntPtr h, uint f); }
'@

$data = Join-Path ([IO.Path]::GetTempPath()) ("bubbybeam-perf-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force (Join-Path $data 'profiles') | Out-Null
# Six cut-outs incl. feathered and smoothed shapes, kept near the screen edges.
@'
{ "schemaVersion": 1, "name": "Perf",
  "masks": [
    { "kind": "Rectangle", "center": {"x":0.5,"y":0.97}, "size": {"x":0.6,"y":0.05} },
    { "kind": "Rectangle", "center": {"x":0.03,"y":0.5}, "size": {"x":0.05,"y":0.3}, "rotationDegrees": 10 },
    { "kind": "Ellipse", "center": {"x":0.97,"y":0.5}, "size": {"x":0.05,"y":0.12}, "feather": 0.01 },
    { "kind": "Ellipse", "center": {"x":0.97,"y":0.1}, "size": {"x":0.04,"y":0.06}, "feather": 0.03 },
    { "kind": "Polygon", "points": [ {"x":0.0,"y":0.0}, {"x":0.06,"y":0.0}, {"x":0.03,"y":0.06} ], "smoothing": 2 },
    { "kind": "Freehand", "points": [ {"x":0.9,"y":0.9}, {"x":0.95,"y":0.88}, {"x":0.97,"y":0.93}, {"x":0.92,"y":0.96} ], "smoothing": 3, "feather": 0.005 }
  ] }
'@ | Set-Content (Join-Path $data 'profiles\Perf.json') -Encoding utf8
if ($WithContent) {
    $content = @'
{ "schemaVersion": 2, "name": "Perf",
  "masks": [ { "kind": "Rectangle", "center": {"x":0.5,"y":0.97}, "size": {"x":0.6,"y":0.05} } ],
  "sources": [ { "id": "aaaaaaaa-0000-0000-0000-000000000001", "name": "g", "kind": "TestPattern", "pattern": "Grid", "pixelWidth": 1920, "pixelHeight": 1080 },
               { "id": "aaaaaaaa-0000-0000-0000-000000000002", "name": "c", "kind": "TestPattern", "pattern": "ColorBars", "pixelWidth": 1920, "pixelHeight": 1080 } ],
  "surfaces": [
    { "name": "a", "sourceId": "aaaaaaaa-0000-0000-0000-000000000001", "corners": [ {"x":0.05,"y":0.05}, {"x":0.45,"y":0.1}, {"x":0.45,"y":0.45}, {"x":0.05,"y":0.5} ] },
    { "name": "b", "shape": "Circle", "sourceId": "aaaaaaaa-0000-0000-0000-000000000002", "corners": [ {"x":0.55,"y":0.05}, {"x":0.95,"y":0.05}, {"x":0.95,"y":0.45}, {"x":0.55,"y":0.45} ] },
    { "name": "c", "sourceId": "aaaaaaaa-0000-0000-0000-000000000002", "corners": [ {"x":0.05,"y":0.55}, {"x":0.45,"y":0.55}, {"x":0.45,"y":0.9}, {"x":0.05,"y":0.9} ],
      "mesh": { "cols": 2, "rows": 2, "points": [ {"x":0.05,"y":0.55},{"x":0.25,"y":0.52},{"x":0.45,"y":0.55},{"x":0.05,"y":0.72},{"x":0.27,"y":0.74},{"x":0.45,"y":0.72},{"x":0.05,"y":0.9},{"x":0.25,"y":0.93},{"x":0.45,"y":0.9} ] } },
    { "name": "d", "shape": "Triangle", "sourceId": "aaaaaaaa-0000-0000-0000-000000000001", "corners": [ {"x":0.55,"y":0.55}, {"x":0.95,"y":0.55}, {"x":0.95,"y":0.9}, {"x":0.55,"y":0.9} ] }
  ] }
'@
    $content | Set-Content (Join-Path $data 'profiles\Perf.json') -Encoding utf8
}
'{ "activeProfile": "Perf" }' | Set-Content (Join-Path $data 'settings.json') -Encoding utf8

function Sample-Process($p, [int] $secs) {
    $p.Refresh()
    $cpu0 = $p.TotalProcessorTime; $t0 = Get-Date
    $peakWs = 0
    for ($i = 0; $i -lt $secs; $i++) { Start-Sleep 1; $p.Refresh(); if ($p.WorkingSet64 -gt $peakWs) { $peakWs = $p.WorkingSet64 } }
    $p.Refresh()
    $cpuPct = ($p.TotalProcessorTime - $cpu0).TotalMilliseconds / ((Get-Date) - $t0).TotalMilliseconds / [Environment]::ProcessorCount * 100
    $gpuMem = $null; $gpu3d = $null
    try {
        $c = Get-Counter "\GPU Process Memory(pid_$($p.Id)*)\Dedicated Usage" -ErrorAction Stop
        $gpuMem = ($c.CounterSamples | Measure-Object CookedValue -Sum).Sum / 1MB
        $u = Get-Counter "\GPU Engine(pid_$($p.Id)*engtype_3D)\Utilization Percentage" -SampleInterval 1 -MaxSamples 3 -ErrorAction Stop
        $gpu3d = ($u.CounterSamples | Measure-Object CookedValue -Average).Average
    } catch { }
    [pscustomobject]@{
        CpuPercentAllCores = [math]::Round($cpuPct, 2)
        WorkingSetMB       = [math]::Round($p.WorkingSet64 / 1MB, 1)
        PeakWorkingSetMB   = [math]::Round($peakWs / 1MB, 1)
        PrivateMB          = [math]::Round($p.PrivateMemorySize64 / 1MB, 1)
        Handles            = $p.HandleCount
        Gdi                = [BbPerf]::GetGuiResources($p.Handle, 0)
        User               = [BbPerf]::GetGuiResources($p.Handle, 1)
        Threads            = $p.Threads.Count
        GpuDedicatedMB     = if ($null -ne $gpuMem) { [math]::Round($gpuMem, 1) } else { 'n/a' }
        Gpu3dPercent       = if ($null -ne $gpu3d) { [math]::Round($gpu3d, 2) } else { 'n/a' }
    }
}

if ($WithMedia) {
    $fx = (Resolve-Path (Join-Path $root 'tests\BubbyBeam.App.Tests\Fixtures')).Path.Replace('\', '/')
    $vp = if ($VideoPath) { (Resolve-Path $VideoPath).Path.Replace('\', '/') } else { "$fx/colors.mp4" }
    @"
{ "schemaVersion": 2, "name": "Perf",
  "masks": [ { "kind": "Rectangle", "center": {"x":0.5,"y":0.97}, "size": {"x":0.6,"y":0.05} } ],
  "sources": [ { "id": "aaaaaaaa-0000-0000-0000-000000000001", "name": "v", "kind": "Video", "filePath": "$vp", "pixelWidth": 1920, "pixelHeight": 1080, "muted": true },
               { "id": "aaaaaaaa-0000-0000-0000-000000000002", "name": "g", "kind": "Gif", "filePath": "$fx/anim.gif", "pixelWidth": 160, "pixelHeight": 90 } ],
  "surfaces": [
    { "name": "v", "sourceId": "aaaaaaaa-0000-0000-0000-000000000001", "corners": [ {"x":0.05,"y":0.05}, {"x":0.45,"y":0.1}, {"x":0.45,"y":0.45}, {"x":0.05,"y":0.5} ] },
    { "name": "g", "sourceId": "aaaaaaaa-0000-0000-0000-000000000002", "corners": [ {"x":0.55,"y":0.05}, {"x":0.95,"y":0.05}, {"x":0.95,"y":0.45}, {"x":0.55,"y":0.45} ] } ] }
"@ | Set-Content (Join-Path $data 'profiles\Perf.json') -Encoding utf8
}
if ($WithStudio) {
    @'
{ "schemaVersion": 2, "name": "Perf", "mode": "WallIllusion",
  "wall": { "material": "Brick", "color": "#B5654A" },
  "masks": [ { "kind": "Rectangle", "center": {"x":0.5,"y":0.85}, "size": {"x":0.3,"y":0.2} } ],
  "sources": [ { "id": "aaaaaaaa-0000-0000-0000-000000000001", "name": "g", "kind": "TestPattern", "pattern": "ColorBars", "pixelWidth": 1280, "pixelHeight": 720 },
               { "id": "aaaaaaaa-0000-0000-0000-000000000002", "name": "clock", "kind": "Clock", "pixelWidth": 512, "pixelHeight": 512 } ],
  "surfaces": [
    { "name": "p1", "sourceId": "aaaaaaaa-0000-0000-0000-000000000001", "frame": { "style": "Wood", "mat": 0.06 }, "corners": [ {"x":0.1,"y":0.2}, {"x":0.4,"y":0.2}, {"x":0.4,"y":0.5}, {"x":0.1,"y":0.5} ] },
    { "name": "p2", "sourceId": "aaaaaaaa-0000-0000-0000-000000000001", "frame": { "style": "Gold", "glass": true }, "corners": [ {"x":0.6,"y":0.2}, {"x":0.9,"y":0.2}, {"x":0.9,"y":0.5}, {"x":0.6,"y":0.5} ] },
    { "name": "c", "sourceId": "aaaaaaaa-0000-0000-0000-000000000002", "frame": { "style": "Black" }, "corners": [ {"x":0.45,"y":0.1}, {"x":0.55,"y":0.1}, {"x":0.55,"y":0.27}, {"x":0.45,"y":0.27} ] } ] }
'@ | Set-Content (Join-Path $data 'profiles\Perf.json') -Encoding utf8
}
$env:BUBBYBEAM_DATA_DIR = $data
try {
    # 1) Cold-ish start to visible window
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $p = Start-Process $Exe -PassThru
    while ($p.MainWindowHandle -eq 0 -and $sw.ElapsedMilliseconds -lt 20000) { Start-Sleep -Milliseconds 20; $p.Refresh() }
    $startupMs = $sw.ElapsedMilliseconds
    Start-Sleep 3
    Write-Host "Startup to main window: $startupMs ms"

    if ($SoakMinutes -gt 0) {
        $p.CloseMainWindow() | Out-Null
        $rows = @()
        for ($t = 0; $t -le $SoakMinutes * 60; $t += 30) {
            if ($t -gt 0) { Start-Sleep 30 }
            $p.Refresh()
            $g = $null
            try { $g = ((Get-Counter "\GPU Process Memory(pid_$($p.Id)*)\Dedicated Usage" -ErrorAction Stop).CounterSamples | Measure-Object CookedValue -Sum).Sum / 1MB } catch { }
            $row = [pscustomobject]@{ Seconds = $t; PrivateMB = [math]::Round($p.PrivateMemorySize64 / 1MB, 1); Handles = $p.HandleCount
                Gdi = [BbPerf]::GetGuiResources($p.Handle, 0); User = [BbPerf]::GetGuiResources($p.Handle, 1); Threads = $p.Threads.Count
                GpuMB = if ($null -ne $g) { [math]::Round($g, 1) } else { 'n/a' } }
            $rows += $row
            Write-Host ($row | ConvertTo-Json -Compress)
        }
        & $Exe --shutdown
        $p.WaitForExit(5000) | Out-Null
        $first = $rows[2]; $last = $rows[-1]   # skip the first minute (warm-up: shader compile, caches)
        Write-Host ("Trend after warm-up: private {0:+0.0;-0.0} MB, handles {1:+0;-0}, GDI {2:+0;-0}, USER {3:+0;-0}" -f ($last.PrivateMB - $first.PrivateMB), ($last.Handles - $first.Handles), ($last.Gdi - $first.Gdi), ($last.User - $first.User))
        return
    }

    # 2) Editor open on Home page, projection on
    Write-Host "Sampling: editor open (Home), projection on, $Seconds s..."
    $editor = Sample-Process $p $Seconds

    # 3) Editor closed to tray (the normal 'running' state)
    $p.CloseMainWindow() | Out-Null
    Start-Sleep 2
    Write-Host "Sampling: editor in tray, projection on, $Seconds s..."
    $tray = Sample-Process $p $Seconds

    & $Exe --shutdown
    $exited = $p.WaitForExit(5000)
    [pscustomobject]@{
        Configuration = $Configuration
        WithContent   = [bool]$WithContent
        WithMedia     = [bool]$WithMedia
        WithStudio    = [bool]$WithStudio
        Machine       = (Get-CimInstance Win32_Processor).Name + ' / ' + ((Get-CimInstance Win32_VideoController | Where-Object Name -match 'NVIDIA|AMD|Intel' | Select-Object -First 1).Name)
        Display       = ((Get-CimInstance Win32_VideoController | Where-Object CurrentHorizontalResolution | Select-Object -First 1) | ForEach-Object { "$($_.CurrentHorizontalResolution)x$($_.CurrentVerticalResolution)" })
        StartupMs     = $startupMs
        EditorOpen    = $editor
        TrayIdle      = $tray
        ExitedCleanly = $exited
    } | ConvertTo-Json -Depth 4
}
finally {
    Remove-Item Env:\BUBBYBEAM_DATA_DIR
    Get-Process BubbyBeam -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq (Resolve-Path $Exe).Path } | Stop-Process -Force
    Remove-Item $data -Recurse -Force -ErrorAction SilentlyContinue
}
