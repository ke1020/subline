<#
.SYNOPSIS
  构建 Windows 便携发布包（自包含 + 内置 GTCRN 语音增强模型，不内置引擎）。

.EXAMPLE
  pwsh scripts/release/release.ps1
  pwsh scripts/release/release.ps1 -Version 0.2.0 -Edition cn
  pwsh scripts/release/release.ps1 -ModelsDir D:\models
#>
[CmdletBinding()]
param(
    # 留空则取 src/Subline.App/Subline.App.csproj 的 <Version>
    [string]$Version,

    [ValidateSet('intl', 'cn')]
    [string]$Edition = 'intl',

    [ValidateSet('win-x64', 'win-arm64')]
    [string]$Runtime = 'win-x64',

    # 内置模型根目录，布局与运行时 models 一致；默认仓库 tools\models
    [string]$ModelsDir,

    [string]$OutputRoot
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
$OutputRoot = [System.IO.Path]::GetFullPath($OutputRoot)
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

# 内置模型：仅 GTCRN 语音增强；其它模型与引擎都不打包。
if (-not $ModelsDir) { $ModelsDir = Join-Path $repoRoot 'tools\models' }
$gtcrnRelative = 'enhance\gtcrn-simple\gtcrn_simple.onnx'
$gtcrn = Join-Path $stage "models\$gtcrnRelative"
$gtcrnSource = Join-Path $ModelsDir $gtcrnRelative
if (-not (Test-Path $gtcrnSource)) {
    $gtcrnSource = Join-Path $repoRoot '.res\gtcrn_simple.onnx'
}
if (Test-Path $gtcrnSource) {
    New-Item -ItemType Directory -Force (Split-Path -Parent $gtcrn) | Out-Null
    Copy-Item $gtcrnSource $gtcrn -Force
    Write-Host "   模型已内置：GTCRN"
}
else {
    Write-Warning "   内置模型不完整，缺少：$gtcrnRelative"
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
