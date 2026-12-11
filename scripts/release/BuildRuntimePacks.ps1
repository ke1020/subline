<#
.SYNOPSIS
  按引擎清单下载官方运行时压缩包，转换为应用「引擎离线包」（subline-engine-package），供「导入模型与引擎」使用。

.DESCRIPTION
  应用只认得 EnginePackageService 导出的格式（zip 内含 manifest.json + engine/），
  官方 crispasr / audio.cpp / llama.cpp Release 提供的是「带一层根目录的原始压缩包」（zip / tar.gz），二者不通用。
  本脚本按 src/Subline.Ai/Engine/engines.<id>.json 里声明的下载地址，复刻「安装 → 导出」的落地过程：

    下载主包 → 校验大小 / sha256 → 解压并摊平单层根目录 → 可执行文件上提到包根
    → 逐文件算 sha256 → 打成 subline-engine-package zip。

  产物与 EnginePackageService.ExportAsync 完全同构：导入端只校验 manifest 字段与逐文件 sha256，
  因此不需要改任何应用代码。本脚本只负责「下载 + 转换」，不发布：
    - 产物落在 -SourceDir，可直接用 scripts/release/PublishRuntimePacks.ps1 上传到资产型 Release；
    - 同时输出 catalog-fragment.json（引擎 / RID / 变体 / 版本 / 文件名 / size / sha256）。

  设计约束：
    - 主可执行文件名按「目标 RID」决定：win-* 带 .exe，其余不带。这样在 Windows 上也能打
      Linux / macOS 包（应用内导出只会用当前平台的文件名，跨平台打包只能靠脚本）。
    - 导入端要求 engine/<可执行文件> 位于包根：解压后若可执行文件在子目录（如 audio.cpp 的 bin/），
      整层上提到包根，与 EngineInstaller.HoistExecutable 的行为一致。
    - tar.gz 里的软 / 硬链接落成实体文件：zip 不能保存链接，导入端也不会重建 SONAME；
      解压端按「安装 → 导出」读取链接目标的实际内容。
    - 按清单 size / sha256 校验下载文件；用 -Version 换新构建号时清单哈希失效，跳过校验并告警。
    - 默认遍历 engines.*.json 里全部引擎 / RID / 变体，可用 -Engine / -Rid / -Variant 收窄。
    - 已存在的产物默认不覆盖（-Force）；已下载且校验通过的源包默认复用，不重复下载。
    - 默认直连；-Proxy 指定 HTTP 代理（端口不可达自动回退直连），-GithubMirror 套镜像前缀。

.PARAMETER Engine
  只处理指定引擎（crispasr / audiocpp / llamacpp）。省略表示全部。

.PARAMETER Rid
  只处理指定 RID（如 win-x64、linux-x64、osx-arm64）。省略表示清单里出现的全部。

.PARAMETER Variant
  只处理指定变体（如 cpu、vulkan、metal、cuda13）。省略表示全部。

.PARAMETER Version
  覆盖目标引擎版本（如 0.8.45、b13000）。省略则按清单里的 version。
  指定后会把下载地址与文件名中的旧版本号整体替换为新版本号，并跳过清单 size/sha256 校验（会告警）。

.PARAMETER SourceDir
  离线包输出目录，默认 <仓库>/artifacts/packs（与 PublishRuntimePacks.ps1 默认源目录一致）。

.PARAMETER ManifestDir
  引擎清单目录，默认 <仓库>/src/Subline.Ai/Engine。

.PARAMETER Proxy
  下载使用的 HTTP 代理，默认为空（直连）。传地址（如 http://127.0.0.1:1001）启用；端口不可达时自动回退直连。

.PARAMETER GithubMirror
  把 GitHub 下载地址改写为「镜像前缀 + 原地址」，形如 https://gh-proxy.org/https://github.com/...
  仅改写 github.com / *.githubusercontent.com，非 GitHub 地址不变。

.PARAMETER GithubMirrorPrefix
  镜像前缀，默认 https://gh-proxy.org/。可省略协议或结尾斜杠，脚本会自动补齐。

.PARAMETER WorkDir
  下载与解压的临时目录，默认 %TEMP%\subline-runtime-packs。

.PARAMETER Force
  覆盖已存在的离线包产物。

.PARAMETER KeepIntermediates
  保留解压中间产物（排查用）；默认成功后清理。

.PARAMETER DryRun
  只解析清单并打印处理计划，不下载、不转换。

.EXAMPLE
  # 先演练：看会处理哪些包、来源地址与产物名
  pwsh scripts/release/BuildRuntimePacks.ps1 -DryRun

.EXAMPLE
  # 只做 Windows x64 的 crispasr CPU / Vulkan 与 llama.cpp CPU
  pwsh scripts/release/BuildRuntimePacks.ps1 -Rid win-x64 -Variant cpu,vulkan

.EXAMPLE
  # 经 GitHub 镜像前缀下载（默认 https://gh-proxy.org/）
  pwsh scripts/release/BuildRuntimePacks.ps1 -GithubMirror -Engine crispasr -Rid win-x64

.EXAMPLE
  # 升级到新的 llama.cpp 构建号，全部平台重做
  pwsh scripts/release/BuildRuntimePacks.ps1 -Engine llamacpp -Version b13000 -Force

.EXAMPLE
  # 全量做一遍后，直接发布到资产型 Release
  pwsh scripts/release/BuildRuntimePacks.ps1
  pwsh scripts/release/PublishRuntimePacks.ps1 -Tag packs-2026-12
#>
#Requires -Version 7.2
[CmdletBinding()]
param(
    [string[]]$Engine,

    [string[]]$Rid,

    [string[]]$Variant,

    [string]$Version,

    [string]$SourceDir,

    [string]$ManifestDir,

    [string]$Proxy = '',

    [switch]$GithubMirror,

    [string]$GithubMirrorPrefix = 'https://gh-proxy.org/',

    [string]$WorkDir,

    [switch]$Force,

    [switch]$KeepIntermediates,

    [switch]$DryRun
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

# pwsh -File 会把 "a,b" 当成单个参数传进来，这里统一按逗号拆开，两种调用方式都可用。
function Split-List {
    param([string[]]$Values)

    if (-not $Values) { return @() }
    return @($Values |
            ForEach-Object { $_ -split ',' } |
            ForEach-Object { $_.Trim() } |
            Where-Object { $_ })
}

$Engine = Split-List $Engine
$Rid = Split-List $Rid
$Variant = Split-List $Variant

$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if (-not $ManifestDir) { $ManifestDir = Join-Path $repoRoot 'src/Subline.Ai/Engine' }
if (-not $SourceDir) { $SourceDir = Join-Path $repoRoot 'artifacts/packs' }
if (-not $WorkDir) { $WorkDir = Join-Path ([IO.Path]::GetTempPath()) 'subline-runtime-packs' }

# 与 EnginePackageService 保持一致：清单文件名、payload 前缀、格式标识与版本。
$ManifestName = 'manifest.json'
$EngineFolder = 'engine'
$PackageFormat = 'subline-engine-package'
$PackageFormatVersion = 1

# ---------------------------------------------------------------------------
# 通用小工具
# ---------------------------------------------------------------------------

# StrictMode 下访问不存在的属性会抛错；清单里可选字段用这个安全取值。
function Get-Prop {
    param($Object, [string]$Name, $Default = $null)
    $prop = $Object.PSObject.Properties[$Name]
    if ($null -ne $prop) { return $prop.Value }
    return $Default
}

function Test-PathUnder {
    param([string]$Root, [string]$Path)
    return $Path.StartsWith($Root, [StringComparison]::Ordinal)
}

# 清理只针对脚本自己的临时目录 / 产物：直接走 .NET，避免把上千个小文件扔进回收站，
# 也不会因为系统回收站不可用而中断转换。
function Remove-File {
    param([string]$Path, [switch]$IgnoreErrors)

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return }
    try { [IO.File]::Delete($Path) }
    catch { if (-not $IgnoreErrors) { throw } }
}

function Remove-Directory {
    param([string]$Path, [switch]$IgnoreErrors)

    if (-not (Test-Path -LiteralPath $Path -PathType Container)) { return }
    try { [IO.Directory]::Delete($Path, $true) }
    catch { if (-not $IgnoreErrors) { throw } }
}

# 目标平台上的主可执行文件名：与 EngineSpecs 一致（Windows 带 .exe），与宿主平台无关。
function Get-ExecutableName {
    param([string]$EngineId, [string]$TargetRid)

    $base = switch ($EngineId) {
        'crispasr' { 'crispasr' }
        'audiocpp' { 'audiocpp_server' }
        'llamacpp' { 'llama-server' }
        default { throw "未登记的引擎：$EngineId（请在 Get-ExecutableName 中补上可执行文件名）" }
    }

    if ($TargetRid.StartsWith('win-', [StringComparison]::OrdinalIgnoreCase)) { return "$base.exe" }
    return $base
}

# 规范化镜像前缀：补 http(s):// 与结尾 /，并校验协议。
function Normalize-MirrorPrefix {
    param([string]$Prefix)

    if ([string]::IsNullOrWhiteSpace($Prefix)) { return 'https://gh-proxy.org/' }

    $value = $Prefix.Trim()
    if ($value -notmatch '^https?://') { $value = 'https://' + $value }
    if (-not $value.EndsWith('/')) { $value += '/' }

    try { $uri = [Uri]$value } catch { throw "无效的镜像前缀：$Prefix" }
    if ($uri.Scheme -notin @('http', 'https')) { throw "镜像前缀只支持 http/https：$Prefix" }
    return $value
}

# 只改写 GitHub 的下载地址（github.com / *.githubusercontent.com），形如 {前缀}{原地址}。
# 已带同一前缀的地址不重复拼接；非 GitHub 地址原样返回。
function Add-GithubMirror {
    param([string]$Url, [string]$Prefix)

    if ([string]::IsNullOrWhiteSpace($Url)) { return $Url }
    if ($Url.StartsWith($Prefix, [StringComparison]::OrdinalIgnoreCase)) { return $Url }

    try { $uri = [Uri]$Url } catch { return $Url }
    if ($uri.Scheme -notin @('http', 'https')) { return $Url }

    $isGithub = $uri.Host -eq 'github.com' -or
        $uri.Host.EndsWith('.githubusercontent.com', [StringComparison]::OrdinalIgnoreCase)
    if (-not $isGithub) { return $Url }

    return $Prefix + $Url
}

function Test-ProxyReachable {
    param([string]$ProxyUrl)

    try {
        $uri = [Uri]$ProxyUrl
        $client = [System.Net.Sockets.TcpClient]::new()
        try {
            $task = $client.ConnectAsync($uri.Host, $uri.Port)
            return ($task.Wait(800) -and $client.Connected)
        }
        finally {
            $client.Dispose()
        }
    }
    catch {
        return $false
    }
}

function Resolve-CurlCommand {
    foreach ($name in 'curl.exe', 'curl') {
        $command = Get-Command $name -ErrorAction SilentlyContinue
        if ($command) { return $command.Source }
    }
    throw '找不到 curl，请先安装 curl（Windows 10+ 自带 curl.exe）。'
}

# ---------------------------------------------------------------------------
# 下载与校验
# ---------------------------------------------------------------------------

function Test-FileIntegrity {
    param(
        [string]$Path,
        [long]$ExpectedSize,
        [string]$ExpectedSha256
    )

    $actualSize = (Get-Item -LiteralPath $Path).Length
    if ($ExpectedSize -gt 0 -and $actualSize -ne $ExpectedSize) {
        Write-Warning ("大小不符：{0}（实际 {1}，期望 {2}）" -f (Split-Path -Leaf $Path), $actualSize, $ExpectedSize)
        return $false
    }

    if (-not [string]::IsNullOrWhiteSpace($ExpectedSha256)) {
        $actual = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($actual -ne $ExpectedSha256.Trim().ToLowerInvariant()) {
            Write-Warning ("SHA256 不符：{0}（实际 {1}）" -f (Split-Path -Leaf $Path), $actual)
            return $false
        }
    }

    return $true
}

function Invoke-CurlDownload {
    param([string]$Url, [string]$Destination)

    $partial = "$Destination.part"
    $modes = @()
    if ((Test-Path -LiteralPath $partial) -and ((Get-Item -LiteralPath $partial).Length -gt 0)) {
        $modes += 'resume'
    }
    $modes += 'fresh'

    foreach ($mode in $modes) {
        $curlArgs = @(
            '--location', '--fail', '--retry', '3', '--retry-delay', '2',
            '--connect-timeout', '30', '--output', $partial
        )
        if ($script:useProxy) { $curlArgs += @('--proxy', $script:proxyUrl) }

        if ($mode -eq 'resume') {
            $curlArgs += @('--continue-at', '-')
            Write-Host "    续传：$(Split-Path -Leaf $Destination)" -ForegroundColor DarkGray
        }
        else {
            Remove-File $partial
        }

        $curlArgs += $Url
        & $script:curl @curlArgs
        if ($LASTEXITCODE -eq 0) {
            Move-Item -LiteralPath $partial -Destination $Destination -Force
            return $true
        }
    }

    return $false
}

# 依次尝试候选地址，返回校验通过的本地文件；已存在且校验通过的源包直接复用。
function Get-PackageFile {
    param(
        [string[]]$Urls,
        [string]$FileName,
        [long]$ExpectedSize,
        [string]$ExpectedSha256,
        [bool]$Verify
    )

    $destination = Join-Path $script:downloadDir $FileName

    if (Test-Path -LiteralPath $destination) {
        if (-not $Verify -or (Test-FileIntegrity $destination $ExpectedSize $ExpectedSha256)) {
            Write-Host "    复用已下载：$FileName" -ForegroundColor DarkGray
            return $destination
        }
        Remove-File $destination
    }

    foreach ($url in $Urls) {
        if ([string]::IsNullOrWhiteSpace($url)) { continue }
        Write-Host "    下载：$url" -ForegroundColor Cyan
        if (Invoke-CurlDownload -Url $url -Destination $destination) {
            if (-not $Verify) { return $destination }
            if (Test-FileIntegrity $destination $ExpectedSize $ExpectedSha256) { return $destination }
            Remove-File $destination -IgnoreErrors
        }
        else {
            Write-Warning "下载失败，尝试下一个地址：$url"
        }
    }

    throw "所有下载地址均失败：$FileName"
}

# ---------------------------------------------------------------------------
# 解压 / 合并（跨平台，均限制在目标目录内，遇到越界路径直接跳过）
# ---------------------------------------------------------------------------

function Get-RootWithSeparator {
    param([string]$Path)

    $root = [IO.Path]::GetFullPath($Path)
    if (-not $root.EndsWith([IO.Path]::DirectorySeparatorChar)) {
        $root += [IO.Path]::DirectorySeparatorChar
    }
    return $root
}

function Expand-ZipPackage {
    param([string]$Path, [string]$Destination)

    $root = Get-RootWithSeparator $Destination
    $archive = [System.IO.Compression.ZipFile]::OpenRead($Path)
    try {
        foreach ($entry in $archive.Entries) {
            if ($entry.FullName.EndsWith('/')) { continue }

            $target = [IO.Path]::GetFullPath([IO.Path]::Combine($root, $entry.FullName))
            if (-not (Test-PathUnder $root $target)) { continue }

            $parent = [IO.Path]::GetDirectoryName($target)
            if ($parent) { New-Item -ItemType Directory -Force -Path $parent | Out-Null }

            $input = $entry.Open()
            try {
                $output = [IO.File]::Create($target)
                try { $input.CopyTo($output) } finally { $output.Dispose() }
            }
            finally {
                $input.Dispose()
            }
        }
    }
    finally {
        $archive.Dispose()
    }
}

# 把 tar 里的软 / 硬链接还原成实体文件：zip 不能保存链接，导入端也不会重建 SONAME，
# 而应用内导出读取的是链接目标的内容，这里保持一致。
function Resolve-TarLinks {
    param([string]$Root, $Links)

    if ($Links.Count -eq 0) { return }

    $map = @{}
    foreach ($link in $Links) { $map[$link.Path] = $link }

    function Resolve-FinalLinkTarget {
        param([string]$Path, [int]$Depth)

        if ($Depth -gt 32) { return $null }
        $link = $map[$Path]
        if (-not $link) { return $Path }

        $baseDir = if ($link.Hard) { $Root } else { [IO.Path]::GetDirectoryName($Path) }
        $next = [IO.Path]::GetFullPath([IO.Path]::Combine($baseDir, $link.Link))
        if (-not (Test-PathUnder $Root $next)) { return $null }
        return Resolve-FinalLinkTarget -Path $next -Depth ($Depth + 1)
    }

    foreach ($link in $Links) {
        $final = Resolve-FinalLinkTarget -Path $link.Path -Depth 0
        if (-not $final -or $final -eq $link.Path -or -not (Test-Path -LiteralPath $final -PathType Leaf)) {
            Write-Warning "跳过无法还原的链接：$([IO.Path]::GetRelativePath($Root, $link.Path))"
            continue
        }

        $parent = [IO.Path]::GetDirectoryName($link.Path)
        if ($parent) { New-Item -ItemType Directory -Force -Path $parent | Out-Null }
        Copy-Item -LiteralPath $final -Destination $link.Path -Force
    }
}

function Expand-TarGzPackage {
    param([string]$Path, [string]$Destination)

    $root = Get-RootWithSeparator $Destination
    $links = [System.Collections.Generic.List[object]]::new()

    $file = [IO.File]::OpenRead($Path)
    try {
        $gzip = [System.IO.Compression.GZipStream]::new($file, [System.IO.Compression.CompressionMode]::Decompress)
        try {
            $reader = [System.Formats.Tar.TarReader]::new($gzip)
            try {
                while ($null -ne ($entry = $reader.GetNextEntry())) {
                    $name = $entry.Name
                    if ([string]::IsNullOrEmpty($name)) { continue }

                    $target = [IO.Path]::GetFullPath([IO.Path]::Combine($root, $name))
                    if (-not (Test-PathUnder $root $target)) { continue }

                    $type = $entry.EntryType
                    if ($type -eq [System.Formats.Tar.TarEntryType]::Directory) {
                        New-Item -ItemType Directory -Force -Path $target | Out-Null
                    }
                    elseif ($type -eq [System.Formats.Tar.TarEntryType]::RegularFile -or
                        $type -eq [System.Formats.Tar.TarEntryType]::V7RegularFile) {
                        $parent = [IO.Path]::GetDirectoryName($target)
                        if ($parent) { New-Item -ItemType Directory -Force -Path $parent | Out-Null }
                        $entry.ExtractToFile($target, $true)
                    }
                    elseif ($type -eq [System.Formats.Tar.TarEntryType]::SymbolicLink -or
                        $type -eq [System.Formats.Tar.TarEntryType]::HardLink) {
                        $links.Add([pscustomobject]@{
                            Path = $target
                            Link = [string]$entry.LinkName
                            Hard = ($type -eq [System.Formats.Tar.TarEntryType]::HardLink)
                        })
                    }
                }
            }
            finally {
                $reader.Dispose()
            }
        }
        finally {
            $gzip.Dispose()
        }
    }
    finally {
        $file.Dispose()
    }

    Resolve-TarLinks -Root $root -Links $links
}

function Expand-Package {
    param([string]$Path, [string]$Format, [string]$Destination)

    New-Item -ItemType Directory -Force -Path $Destination | Out-Null
    if ([string]::Equals($Format, 'tar.gz', [StringComparison]::OrdinalIgnoreCase)) {
        Expand-TarGzPackage -Path $Path -Destination $Destination
    }
    else {
        Expand-ZipPackage -Path $Path -Destination $Destination
    }
    Merge-FlattenSingleRoot -Destination $Destination
}

# 去掉发行包自带的一层根目录（如 llama-b12182/）：仅当恰好只有一个子目录、且无其它文件时上移。
function Merge-FlattenSingleRoot {
    param([string]$Destination)

    $entries = @(Get-ChildItem -LiteralPath $Destination -Force)
    if ($entries.Count -ne 1 -or -not $entries[0].PSIsContainer) { return }

    $root = $entries[0].FullName
    foreach ($child in @(Get-ChildItem -LiteralPath $root -Force)) {
        Move-Item -LiteralPath $child.FullName -Destination (Join-Path $Destination $child.Name) -Force
    }
    Remove-Directory $root
}

# 与 EngineInstaller.HoistExecutable 一致：可执行文件在子目录时把该层内容整体上提到包根。
# 导入端只认 engine/<可执行文件>，上提失败必须让打包直接失败，而不是产出一个装不上的包。
function Move-ExecutableToRoot {
    param([string]$Destination, [string]$Executable)

    $direct = Join-Path $Destination $Executable
    if (Test-Path -LiteralPath $direct -PathType Leaf) { return }

    $found = Get-ChildItem -LiteralPath $Destination -Recurse -File -Filter $Executable |
        Select-Object -First 1
    if (-not $found) {
        throw "包内未找到可执行文件 $Executable，导入端会拒绝该包"
    }

    $sourceDir = $found.DirectoryName
    if ([string]::Equals($sourceDir, [IO.Path]::GetFullPath($Destination), [StringComparison]::OrdinalIgnoreCase)) {
        return
    }

    foreach ($item in @(Get-ChildItem -LiteralPath $sourceDir -File)) {
        Move-Item -LiteralPath $item.FullName -Destination (Join-Path $Destination $item.Name) -Force
    }

    foreach ($item in @(Get-ChildItem -LiteralPath $sourceDir -Directory)) {
        $target = Join-Path $Destination $item.Name
        Remove-Directory $target
        Move-Item -LiteralPath $item.FullName -Destination $target -Force
    }

    Remove-Directory $sourceDir
}

# ---------------------------------------------------------------------------
# 打包成 subline-engine-package
# ---------------------------------------------------------------------------

function New-EnginePackage {
    param(
        [string]$Staging,
        [string]$OutputPath,
        [string]$EngineId,
        [string]$TargetRid,
        [string]$Variant,
        [string]$Executable,
        [string]$VersionText
    )

    $entries = @(
        Get-ChildItem -LiteralPath $Staging -Recurse -File |
            ForEach-Object {
                $relative = [IO.Path]::GetRelativePath($Staging, $_.FullName).Replace('\', '/')
                [pscustomobject]@{
                    FullName = $_.FullName
                    Relative = $relative
                    Size     = [long]$_.Length
                }
            } |
            Sort-Object Relative
    )

    if ($entries.Count -eq 0) { throw "暂存目录为空，无法打包：$Staging" }

    $tempPath = "$OutputPath.tmp"
    Remove-File $tempPath

    $files = @()
    $archive = [System.IO.Compression.ZipFile]::Open($tempPath, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        # 1) engine/ 下的运行时文件：与 EnginePackageService 导出一致，不再压缩（引擎包本身已压缩）。
        foreach ($item in $entries) {
            $archivePath = "$EngineFolder/$($item.Relative)"
            $entry = $archive.CreateEntry($archivePath, [System.IO.Compression.CompressionLevel]::NoCompression)
            $entryStream = $entry.Open()
            try {
                $source = [IO.File]::OpenRead($item.FullName)
                try {
                    $hash = [System.Security.Cryptography.IncrementalHash]::CreateHash(
                        [System.Security.Cryptography.HashAlgorithmName]::SHA256)
                    try {
                        $buffer = [byte[]]::new(64 * 1024)
                        while (($read = $source.Read($buffer, 0, $buffer.Length)) -gt 0) {
                            $hash.AppendData($buffer, 0, $read)
                            $entryStream.Write($buffer, 0, $read)
                        }
                        $sha = [Convert]::ToHexString($hash.GetHashAndReset()).ToLowerInvariant()
                    }
                    finally {
                        $hash.Dispose()
                    }
                }
                finally {
                    $source.Dispose()
                }
            }
            finally {
                $entryStream.Dispose()
            }

            $files += [ordered]@{ path = $archivePath; size = $item.Size; sha256 = $sha }
        }

        # 2) 清单 manifest.json：字段、顺序与 EnginePackageManifest 一致，导入端按 camelCase 反序列化。
        $manifest = [ordered]@{
            format         = $PackageFormat
            version        = $PackageFormatVersion
            createdUtc     = [DateTimeOffset]::UtcNow.ToString('O')
            engineId       = $EngineId
            rid            = $TargetRid
            variant        = $Variant
            executableName = $Executable
            versionText    = $VersionText
            files          = $files
        }

        $manifestEntry = $archive.CreateEntry($ManifestName, [System.IO.Compression.CompressionLevel]::Optimal)
        $manifestStream = $manifestEntry.Open()
        try {
            $bytes = [Text.UTF8Encoding]::new($false).GetBytes(($manifest | ConvertTo-Json -Depth 10))
            $manifestStream.Write($bytes, 0, $bytes.Length)
        }
        finally {
            $manifestStream.Dispose()
        }
    }
    finally {
        $archive.Dispose()
    }

    Move-Item -LiteralPath $tempPath -Destination $OutputPath -Force
}

# 结构自检：导入端会逐项校验这些字段，打包后先自己验一遍，避免发布出去才发现装不上。
function Test-EnginePackage {
    param(
        [string]$Path,
        [string]$EngineId,
        [string]$TargetRid,
        [string]$Variant,
        [string]$Executable
    )

    $archive = [System.IO.Compression.ZipFile]::OpenRead($Path)
    try {
        $manifestEntry = $archive.GetEntry($ManifestName)
        if (-not $manifestEntry) { throw "包内缺少 $ManifestName：$Path" }

        $reader = [IO.StreamReader]::new($manifestEntry.Open(), [Text.Encoding]::UTF8)
        try {
            $manifest = $reader.ReadToEnd() | ConvertFrom-Json
        }
        finally {
            $reader.Dispose()
        }

        if ([string](Get-Prop $manifest 'format' '') -ne $PackageFormat) {
            throw "包格式标识不符：$([string](Get-Prop $manifest 'format' ''))"
        }
        if ([int](Get-Prop $manifest 'version' 0) -ne $PackageFormatVersion) {
            throw "包格式版本不符：$([string](Get-Prop $manifest 'version' ''))"
        }
        if ([string](Get-Prop $manifest 'engineId' '') -ne $EngineId) {
            throw "包内引擎 id 不符：$([string](Get-Prop $manifest 'engineId' ''))"
        }
        if ([string](Get-Prop $manifest 'rid' '') -ne $TargetRid) {
            throw "包内 RID 不符：$([string](Get-Prop $manifest 'rid' ''))"
        }
        if ([string](Get-Prop $manifest 'variant' '') -ne $Variant) {
            throw "包内变体不符：$([string](Get-Prop $manifest 'variant' ''))"
        }
        if ([string](Get-Prop $manifest 'executableName' '') -ne $Executable) {
            throw "包内可执行文件名不符：$([string](Get-Prop $manifest 'executableName' ''))"
        }

        $files = @(Get-Prop $manifest 'files' @())
        if ($files.Count -eq 0) { throw '包内没有文件清单' }

        $executablePath = "$EngineFolder/$Executable"
        if (-not ($files | Where-Object { [string]$_.path -eq $executablePath })) {
            throw "包内缺少可执行文件：$executablePath"
        }

        foreach ($file in $files) {
            $entry = $archive.GetEntry([string]$file.path)
            if (-not $entry) { throw "包内缺少文件：$($file.path)" }
            if ($entry.Length -ne [long]$file.size) { throw "包内文件大小不符：$($file.path)" }
        }
    }
    finally {
        $archive.Dispose()
    }
}

# ---------------------------------------------------------------------------
# 主流程
# ---------------------------------------------------------------------------

if (-not (Test-Path -LiteralPath $ManifestDir)) {
    throw "找不到引擎清单目录：$ManifestDir"
}

$manifestFiles = @(Get-ChildItem -LiteralPath $ManifestDir -Filter 'engines.*.json' -File | Sort-Object Name)
if ($manifestFiles.Count -eq 0) {
    throw "引擎清单目录下没有 engines.*.json：$ManifestDir"
}

if ($Engine) {
    $known = @($manifestFiles | ForEach-Object { $_.Name -replace '^engines\.', '' -replace '\.json$', '' })
    $unknown = @($Engine | Where-Object { $known -notcontains $_ })
    if ($unknown.Count -gt 0) {
        throw "未知引擎：$($unknown -join '、')。可选：$($known -join '、')"
    }
    $manifestFiles = @($manifestFiles | Where-Object {
            $Engine -contains ($_.Name -replace '^engines\.', '' -replace '\.json$', '')
        })
}

$useMirror = [bool]$GithubMirror
$mirrorPrefix = 'https://gh-proxy.org/'
if ($useMirror) {
    $mirrorPrefix = Normalize-MirrorPrefix $GithubMirrorPrefix
}

# 解析处理计划
$plan = @()
foreach ($manifestFile in $manifestFiles) {
    $engineId = $manifestFile.Name -replace '^engines\.', '' -replace '\.json$', ''
    $document = Get-Content -LiteralPath $manifestFile.FullName -Raw | ConvertFrom-Json

    $oldVersion = [string](Get-Prop $document 'version' '')
    if ([string]::IsNullOrWhiteSpace($oldVersion)) { throw "清单缺少 version：$($manifestFile.Name)" }

    $baseUrl = [string](Get-Prop $document 'baseUrl' '')
    if ([string]::IsNullOrWhiteSpace($baseUrl)) {
        Write-Warning "清单未配置 baseUrl，跳过：$($manifestFile.Name)"
        continue
    }

    $targetVersion = if ($Version) { $Version } else { $oldVersion }

    $assets = Get-Prop $document 'assets' $null
    if ($null -eq $assets) { continue }

    foreach ($ridProperty in $assets.PSObject.Properties) {
        $targetRid = $ridProperty.Name
        if ($Rid -and ($Rid -notcontains $targetRid)) { continue }

        $executable = Get-ExecutableName -EngineId $engineId -TargetRid $targetRid

        foreach ($asset in @($ridProperty.Value)) {
            $packageVariant = [string](Get-Prop $asset 'variant' 'default')
            if ([string]::IsNullOrWhiteSpace($packageVariant)) { $packageVariant = 'default' }
            if ($Variant -and ($Variant -notcontains $packageVariant)) { continue }

            $sourceFile = [string](Get-Prop $asset 'file' '')
            if ([string]::IsNullOrWhiteSpace($sourceFile)) { continue }

            # 换构建号时，官方资产名里的旧版本号（如 audio-v0.9.4-bin-…）也要一起替换。
            if ($targetVersion -ne $oldVersion) {
                $sourceFile = $sourceFile.Replace($oldVersion, $targetVersion)
            }

            $url = $baseUrl.Replace('{version}', $targetVersion).Replace('{file}', $sourceFile)
            if ($url -notmatch '^https?://') {
                throw "下载地址不是 http(s)：$url（$($manifestFile.Name) / $targetRid / $packageVariant）"
            }
            if ($useMirror) { $url = Add-GithubMirror -Url $url -Prefix $mirrorPrefix }

            $format = [string](Get-Prop $asset 'archive' 'zip')
            if ([string]::IsNullOrWhiteSpace($format)) {
                $format = if ($sourceFile.EndsWith('.tar.gz', [StringComparison]::OrdinalIgnoreCase)) { 'tar.gz' } else { 'zip' }
            }

            $outputName = '{0}-{1}-{2}-{3}.zip' -f $engineId, $targetRid, $packageVariant, $targetVersion

            $plan += [pscustomobject]@{
                EngineId   = $engineId
                Rid        = $targetRid
                Variant    = $packageVariant
                OldVersion = $oldVersion
                Version    = $targetVersion
                Format     = $format
                SourceFile = $sourceFile
                Url        = $url
                Size       = [long](Get-Prop $asset 'size' 0)
                Sha256     = [string](Get-Prop $asset 'sha256' '')
                Executable = $executable
                OutputName = $outputName
                OutputPath = (Join-Path $SourceDir $outputName)
            }
        }
    }
}

if ($plan.Count -eq 0) {
    throw '没有匹配的引擎包（检查 -Engine / -Rid / -Variant 过滤条件）。'
}

Write-Host ''
Write-Host ("处理计划：{0} 个运行时包" -f $plan.Count) -ForegroundColor Cyan
$plan | Format-Table `
    @{ n = '产物'; e = { $_.OutputName } },
    @{ n = '引擎'; e = { $_.EngineId } },
    @{ n = 'RID'; e = { $_.Rid } },
    @{ n = '变体'; e = { $_.Variant } },
    @{ n = '版本'; e = { $_.Version } },
    @{ n = '格式'; e = { $_.Format } } -AutoSize | Out-String -Width 200 | Write-Host

if ($DryRun) {
    Write-Host ''
    Write-Host '来源地址：' -ForegroundColor Cyan
    foreach ($item in $plan) {
        Write-Host ("  {0}" -f $item.OutputName) -ForegroundColor DarkGray
        Write-Host ("    {0}" -f $item.Url) -ForegroundColor DarkGray
    }
    Write-Host ''
    Write-Host 'DryRun：只打印计划，不下载、不转换。' -ForegroundColor Yellow
    return
}

# 代理：端口可达再用；连不上就回退直连，避免整段卡在握手。
$script:useProxy = $false
$script:proxyUrl = $Proxy
if ($Proxy) {
    if (Test-ProxyReachable $Proxy) {
        $script:useProxy = $true
        Write-Host "启用代理：$Proxy" -ForegroundColor Cyan
    }
    else {
        Write-Warning "代理 $Proxy 不可达，本次改为直连"
    }
}
if ($useMirror) {
    Write-Host "启用 GitHub 镜像前缀：$mirrorPrefix" -ForegroundColor Cyan
}

$script:curl = Resolve-CurlCommand

New-Item -ItemType Directory -Force -Path $SourceDir | Out-Null
New-Item -ItemType Directory -Force -Path $WorkDir | Out-Null
$script:downloadDir = Join-Path $WorkDir 'downloads'
$extractRoot = Join-Path $WorkDir 'extract'
New-Item -ItemType Directory -Force -Path $script:downloadDir | Out-Null

$results = @()
$skipped = @()

foreach ($item in $plan) {
    Write-Host ''
    Write-Host ("== {0} ==" -f $item.OutputName) -ForegroundColor Cyan

    if ((Test-Path -LiteralPath $item.OutputPath) -and -not $Force) {
        Write-Host "  已存在，跳过（加 -Force 覆盖）：$($item.OutputPath)" -ForegroundColor Yellow
        $skipped += $item
        continue
    }

    # 清单版本与目标一致时校验下载文件；换了构建号则清单哈希失效，跳过并告警。
    $verify = ($item.Version -eq $item.OldVersion)
    if (-not $verify) {
        Write-Warning "目标版本 $($item.Version) 与清单版本 $($item.OldVersion) 不同，清单 size/sha256 将不再校验下载文件。"
    }

    $staging = Join-Path $extractRoot ('{0}-{1}-{2}' -f $item.EngineId, $item.Rid, $item.Variant)
    Remove-Directory $staging

    try {
        $sourceFile = Get-PackageFile -Urls @($item.Url) -FileName $item.SourceFile `
            -ExpectedSize $item.Size -ExpectedSha256 $item.Sha256 -Verify $verify

        Expand-Package -Path $sourceFile -Format $item.Format -Destination $staging
        Move-ExecutableToRoot -Destination $staging -Executable $item.Executable

        if ((Test-Path -LiteralPath $item.OutputPath) -and $Force) {
            Remove-File $item.OutputPath
        }

        New-EnginePackage -Staging $staging -OutputPath $item.OutputPath `
            -EngineId $item.EngineId -TargetRid $item.Rid -Variant $item.Variant `
            -Executable $item.Executable -VersionText $item.Version

        Test-EnginePackage -Path $item.OutputPath -EngineId $item.EngineId `
            -TargetRid $item.Rid -Variant $item.Variant -Executable $item.Executable

        $size = (Get-Item -LiteralPath $item.OutputPath).Length
        $sha = (Get-FileHash -LiteralPath $item.OutputPath -Algorithm SHA256).Hash.ToLowerInvariant()

        $results += [pscustomobject]@{
            FileName  = $item.OutputName
            EngineId  = $item.EngineId
            Rid       = $item.Rid
            Variant   = $item.Variant
            Version   = $item.Version
            Size      = $size
            Sha256    = $sha
            Path      = $item.OutputPath
        }

        Write-Host ("  完成：{0}（{1:N1} MiB）" -f $item.OutputName, ($size / 1MB)) -ForegroundColor Green
    }
    finally {
        if (-not $KeepIntermediates) { Remove-Directory $staging -IgnoreErrors }
    }
}

if ($results.Count -eq 0) {
    Write-Host ''
    Write-Host '没有生成任何新产物（可能都已存在且未加 -Force）。' -ForegroundColor Yellow
    return
}

# 发布用清单（不含 urls：发布后由下游/文档决定具体下载地址）
$fragment = @($results | ForEach-Object {
        [ordered]@{
            engineId = $_.EngineId
            rid      = $_.Rid
            variant  = $_.Variant
            version  = $_.Version
            path     = $_.FileName
            size     = $_.Size
            sha256   = $_.Sha256
            format   = 'zip'
        }
    })
$fragmentPath = Join-Path $WorkDir 'catalog-fragment.json'
$fragment | ConvertTo-Json -Depth 5 -AsArray | Set-Content -LiteralPath $fragmentPath -Encoding utf8

Write-Host ''
Write-Host ("已生成 {0} 个引擎离线包 → {1}" -f $results.Count, $SourceDir) -ForegroundColor Green
$results | Sort-Object FileName | Format-Table `
    @{ n = '文件'; e = { $_.FileName } },
    @{ n = 'MiB'; e = { [math]::Round($_.Size / 1MB, 1) } },
    @{ n = 'sha256'; e = { $_.Sha256 } } -AutoSize | Out-String -Width 200 | Write-Host

if ($skipped.Count -gt 0) {
    Write-Host ("已跳过 {0} 个已存在的产物（加 -Force 覆盖）。" -f $skipped.Count) -ForegroundColor Yellow
}

Write-Host "发布用清单：$fragmentPath" -ForegroundColor Cyan
Get-Content -LiteralPath $fragmentPath | Write-Host

Write-Host ''
Write-Host '下一步：' -ForegroundColor Cyan
Write-Host '  1) 用 scripts/release/PublishRuntimePacks.ps1 -Tag packs-2026-12 上传到资产型 Release（离线导入包）。'
Write-Host '  2) 这些是离线导入包，不要写进 engines.*.json 的 baseUrl（在线安装只认官方原始包）。'
