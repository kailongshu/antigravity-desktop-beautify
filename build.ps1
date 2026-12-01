$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$dist = Join-Path $root "dist-prism"

if (-not (Test-Path $csc)) {
    throw "Missing Windows C# compiler: $csc"
}

New-Item -ItemType Directory -Force -Path $dist | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $dist "ui") | Out-Null

# Copy WebView2 runtime DLLs if missing
Get-ChildItem (Join-Path $root "lib\*") | ForEach-Object {
    $target = Join-Path $dist $_.Name
    if (-not (Test-Path $target)) {
        Copy-Item $_.FullName $target -Force
    }
}

# Always update HTML UI files (never locked by WebView2)
Copy-Item (Join-Path $root "ui\*") (Join-Path $dist "ui") -Force

# Copy bundled wynneceles/ai-boot-animations Antigravity boot assets if missing
$bootAssetsSrc = Join-Path $root "assets\ai-boot-animations"
if (Test-Path $bootAssetsSrc) {
    $bootAssetsDst = Join-Path $dist "assets\ai-boot-animations"
    New-Item -ItemType Directory -Force -Path $bootAssetsDst | Out-Null
    Get-ChildItem (Join-Path $bootAssetsSrc "*") | ForEach-Object {
        $target = Join-Path $bootAssetsDst $_.Name
        if (-not (Test-Path $target) -or (Get-Item $target).Length -ne $_.Length) {
            Copy-Item $_.FullName $target -Force
        }
    }
}

$primaryExe = Join-Path $dist "AntigravityDesktopBeautify.exe"
$stagedExe = Join-Path $dist "AntigravityDesktopBeautify.new.exe"
$isRunning = $null -ne (Get-Process -Name "AntigravityDesktopBeautify" -ErrorAction SilentlyContinue)
$outExe = if ($isRunning) { $stagedExe } else { $primaryExe }

$sources = @(
    (Join-Path $root "src\NativeWin32.cs"),
    (Join-Path $root "src\AppConfig.cs"),
    (Join-Path $root "src\LocalMediaServer.cs"),
    (Join-Path $root "src\ScenePkgExtractor.cs"),
    (Join-Path $root "src\WallpaperEngineService.cs"),
    (Join-Path $root "src\PrismTelemetryService.cs"),
    (Join-Path $root "src\LiveDwmWallpaperForm.cs"),
    (Join-Path $root "src\OverlayForm.cs"),
    (Join-Path $root "src\PrismDockForm.cs"),
    (Join-Path $root "src\Program.cs")
)

$refs = @(
    "/r:System.dll",
    "/r:System.Core.dll",
    "/r:System.Drawing.dll",
    "/r:System.Windows.Forms.dll",
    "/r:System.Web.Extensions.dll",
    "/r:$dist\Microsoft.Web.WebView2.Core.dll",
    "/r:$dist\Microsoft.Web.WebView2.WinForms.dll"
)

Write-Host "[Build] Compiling $outExe ..." -ForegroundColor Cyan
& $csc /nologo /target:winexe /platform:x64 /optimize+ /utf8output "/out:$outExe" @refs @sources
if ($LASTEXITCODE -ne 0) {
    throw "Compile failed with exit code: $LASTEXITCODE"
}

if (-not $isRunning -and (Test-Path $stagedExe)) {
    Remove-Item $stagedExe -Force -ErrorAction SilentlyContinue
}

Write-Host "[OK] Built successfully: $outExe" -ForegroundColor Green
