<#
.SYNOPSIS
  构建 Windows 便携发布包（自包含 + 可选内置 crispasr 引擎）。

.EXAMPLE
  pwsh scripts/release/release.ps1
  pwsh scripts/release/release.ps1 -Version 0.2.0 -Edition cn
  pwsh scripts/release/release.ps1 -EngineVariant none
  pwsh scripts/release/release.ps1 -EngineDir D:\build\engine\win-x64
#>
[CmdletBinding()]
param(
    # 留空则取 src/Subline.App/Subline.App.csproj 的 <Version>
    [string]$Version,

    [ValidateSet('intl', 'cn')]
    [string]$Edition = 'intl',

    [ValidateSet('win-x64', 'win-arm64')]
    [string]$Runtime = 'win-x64',

    # cpu / cuda / vulkan / all / none；none 表示不内置引擎
    [string]$EngineVariant = 'cpu',

    # 引擎根目录，内含 <variant>/；默认 tools/crispasr/<rid>
    [string]$EngineDir,

    [string]$OutputRoot,

    [switch]$SkipEngine
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$project = Join-Path $repoRoot 'src\Subline.App\Subline.App.csproj'

if (-not $Version) {
    $match = [regex]::Match((Get-Content -Raw $project), '<Version>([^<]+)</Version>')
    if (-not $match.Success) { throw "无法从 $project 读取 <Version>" }
    $Version = $match.Groups[1].Value.Trim()
}
if ($Version -notmatch '^\d+\.\d+\.\d+$') {
    throw "版本号必须是 X.Y.Z：$Version"
}

if (-not $OutputRoot) { $OutputRoot = Join-Path $repoRoot 'artifacts' }
$stage = Join-Path $OutputRoot "stage\$Runtime-$Edition"
$outDir = Join-Path $OutputRoot 'win'

Write-Host "== 发布 Subline $Version（$Edition / $Runtime）"
Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $stage | Out-Null

$publishArgs = @(
    'publish', $project,
    '-c', 'Release',
    '-r', $Runtime,
    '--self-contained', 'true',
    '-o', $stage,
    "-p:SublineEdition=$Edition",
    "-p:Version=$Version",
    '-p:DebugType=None',
    '-p:DebugSymbols=false',
    '-v', 'minimal'
)
& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { throw "dotnet publish 失败：$Runtime" }

# 发布包必须带许可与第三方声明，缺一不可。
foreach ($name in 'LICENSE', 'NOTICE', 'THIRD-PARTY-NOTICES.txt') {
    if (-not (Test-Path (Join-Path $stage $name))) {
        throw "发布产物缺少 $name（许可合规检查失败）"
    }
}
if (-not (Test-Path (Join-Path $stage 'licenses'))) {
    throw "发布产物缺少 licenses/（许可合规检查失败）"
}
if (-not (Test-Path (Join-Path $stage 'Subline.exe'))) {
    throw "发布产物缺少 Subline.exe"
}

if (-not $SkipEngine -and $EngineVariant -ne 'none') {
    if (-not $EngineDir) { $EngineDir = Join-Path $repoRoot "tools\crispasr\$Runtime" }
    if (Test-Path $EngineDir) {
        $engineTarget = Join-Path $stage "tools\crispasr\$Runtime"
        New-Item -ItemType Directory -Force $engineTarget | Out-Null
        if ($EngineVariant -eq 'all') {
            Copy-Item (Join-Path $EngineDir '*') $engineTarget -Recurse -Force
            Write-Host "   引擎已内置：全部变体"
        }
        elseif (Test-Path (Join-Path $EngineDir $EngineVariant)) {
            Copy-Item (Join-Path $EngineDir $EngineVariant) $engineTarget -Recurse -Force
            Write-Host "   引擎已内置：$EngineVariant"
        }
        else {
            Write-Warning "   未找到变体目录 $(Join-Path $EngineDir $EngineVariant)，跳过内置引擎"
        }
    }
    else {
        Write-Warning "   未找到 $EngineDir，产物需首次运行时下载引擎"
    }
}

New-Item -ItemType Directory -Force $outDir | Out-Null
$zip = Join-Path $outDir "Subline-$Version-$Edition-$Runtime.zip"
Remove-Item $zip -Force -ErrorAction SilentlyContinue

$tar = Get-Command tar.exe -ErrorAction SilentlyContinue
if ($tar) {
    & tar.exe -a -c -f $zip -C $stage .
    if ($LASTEXITCODE -ne 0) { throw "打包失败：$zip" }
}
else {
    Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip -CompressionLevel Optimal
}

$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $zip).Hash.ToLowerInvariant()
"$hash  $(Split-Path -Leaf $zip)" | Set-Content -Encoding ascii "$zip.sha256"

Write-Host "完成：$zip"
Write-Host "校验：$zip.sha256"
