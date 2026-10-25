# 按 RID 发布应用，并把对应平台的 crispasr 变体一起放进 tools/crispasr/<rid>/
#
# 用法（仓库根目录执行）：
#   pwsh docs/crispasr-implementation-order/scripts/publish.ps1
#   pwsh docs/crispasr-implementation-order/scripts/publish.ps1 -Runtimes win-x64 -EngineVariant cpu
param(
    [string]$Configuration = 'Release',
    [string[]]$Runtimes = @('win-x64', 'linux-x64', 'osx-arm64', 'osx-x64'),
    [string]$EngineVariant = 'cpu',
    [string]$OutputRoot
)

$ErrorActionPreference = 'Stop'

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = Resolve-Path (Join-Path $scriptDir '..\..\..')
if (-not $OutputRoot) {
    $OutputRoot = Join-Path $repoRoot 'artifacts'
}

$project = Join-Path $repoRoot 'src\Subline.App\Subline.App.csproj'

foreach ($rid in $Runtimes) {
    $out = Join-Path $OutputRoot $rid
    Write-Host "== publish $rid -> $out"

    dotnet publish $project -c $Configuration -r $rid --self-contained true -o $out /nologo
    if ($LASTEXITCODE -ne 0) {
        throw "publish 失败：$rid"
    }

    # 引擎：优先取已安装到仓库 tools/crispasr/<rid>/ 的构建（离线打包时不下载）
    $engineSource = Join-Path $repoRoot "tools\crispasr\$rid"
    if (Test-Path $engineSource) {
        $engineTarget = Join-Path $out "tools\crispasr\$rid"
        New-Item -ItemType Directory -Force $engineTarget | Out-Null

        $variantRoot = if ($EngineVariant -eq 'all') { $engineSource } else { Join-Path $engineSource $EngineVariant }
        if (Test-Path $variantRoot) {
            Copy-Item (Join-Path $variantRoot '*') $engineTarget -Recurse -Force
            if (-not $IsWindows) {
                Get-ChildItem $engineTarget -Filter 'crispasr*' -File |
                    ForEach-Object { chmod +x $_.FullName }
            }
            Write-Host "   引擎已内置：$(Split-Path -Leaf $variantRoot)"
        }
        else {
            Write-Warning "   未找到变体目录 $variantRoot，跳过内置引擎"
        }
    }
    else {
        Write-Warning "   未找到 $engineSource，产物需首次运行时下载引擎"
    }
}

Write-Host "完成，产物位于 $OutputRoot"
