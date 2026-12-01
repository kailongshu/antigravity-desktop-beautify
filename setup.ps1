param(
    [switch]$SkipBootAssets
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$libDir = Join-Path $root "lib"
$assetsDir = Join-Path $root "assets\ai-boot-animations"

New-Item -ItemType Directory -Force -Path $libDir | Out-Null

# 1. Fetch official Microsoft.Web.WebView2 NuGet DLLs if missing
$requiredDlls = @(
    "Microsoft.Web.WebView2.Core.dll",
    "Microsoft.Web.WebView2.WinForms.dll",
    "WebView2Loader.dll"
)
$missingDll = $false
foreach ($dll in $requiredDlls) {
    if (-not (Test-Path (Join-Path $libDir $dll))) {
        $missingDll = $true
        break
    }
}

if ($missingDll) {
    Write-Host "[Setup] Downloading Microsoft.Web.WebView2 runtime SDK DLLs from NuGet..." -ForegroundColor Cyan
    $nupkg = Join-Path $libDir "webview2.zip"
    $extractDir = Join-Path $libDir "_wv2_tmp"
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    Invoke-WebRequest -Uri "https://www.nuget.org/api/v2/package/Microsoft.Web.WebView2/1.0.2903.40" -OutFile $nupkg -UseBasicParsing
    Expand-Archive -Path $nupkg -DestinationPath $extractDir -Force
    Copy-Item (Join-Path $extractDir "lib\net462\Microsoft.Web.WebView2.Core.dll") $libDir -Force
    Copy-Item (Join-Path $extractDir "lib\net462\Microsoft.Web.WebView2.WinForms.dll") $libDir -Force
    Copy-Item (Join-Path $extractDir "runtimes\win-x64\native\WebView2Loader.dll") $libDir -Force
    Remove-Item $nupkg, $extractDir -Recurse -Force
    Write-Host "[OK] WebView2 DLLs ready." -ForegroundColor Green
}

# 2. Fetch official Antigravity boot animation assets from wynneceles/ai-boot-animations (CC BY-NC-ND 4.0)
if (-not $SkipBootAssets) {
    New-Item -ItemType Directory -Force -Path $assetsDir | Out-Null
    $files = @("LICENSE.md", "intro.mp4", "loop.mp4")
    foreach ($f in $files) {
        $dst = Join-Path $assetsDir $f
        if ((Test-Path $dst) -and ((Get-Item $dst).Length -gt 1024)) {
            continue
        }
        $rawUrl = "https://raw.githubusercontent.com/wynneceles/ai-boot-animations/main/antigravity/assets/$f"
        $cdnUrl = "https://cdn.jsdelivr.net/gh/wynneceles/ai-boot-animations@main/antigravity/assets/$f"
        Write-Host "[Setup] Downloading $f from wynneceles/ai-boot-animations..." -ForegroundColor Cyan
        & curl.exe -L --retry 3 --retry-delay 2 -C - $rawUrl -o $dst
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path $dst) -or (Get-Item $dst).Length -lt 512) {
            Write-Host "[Setup] Retrying $f via jsDelivr CDN..." -ForegroundColor Yellow
            & curl.exe -L --retry 3 --retry-delay 2 $cdnUrl -o $dst
        }
    }
}

# 3. Compile native Windows executable using built-in .NET Framework csc.exe
& (Join-Path $root "build.ps1")
Write-Host ""
Write-Host "[Done] Run Start-AntigravityBeautify.bat or create the desktop shortcut from the panel." -ForegroundColor Green
