#requires -Version 7.0
<#
  LookView 构建 / 发布脚本（Windows x64，自包含，无需管理员权限、无需 MSVC）。

  用法：
    pwsh ./build.ps1                     # 生成图标与示例图纸 -> 跑测试 -> 发布主程序 + 两个扩展宿主 + 安装程序 -> 生成 zip/exe 到 dist\
    pwsh ./build.ps1 -SkipTests          # 跳过测试
    pwsh ./build.ps1 -NoExtensions       # 仅发布轻量核心（不含扩展包）
    pwsh ./build.ps1 -NoSetup            # 跳过安装程序（不内嵌完整包）
    pwsh ./build.ps1 -Aot                # NativeAOT 精简版（需要安装 MSVC C++ 生成工具）
    pwsh ./build.ps1 -Version 0.3.1      # 覆盖版本号（默认取 Directory.Build.props）

  产物（dist\）：
    LookView-<ver>-win-x64\                    发布目录（可直接运行 LookView.exe）
    LookView-<ver>-win-x64.zip                 完整包（核心 + 离线扩展包 extensions\Raster、extensions\Cad）
    LookView-<ver>-win-x64-core.zip            仅核心（轻量，无扩展包；打开专业格式时提示安装扩展包）
    LookView-extensions-<ver>-win-x64.zip      仅扩展包（解压到程序目录即可补齐专业格式）
    LookView-Setup-<ver>-win-x64.exe           现代安装程序（单文件、自包含、内嵌完整包，含卸载/快捷方式/应用登记）
#>
param(
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64",
    [string]$Version = "",
    [switch]$SkipTests,
    [switch]$NoExtensions,
    [switch]$NoSetup,
    [switch]$Aot
)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
Set-Location $root

# ---- 定位 dotnet（优先使用用户目录安装的 .NET 10 SDK）----
$dotnet = $null
$candidates = @()
if ($env:DOTNET_ROOT) { $candidates += (Join-Path $env:DOTNET_ROOT "dotnet.exe") }
$candidates += (Join-Path $env:USERPROFILE ".dotnet\dotnet.exe")
foreach ($c in $candidates) {
    if (Test-Path -LiteralPath $c) { $dotnet = $c; break }
}
if (-not $dotnet) {
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd) { $dotnet = $cmd.Source }
}
if (-not $dotnet) { throw "未找到 dotnet，请先安装 .NET SDK 10。" }
$dotnetRoot = Split-Path $dotnet -Parent
if (Test-Path -LiteralPath (Join-Path $dotnetRoot "sdk")) { $env:DOTNET_ROOT = $dotnetRoot }
Write-Host "dotnet: $dotnet" -ForegroundColor DarkGray

# ---- 读取版本号 ----
if (-not $Version) {
    [xml]$props = Get-Content -LiteralPath (Join-Path $root "Directory.Build.props") -Raw
    $Version = $props.Project.PropertyGroup.Version | Select-Object -First 1
}
if (-not $Version) { $Version = "0.3.1" }
Write-Host "== LookView $Version ($Configuration / $Runtime) ==" -ForegroundColor Cyan

function Invoke-Publish([string]$Project, [string]$OutDir, [switch]$AotApp) {
    Write-Host "-> publish $Project" -ForegroundColor DarkGray
    $props = @("-p:Version=$Version")
    if ($Aot -and $AotApp) {
        # NativeAOT 只用于主程序（扩展宿主依赖 Magick.NET 动态 Native 库，仍用自包含单文件发布）
        $props += @("-p:PublishAot=true", "-p:StripSymbols=true", "-p:DebugType=none", "-p:DebugSymbols=false")
    } else {
        $props += @(
            "-p:PublishSingleFile=true",
            "-p:EnableCompressionInSingleFile=true",
            "-p:IncludeNativeLibrariesForSelfExtract=true",
            "-p:DebugType=none",
            "-p:DebugSymbols=false"
        )
    }
    & $dotnet publish $Project -c $Configuration -r $Runtime --self-contained true --nologo -v:q @props -o $OutDir
    if ($LASTEXITCODE -ne 0) { throw "publish 失败: $Project" }
}

# ---- 0. 图标（由矢量源 assets\app-icon.svg 生成多尺寸 app.ico / app.png，生成物不入库）----
$iconIco = Join-Path $root "src\LookView.App\Assets\app.ico"
$iconPng = Join-Path $root "src\LookView.App\Assets\app.png"
$iconSvg = Join-Path $root "assets\app-icon.svg"
# Assets 目录可能不存在（app.ico/app.png 不入库），先生成目录再写入图标
New-Item -ItemType Directory -Force -Path (Split-Path $iconIco -Parent) | Out-Null
if ((-not (Test-Path -LiteralPath $iconIco)) -or (-not (Test-Path -LiteralPath $iconPng))) {
    Write-Host "[0/5] 生成应用图标..." -ForegroundColor Cyan
    & $dotnet run --project (Join-Path $root "tools\IconGen\IconGen.csproj") -c Release -- $iconSvg $iconIco $iconPng
    if ($LASTEXITCODE -ne 0) { throw "图标生成失败" }
} else {
    Write-Host "[0/5] 应用图标已存在" -ForegroundColor DarkGray
}
# 安装程序也使用同一套图标（Assets 目录的生成物不入库，由这里同步）
$setupAssets = Join-Path $root "src\LookView.Setup\Assets"
New-Item -ItemType Directory -Force -Path $setupAssets | Out-Null
Copy-Item -LiteralPath $iconIco -Destination (Join-Path $setupAssets "app.ico") -Force
Copy-Item -LiteralPath $iconPng -Destination (Join-Path $setupAssets "app.png") -Force

# ---- 0.5 示例图纸（测试与发布包都需要；缺失时用 CadDemoGen 现场生成，生成物不入库）----
$samplesDir = Join-Path $root "samples"
if ((-not (Test-Path -LiteralPath (Join-Path $samplesDir "demo-floorplan.dwg"))) -or (-not (Test-Path -LiteralPath (Join-Path $samplesDir "demo-floorplan.dxf")))) {
    Write-Host "[0/5] 生成示例图纸..." -ForegroundColor Cyan
    & $dotnet run --project (Join-Path $root "tools\CadDemoGen\CadDemoGen.csproj") -c Release -- $samplesDir
    if ($LASTEXITCODE -ne 0) { throw "示例图纸生成失败" }
}

# ---- 1. 测试 ----
if (-not $SkipTests) {
    Write-Host "[1/5] 运行测试..." -ForegroundColor Cyan
    & $dotnet test (Join-Path $root "tests\LookView.Tests\LookView.Tests.csproj") -c $Configuration --nologo -v:q
    if ($LASTEXITCODE -ne 0) { throw "测试未通过，已中止发布。" }
} else {
    Write-Host "[1/5] 跳过测试" -ForegroundColor DarkGray
}

# ---- 2. 发布 ----
$dist = Join-Path $root "dist"
$stageName = "LookView-$Version-$Runtime"
$stage = Join-Path $dist $stageName
if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }

Write-Host "[2/5] 发布主程序..." -ForegroundColor Cyan
Invoke-Publish (Join-Path $root "src\LookView.App\LookView.App.csproj") $stage -AotApp

if (-not $NoExtensions) {
    Write-Host "[3/5] 发布扩展宿主（Raster / Cad）..." -ForegroundColor Cyan
    $extRoot = Join-Path $stage "extensions"
    Invoke-Publish (Join-Path $root "src\LookView.Extensions.Raster\LookView.Extensions.Raster.csproj") (Join-Path $extRoot "Raster")
    Invoke-Publish (Join-Path $root "src\LookView.Extensions.Cad\LookView.Extensions.Cad.csproj") (Join-Path $extRoot "Cad")
} else {
    Write-Host "[3/5] 跳过扩展包（-NoExtensions）" -ForegroundColor DarkGray
}

# ---- 附带文档与示例 ----
foreach ($f in @("README.md", "LICENSE")) {
    $src = Join-Path $root $f
    if (Test-Path -LiteralPath $src) { Copy-Item -LiteralPath $src -Destination $stage -Force }
}
$samples = Join-Path $root "samples"
if (Test-Path -LiteralPath $samples) {
    Copy-Item -LiteralPath $samples -Destination (Join-Path $stage "samples") -Recurse -Force
}
$docs = Join-Path $root "docs"
if (Test-Path -LiteralPath $docs) {
    Copy-Item -LiteralPath $docs -Destination (Join-Path $stage "docs") -Recurse -Force
}

# ---- 4. 打包 zip ----
Write-Host "[4/5] 打包 zip..." -ForegroundColor Cyan
Get-ChildItem -LiteralPath $dist -Filter "LookView*.zip" -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue
Get-ChildItem -LiteralPath $dist -Filter "LookView-Setup-*.exe" -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue

$fullZip = Join-Path $dist "LookView-$Version-$Runtime.zip"
Compress-Archive -Path $stage -DestinationPath $fullZip -CompressionLevel Optimal -Force

# 仅核心包（不含 extensions）
$coreTmp = Join-Path $dist "_core_tmp"
if (Test-Path -LiteralPath $coreTmp) { Remove-Item -LiteralPath $coreTmp -Recurse -Force }
$coreStage = Join-Path $coreTmp $stageName
New-Item -ItemType Directory -Force -Path $coreStage | Out-Null
Get-ChildItem -LiteralPath $stage | Where-Object { $_.Name -ne "extensions" } | ForEach-Object {
    Copy-Item -LiteralPath $_.FullName -Destination $coreStage -Recurse -Force
}
$coreZip = Join-Path $dist "LookView-$Version-$Runtime-core.zip"
Compress-Archive -Path $coreStage -DestinationPath $coreZip -CompressionLevel Optimal -Force
Remove-Item -LiteralPath $coreTmp -Recurse -Force

# 仅扩展包
$extZip = $null
$extSrc = Join-Path $stage "extensions"
if (Test-Path -LiteralPath $extSrc) {
    $extZip = Join-Path $dist "LookView-extensions-$Version-$Runtime.zip"
    $extTmp = Join-Path $dist "_ext_tmp"
    if (Test-Path -LiteralPath $extTmp) { Remove-Item -LiteralPath $extTmp -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $extTmp | Out-Null
    Copy-Item -LiteralPath $extSrc -Destination (Join-Path $extTmp "extensions") -Recurse -Force
    Compress-Archive -Path (Join-Path $extTmp "extensions") -DestinationPath $extZip -CompressionLevel Optimal -Force
    Remove-Item -LiteralPath $extTmp -Recurse -Force
}

# ---- 5. 安装程序（内嵌完整包 zip，单文件自包含） ----
$setupExe = $null
if (-not $NoSetup) {
    Write-Host "[5/5] 发布安装程序 LookView-Setup（内嵌轻量卸载程序 + 完整包）..." -ForegroundColor Cyan
    $setupProject = Join-Path $root "src\LookView.Setup\LookView.Setup.csproj"

    # 5a. 先发布“仅卸载程序”版本（不含内嵌安装包，体积小得多），安装时释放为 uninstall.exe
    $uninstOut = Join-Path $dist "_uninst_out"
    if (Test-Path -LiteralPath $uninstOut) { Remove-Item -LiteralPath $uninstOut -Recurse -Force }
    & $dotnet publish $setupProject -c $Configuration -r $Runtime --self-contained true --nologo -v:q `
        "-p:Version=$Version" "-p:UninstallOnly=true" `
        "-p:PublishSingleFile=true" "-p:EnableCompressionInSingleFile=true" "-p:IncludeNativeLibrariesForSelfExtract=true" `
        "-p:DebugType=none" "-p:DebugSymbols=false" -o $uninstOut
    if ($LASTEXITCODE -ne 0) { throw "publish 失败: LookView-Uninstall" }
    $builtUninst = Join-Path $uninstOut "LookView-Uninstall.exe"
    if (-not (Test-Path -LiteralPath $builtUninst)) { throw "未找到卸载程序输出: $builtUninst" }
    Write-Host ("      卸载程序 {0:N1} MB" -f ((Get-Item -LiteralPath $builtUninst).Length / 1MB)) -ForegroundColor DarkGray

    # 5b. 发布安装程序：自包含单文件，内嵌完整包 zip + 轻量卸载程序
    $setupOut = Join-Path $dist "_setup_out"
    if (Test-Path -LiteralPath $setupOut) { Remove-Item -LiteralPath $setupOut -Recurse -Force }
    & $dotnet publish $setupProject -c $Configuration -r $Runtime --self-contained true --nologo -v:q `
        "-p:Version=$Version" "-p:PayloadZip=$fullZip" "-p:UninstallerExe=$builtUninst" `
        "-p:PublishSingleFile=true" "-p:EnableCompressionInSingleFile=true" "-p:IncludeNativeLibrariesForSelfExtract=true" `
        "-p:DebugType=none" "-p:DebugSymbols=false" -o $setupOut
    if ($LASTEXITCODE -ne 0) { throw "publish 失败: LookView.Setup" }
    $builtSetup = Join-Path $setupOut "LookView-Setup.exe"
    if (-not (Test-Path -LiteralPath $builtSetup)) { throw "未找到安装程序输出: $builtSetup" }
    $setupExe = Join-Path $dist "LookView-Setup-$Version-$Runtime.exe"
    Copy-Item -LiteralPath $builtSetup -Destination $setupExe -Force
    Remove-Item -LiteralPath $setupOut -Recurse -Force
    Remove-Item -LiteralPath $uninstOut -Recurse -Force
} else {
    Write-Host "[5/5] 跳过安装程序（-NoSetup）" -ForegroundColor DarkGray
}

# ---- 汇总 ----
Write-Host ""
Write-Host "构建完成，产物位于 $dist :" -ForegroundColor Green
Get-ChildItem -LiteralPath $dist -Filter "LookView*" | Where-Object { $_.PSIsContainer -and $_.Name -notlike "_*" } | ForEach-Object {
    $size = (Get-ChildItem -LiteralPath $_.FullName -Recurse -File | Measure-Object -Property Length -Sum).Sum
    "{0,-44} {1,8:N1} MB (目录)" -f $_.Name, ($size / 1MB)
}
foreach ($z in @($fullZip, $coreZip, $extZip, $setupExe)) {
    if ($z -and (Test-Path -LiteralPath $z)) {
        $h = (Get-FileHash -LiteralPath $z -Algorithm SHA256).Hash
        "{0,-44} {1,8:N1} MB  SHA256 {2}" -f (Split-Path $z -Leaf), ((Get-Item -LiteralPath $z).Length / 1MB), $h
    }
}
