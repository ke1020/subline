<#
.SYNOPSIS
  把本地生成的引擎运行时离线包发布到 GitHub Release（资产型 tag，只增不改）。

.DESCRIPTION
  用 BuildRuntimePacks.ps1 生成的 zip 放在本地目录后，用本脚本一次性完成：
  计算 sha256 → 创建或追加 Release → 输出 catalog/packs.json 片段（不生成校验和文件）。
  Release 正文默认带「应用与离线包获取」说明（英文在前、中文折叠）；
  对已存在的 Release 再次运行时会同步刷新该说明。

  设计约束：
    - tag 不能以 v 开头：'v*' 会触发版本打包工作流（.github/workflows/release.yml），
      且资产型 Release 不应抢占 latest。
    - 默认以 pre-release 发布，避免 releases/latest/download/update.json 失效。
    - 默认只增不改：同名资产已存在时报错退出，防止破坏已发布包的 size / sha256
      与已安装用户的校验。确需覆盖时显式加 -AllowOverwrite。
    - 单个资产不得超过 2 GiB（GitHub Release 硬限制），超限文件自动跳过并提示。
    - 默认 3 路并行上传（REST API + 流式发送），上传期间实时显示已传大小、实时 / 平均速率与剩余时间。
    - 与代码完全独立：追加资产不会改动任何 commit，也不会触发 CI。

.PARAMETER Tag
  资产 tag，如 packs-2026-12。Release 不存在则创建，存在则追加。

.PARAMETER SourceDir
  离线包所在目录，默认 <仓库>/artifacts/packs（与 BuildRuntimePacks.ps1 默认输出目录一致）。

.PARAMETER Title
  Release 标题，默认使用 tag。

.PARAMETER NotesFile
  发布说明 Markdown 文件；省略时用内置说明（含应用下载与离线包导入指引）。

.PARAMETER Exclude
  要跳过的文件名通配符，如 -Exclude 'audiocpp-*'。可传多个。

.PARAMETER Repo
  owner/name，省略则从 git remote github 推断（其次 origin）。

.PARAMETER Proxy
  上传使用的 HTTP 代理，默认 http://127.0.0.1:1001（跨境直连 GitHub 通常只有 1-3 MB/s）。
  代理端口不可达时自动回退直连；传 -Proxy '' 可强制直连。

.PARAMETER Prerelease
  是否发布为 pre-release，默认 true。改为 false 会让它成为 releases/latest，破坏更新检查。

.PARAMETER Parallel
  并行上传的连接数，默认 3（范围 1-8）。1 表示完全串行（仍有实时进度）。

.PARAMETER AllowOverwrite
  允许覆盖同名资产（会破坏已发布哈希，慎用）。

.PARAMETER DryRun
  只计算哈希、检查冲突并输出计划与 catalog 片段，不上传。

.EXAMPLE
  # 先演练：看会传哪些、校验和是多少
  pwsh scripts/release/PublishRuntimePacks.ps1 -Tag packs-2026-12 -DryRun

.EXAMPLE
  # 正式发布（跳过 audio.cpp 包）
  pwsh scripts/release/PublishRuntimePacks.ps1 -Tag packs-2026-12 -Exclude 'audiocpp-*'

.EXAMPLE
  # 以后追加新构建：同一个 tag 再跑一次即可，只会上传新增文件
  pwsh scripts/release/PublishRuntimePacks.ps1 -Tag packs-2026-12
#>
#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true, Position = 0)]
    [string]$Tag,

    [string]$SourceDir,

    [string]$Title,

    [string]$NotesFile,

    [string[]]$Exclude = @(),

    [string]$Repo,

    [string]$Proxy = 'http://127.0.0.1:1001',

    [bool]$Prerelease = $true,

    [ValidateRange(1, 8)]
    [int]$Parallel = 3,

    [switch]$AllowOverwrite,

    [switch]$DryRun
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

# pwsh -File 会把 "a*,b*" 当成单个参数传进来，这里统一按逗号拆开，两种调用方式都可用。
$Exclude = @($Exclude |
        ForEach-Object { $_ -split ',' } |
        ForEach-Object { $_.Trim() } |
        Where-Object { $_ })

$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if (-not $SourceDir) { $SourceDir = Join-Path $repoRoot 'artifacts/packs' }

# GitHub Release 单资产上限：2 GiB
$AssetLimit = 2GB

function Test-ProxyReachable {
    param([string]$ProxyUrl)

    $uri = [Uri]$ProxyUrl
    $client = [System.Net.Sockets.TcpClient]::new()
    try {
        $task = $client.ConnectAsync($uri.Host, $uri.Port)
        return ($task.Wait(800) -and $client.Connected)
    }
    catch {
        return $false
    }
    finally {
        $client.Dispose()
    }
}

# 默认走本机代理：gh 与 curl 都读取 HTTP(S)_PROXY；端口或链路不通时回退直连，避免整段卡死。
if ($Proxy) {
    if (Test-ProxyReachable $Proxy) {
        $savedHttp = $env:HTTP_PROXY
        $savedHttps = $env:HTTPS_PROXY
        $env:HTTP_PROXY = $Proxy
        $env:HTTPS_PROXY = $Proxy

        # 端口通不代表链路通：真连一次 GitHub，TLS 抖动时直接回退，别让后续命令全部失败
        $probe = & curl.exe -sS -o NUL -w '%{http_code}' --max-time 15 'https://api.github.com' 2>$null
        if ($LASTEXITCODE -ne 0 -or $probe -ne '200') {
            Write-Warning "代理 $Proxy 连不上 GitHub（HTTP $probe），本次改为直连"
            $env:HTTP_PROXY = $savedHttp
            $env:HTTPS_PROXY = $savedHttps
        }
        else {
            Write-Host "已启用代理：$Proxy" -ForegroundColor Cyan
        }
    }
    else {
        Write-Warning "代理 $Proxy 不可达，本次改为直连"
    }
}

function Resolve-GhCommand {
    $command = Get-Command gh -ErrorAction SilentlyContinue
    if ($command) { return $command.Source }

    $fallback = 'C:\Program Files\GitHub CLI\gh.exe'
    if (Test-Path -LiteralPath $fallback) { return $fallback }

    throw '找不到 gh CLI，请先安装：winget install --id GitHub.cli -e'
}

if ($Tag -like 'v*') {
    throw "tag '$Tag' 以 v 开头会触发版本打包工作流，请改用 packs- 或 assets- 前缀"
}

$gh = Resolve-GhCommand

# 用 token 判断登录状态：gh auth status 会联网校验，代理抖动时容易误判为「未登录」
$token = & $gh auth token 2>$null
if (-not $token) {
    throw '未登录 GitHub，请先运行：gh auth login'
}
$token = $token.Trim()

if (-not $Repo) {
    $remote = (git remote get-url github 2>$null)
    if ($LASTEXITCODE -ne 0 -or -not $remote) {
        $remote = (git remote get-url origin 2>$null)
    }
    if ($LASTEXITCODE -ne 0 -or -not $remote -or $remote -notmatch 'github\.com') {
        throw '无法从 git remote github / origin 推断仓库，请用 -Repo owner/name 指定'
    }
    $Repo = ($remote -replace '^.*github\.com[:/]', '') -replace '\.git$', ''
}

if (-not (Test-Path -LiteralPath $SourceDir)) {
    throw "源目录不存在：$SourceDir"
}

Write-Host "发布目标：$Repo  tag=$Tag" -ForegroundColor Cyan
Write-Host "源目录：$SourceDir" -ForegroundColor Cyan

$candidates = @(Get-ChildItem -LiteralPath $SourceDir -Filter *.zip -File | Sort-Object Name)
if ($candidates.Count -eq 0) {
    throw "源目录下没有 zip：$SourceDir"
}

$targets = @()
$skipped = @()
foreach ($file in $candidates) {
    if ($Exclude -and ($Exclude | Where-Object { $file.Name -like $_ })) {
        $skipped += [pscustomobject]@{ Name = $file.Name; Reason = '按 -Exclude 跳过' }
        continue
    }
    if ($file.Length -gt $AssetLimit) {
        $skipped += [pscustomobject]@{
            Name   = $file.Name
            Reason = "超过 2 GiB 上限（$([math]::Round($file.Length / 1MB, 1)) MiB），需拆包"
        }
        continue
    }
    $targets += $file
}

if ($targets.Count -eq 0) {
    throw '没有任何可上传的包'
}

$sums = @()
for ($index = 0; $index -lt $targets.Count; $index++) {
    $file = $targets[$index]
    Write-Progress -Activity '计算 SHA256' -Status $file.Name `
        -PercentComplete (($index / $targets.Count) * 100)
    $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $sums += [pscustomobject]@{
        Name   = $file.Name
        Path   = $file.FullName
        Size   = $file.Length
        Sha256 = $hash
    }
}
Write-Progress -Activity '计算 SHA256' -Completed

$workDir = Join-Path ([System.IO.Path]::GetTempPath()) "subline-publish-$Tag"
New-Item -ItemType Directory -Force -Path $workDir | Out-Null

# 内置发布说明：顶部与版本 Release 同结构（英文在前、中文折叠），下方保留本 Release 的用途说明。
# 用单引号 here-string + 占位替换，避免 Markdown 里的反引号被 PowerShell 当成转义符。
function Get-DefaultReleaseNotes {
    param([string]$Repository)

    $template = @'
**These are offline engine runtime packs, not the app installer.** This release holds downloadable engine bundles only: it is not part of app version updates, and the in-app update check never reads it.

**Looking for the app?** Download the latest build from [Releases]({{REPO}}/releases). In mainland China take the asset without `intl` in its name; elsewhere take the one with `intl`. Full comparison: [China edition vs international edition]({{DOCS}}/editions.en.md).

**How to use these files:** in the app open **Models → Local models** and choose **Import models & engines** at the top (you can also drag the `.zip` into the window). One pack is one engine build for one platform and can only be imported on that platform. The China edition has no in-app download entry; the international edition can also install engines online.

<details>
<summary>简体中文</summary>

**这里是引擎运行时离线包，不是应用安装包。** 本 Release 只提供可下载的引擎构建，不参与应用版本更新，应用内更新检查也不会读取它。

**需要应用？** 从 [Releases]({{REPO}}/releases) 下载最新版：中国大陆选文件名不含 `intl` 的包，其它地区选含 `intl` 的包。完整对比见[中国版与国际版的区别]({{DOCS}}/editions.md)。

**怎么使用这些文件：** 在应用内打开「模型管理 → 本地模型」，点顶部「导入模型与引擎」（也可以直接把 `.zip` 拖进窗口）。一个包只对应一个引擎的一个平台构建，只能在同平台导入。中国版没有应用内下载入口，国际版也可以在线安装引擎。

</details>

---

引擎运行时离线包下载页，不参与应用版本更新，也不是软件安装包。
'@

    $repoUrl = "https://github.com/$Repository"
    $docs = "$repoUrl/blob/master/docs"
    return $template.Replace('{{REPO}}', $repoUrl).Replace('{{DOCS}}', $docs)
}

$notesPath = if ($NotesFile) {
    (Resolve-Path -LiteralPath $NotesFile).Path
}
else {
    $path = Join-Path $workDir 'release-notes.md'
    [IO.File]::WriteAllText($path, (Get-DefaultReleaseNotes -Repository $Repo), [Text.UTF8Encoding]::new($false))
    $path
}

# 已有 Release 时同步正文：重打 tag、补充说明都靠它保持一致，失败重试避免网络抖动。
function Sync-ReleaseNotes {
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        & $gh release edit $Tag --repo $Repo --notes-file $notesPath
        if ($LASTEXITCODE -eq 0) {
            Write-Host "已同步 Release 说明：$Tag" -ForegroundColor Cyan
            return
        }
        Write-Host "同步 Release 说明失败（第 $attempt 次），重试…" -ForegroundColor Yellow
        Start-Sleep -Seconds (2 * $attempt)
    }
    throw "同步 Release 说明失败：$Tag"
}

# 已存在的资产（名称 -> 大小）；网络 / 代理错误不能当成「Release 不存在」，要重试区分
$existing = @{}
$releaseExists = $false
for ($attempt = 1; $attempt -le 5; $attempt++) {
    $viewOutput = & $gh release view $Tag --repo $Repo --json assets --jq '.assets[] | "\(.name)\t\(.size)"' 2>&1
    if ($LASTEXITCODE -eq 0) {
        $releaseExists = $true
        foreach ($row in @($viewOutput)) {
            $parts = $row -split "`t"
            if ($parts.Count -ge 2) { $existing[$parts[0]] = [long]$parts[1] }
        }
        break
    }
    if (($viewOutput | Out-String) -match 'not found') {
        break
    }
    Write-Host "查询 Release 失败（第 $attempt 次），重试…" -ForegroundColor Yellow
    Start-Sleep -Seconds (2 * $attempt)
}

# 同名资产：大小一致视为已上传（重跑 / 续传），大小不同才算冲突
$unchanged = @($sums | Where-Object {
        $existing.ContainsKey($_.Name) -and $existing[$_.Name] -eq $_.Size
    })
$conflicts = @($sums | Where-Object {
        $existing.ContainsKey($_.Name) -and $existing[$_.Name] -ne $_.Size
    })
if ($conflicts.Count -gt 0 -and -not $AllowOverwrite) {
    $names = ($conflicts | ForEach-Object { $_.Name }) -join '、'
    throw "以下资产在 $Tag 中已存在且大小不同：$names。离线包不应覆盖（会让已发布包的 size/sha256 校验失效）；请改用新文件名，或加 -AllowOverwrite 明确覆盖"
}

if ($AllowOverwrite) {
    $upload = $sums
}
else {
    $upload = @($sums | Where-Object { -not $existing.ContainsKey($_.Name) })
}

$fragments = @($sums | ForEach-Object {
        [ordered]@{
            path   = $_.Name
            urls   = @("https://github.com/$Repo/releases/download/$Tag/$($_.Name)")
            size   = $_.Size
            sha256 = $_.Sha256
        }
    })
$fragmentPath = Join-Path $workDir 'catalog-fragment.json'
$fragments | ConvertTo-Json -Depth 5 -AsArray | Set-Content -LiteralPath $fragmentPath -Encoding utf8

Write-Host ''
Write-Host ("待上传 {0} 个包，合计 {1:N2} GiB；跳过 {2} 个" -f `
        $upload.Count, (($upload | Measure-Object Size -Sum).Sum / 1GB), $skipped.Count) -ForegroundColor Cyan
$upload | Sort-Object Name | Format-Table Name, @{ n = 'MiB'; e = { [math]::Round($_.Size / 1MB, 1) } }, Sha256 -AutoSize | Out-String | Write-Host

if ($skipped.Count -gt 0) {
    Write-Host '已跳过：' -ForegroundColor Yellow
    $skipped | Format-Table -AutoSize | Out-String | Write-Host
}

if ($unchanged.Count -gt 0) {
    Write-Host ("已存在且大小一致，跳过 {0} 个：{1}" -f `
            $unchanged.Count, (($unchanged | ForEach-Object { $_.Name }) -join '、')) -ForegroundColor Yellow
}

Write-Host "catalog 片段：$fragmentPath" -ForegroundColor Cyan
Get-Content -LiteralPath $fragmentPath | Write-Host

if ($DryRun) {
    Write-Host 'DryRun：未上传任何文件。' -ForegroundColor Yellow
    return
}

$uploadList = @(
    $upload | ForEach-Object { [pscustomobject]@{ Name = $_.Name; Path = $_.Path; Size = $_.Size } }
)

if ($releaseExists -and $uploadList.Count -eq 0) {
    Write-Host '没有需要上传的资产，只同步 Release 说明。' -ForegroundColor Yellow
    Sync-ReleaseNotes
    return
}

if ($releaseExists) {
    Write-Host "追加到已有 Release：$Tag" -ForegroundColor Cyan
    Sync-ReleaseNotes
}
else {
    $releaseTitle = if ($Title) { $Title } else { $Tag }
    $ghArgs = @('release', 'create', $Tag, '--repo', $Repo, '--latest=false', '--title', $releaseTitle, '--notes-file', $notesPath)
    if ($Prerelease) { $ghArgs += '--prerelease' }
    Write-Host "创建 Release：$Tag" -ForegroundColor Cyan
    & $gh @ghArgs
    if ($LASTEXITCODE -ne 0) {
        throw "创建 Release 失败（退出码 $LASTEXITCODE）"
    }
}

# 覆盖模式先删同名资产，再按大小重新上传
if ($AllowOverwrite) {
    foreach ($conflict in $conflicts) {
        & $gh release delete-asset $Tag $conflict.Name --repo $Repo --yes *> $null
        Write-Host "已删除旧资产：$($conflict.Name)" -ForegroundColor Yellow
    }
}

function Format-Eta {
    param([double]$Seconds)

    if ($Seconds -le 0 -or [double]::IsNaN($Seconds) -or [double]::IsInfinity($Seconds)) { return '--' }
    $span = [TimeSpan]::FromSeconds($Seconds)
    if ($span.TotalHours -ge 1) {
        return ('{0:N0} 小时 {1:N0} 分' -f [math]::Floor($span.TotalHours), $span.Minutes)
    }
    if ($span.TotalMinutes -ge 1) {
        return ('{0:N0} 分 {1:N0} 秒' -f [math]::Floor($span.TotalMinutes), $span.Seconds)
    }
    return ('{0:N0} 秒' -f $span.TotalSeconds)
}

# 代理链路偶发 TLS 超时，取 Release id 时重试
$releaseId = $null
for ($attempt = 1; $attempt -le 5 -and -not $releaseId; $attempt++) {
    $releaseId = & $gh api "repos/$Repo/releases/tags/$Tag" --jq '.id' 2>$null
    if ($releaseId) {
        $releaseId = $releaseId.Trim()
    }
    else {
        Write-Host "获取 Release id 失败，重试第 $attempt 次…" -ForegroundColor Yellow
        Start-Sleep -Seconds (2 * $attempt)
    }
}
if (-not $releaseId) {
    throw "无法获取 $Tag 的 Release id（网络或代理不稳定，重试 5 次仍失败）"
}

# 上传走 HttpClient 流式发送：每写出一块就回报已传字节，既不把整包读进内存，也能实时算速率。
# curl 的 --data-binary @文件 会先把整个文件读进内存，且只能在结束时给出总字节，无法做实时进度。
if (-not ('PackUploader' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

public sealed class UploadProgressContent : HttpContent
{
    private readonly string _path;
    private readonly long[] _counter;
    private readonly long _length;

    public UploadProgressContent(string path, long[] counter)
    {
        _path = path;
        _counter = counter;
        _length = new FileInfo(path).Length;
        Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
    }

    protected override bool TryComputeLength(out long length)
    {
        length = _length;
        return true;
    }

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext context)
    {
        var buffer = new byte[81920];
        long sent = 0;
        using (var file = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read, buffer.Length, true))
        {
            int read;
            while ((read = await file.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
            {
                await stream.WriteAsync(buffer, 0, read).ConfigureAwait(false);
                sent += read;
                Interlocked.Exchange(ref _counter[0], sent);
            }
        }
    }
}

public static class PackUploader
{
    private static readonly HttpClient Client = new HttpClient(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(30),
        PooledConnectionLifetime = TimeSpan.FromMinutes(10)
    })
    { Timeout = Timeout.InfiniteTimeSpan };

    // counter[0] 由上传线程持续更新，调用方读取即可得到实时已传字节数
    public static void Upload(string url, string path, string token, long[] counter, int timeoutMinutes)
    {
        using (var request = new HttpRequestMessage(HttpMethod.Post, url))
        using (var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(timeoutMinutes)))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.ExpectContinue = false;
            request.Content = new UploadProgressContent(path, counter);
            using (var response = Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).GetAwaiter().GetResult())
            {
                var body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                if (!response.IsSuccessStatusCode)
                {
                    throw new InvalidOperationException("HTTP " + (int)response.StatusCode + "：" + body);
                }
            }
        }
    }
}
'@
}

$uploadBlock = {
    param($Item, $Uri, $Token, $Counter, $Gate, $TimeoutMinutes)

    $Gate.Wait()
    try {
        $attempt = 0
        $errorText = $null
        $watch = [System.Diagnostics.Stopwatch]::StartNew()
        while ($attempt -lt 3) {
            $attempt++
            $Counter[0] = [long]0
            try {
                [PackUploader]::Upload($Uri, $Item.Path, $Token, $Counter, $TimeoutMinutes)
                return [pscustomobject]@{
                    Name = $Item.Name; Ok = $true; Attempts = $attempt; Size = $Item.Size
                    Seconds = $watch.Elapsed.TotalSeconds; Error = $null
                }
            }
            catch {
                $errorText = $_.Exception.GetBaseException().Message
                if ($attempt -lt 3) { Start-Sleep -Seconds (2 * $attempt) }
            }
        }
        [pscustomobject]@{
            Name = $Item.Name; Ok = $false; Attempts = $attempt; Size = $Item.Size
            Seconds = $watch.Elapsed.TotalSeconds; Error = $errorText
        }
    }
    finally {
        [void]$Gate.Release()
    }
}

$totalBytes = [double](($uploadList | Measure-Object -Property Size -Sum).Sum)
$totalCount = $uploadList.Count
$counterBy = @{}
# 用信号量限制并发，同时让每个文件都能实时汇报自己的进度
$gate = [System.Threading.SemaphoreSlim]::new($Parallel, $Parallel)
$uploadTimeoutMinutes = 180

Write-Host ("并行上传 {0} 个文件（连接数 {1}），合计 {2:N2} GiB" -f `
        $totalCount, $Parallel, ($totalBytes / 1GB)) -ForegroundColor Cyan

$jobs = @()
foreach ($item in $uploadList) {
    $counter = [long[]]::new(1)
    $counterBy[$item.Name] = $counter
    $uri = "https://uploads.github.com/repos/$Repo/releases/$releaseId/assets?name=$([uri]::EscapeDataString($item.Name))"
    $jobs += Start-ThreadJob -Name $item.Name -ArgumentList $item, $uri, $token, $counter, $gate, $uploadTimeoutMinutes -ScriptBlock $uploadBlock
}

$watch = [System.Diagnostics.Stopwatch]::StartNew()
$completed = @{}
$results = @()
$lastSent = 0.0
$lastTick = 0.0
$emaSpeed = 0.0
$savedTitle = $null
try { $savedTitle = $host.UI.RawUI.WindowTitle } catch { }

while ($true) {
    # 收割已完成的任务：逐个打印耗时 / 平均速率，重试过的标注重试次数
    foreach ($job in @($jobs | Where-Object { $_.State -in 'Completed', 'Failed', 'Stopped' })) {
        $out = @(Receive-Job -Job $job -ErrorAction SilentlyContinue)
        $res = $out | Where-Object { $_ -and $_.PSObject.Properties['Name'] } | Select-Object -Last 1
        if (-not $res) {
            $item = $uploadList | Where-Object { $_.Name -eq $job.Name } | Select-Object -First 1
            $reason = $job.ChildJobs[0].JobStateInfo.Reason
            $res = [pscustomobject]@{
                Name = $job.Name; Ok = $false; Attempts = 0; Size = $item.Size; Seconds = 0
                Error = if ($reason) { $reason.Message } else { '任务异常结束' }
            }
        }
        $results += $res
        $completed[$res.Name] = $res

        $average = if ($res.Seconds -gt 0) { ($res.Size / 1MB) / $res.Seconds } else { 0 }
        $mark = if ($res.Ok) { '完成' } else { "失败：$($res.Error)" }
        $retryNote = if ($res.Attempts -gt 1) { " · 重试 $($res.Attempts - 1) 次" } else { '' }
        Write-Host ("[{0}/{1}] {2}  {3} · {4:N2} GiB · {5} · 平均 {6:N2} MB/s{7}" -f `
                $completed.Count, $totalCount, $res.Name, $mark, ($res.Size / 1GB),
            (Format-Eta $res.Seconds), $average, $retryNote) `
            -ForegroundColor $(if ($res.Ok) { 'Green' } else { 'Red' })
    }
    $jobs = @($jobs | Where-Object { $_.State -notin 'Completed', 'Failed', 'Stopped' })
    if ($jobs.Count -eq 0) { break }

    $sent = 0.0
    foreach ($item in $uploadList) {
        if ($completed.ContainsKey($item.Name)) {
            $sent += [double]$item.Size
        }
        else {
            $sent += [double]$counterBy[$item.Name][0]
        }
    }
    $nowTick = $watch.Elapsed.TotalSeconds
    $instant = ($sent - $lastSent) / [math]::Max($nowTick - $lastTick, 0.2)
    if ($instant -lt 0) { $instant = 0 }
    # 指数平滑，避免进度条上的速率剧烈跳动
    $emaSpeed = if ($emaSpeed -le 0) { $instant } else { 0.7 * $emaSpeed + 0.3 * $instant }
    $lastSent = $sent
    $lastTick = $nowTick

    $averageSpeed = $sent / [math]::Max($nowTick, 0.001)
    $percent = if ($totalBytes -gt 0) { [math]::Min(100, [math]::Round($sent / $totalBytes * 100)) } else { 0 }
    $etaSpeed = if ($emaSpeed -gt 0.5) { $emaSpeed } else { $averageSpeed }
    $eta = if ($etaSpeed -gt 0) { ($totalBytes - $sent) / $etaSpeed } else { 0 }

    $active = @($uploadList | Where-Object {
            -not $completed.ContainsKey($_.Name) -and $counterBy[$_.Name][0] -gt 0
        })
    $operation = if ($active.Count -eq 0) {
        '正在建立连接…'
    }
    else {
        ($active | ForEach-Object {
                '{0} {1:N0}%' -f $_.Name, ([math]::Min(100, $counterBy[$_.Name][0] / $_.Size * 100))
            }) -join ' · '
    }

    $status = '{0}/{1} 个完成 · 已传 {2:N2}/{3:N2} GiB · {4:N2} MB/s（平均 {5:N2}）· 剩余 {6}' -f `
        $completed.Count, $totalCount, ($sent / 1GB), ($totalBytes / 1GB),
        ($emaSpeed / 1MB), ($averageSpeed / 1MB), (Format-Eta $eta)
    Write-Progress -Activity '上传运行时包' -Status $status -CurrentOperation $operation -PercentComplete $percent
    try { $host.UI.RawUI.WindowTitle = "上传运行时包 $percent% · $('{0:N2}' -f ($emaSpeed / 1MB)) MB/s" } catch { }

    Start-Sleep -Milliseconds 1000
}

Write-Progress -Activity '上传运行时包' -Completed
if ($null -ne $savedTitle) {
    try { $host.UI.RawUI.WindowTitle = $savedTitle } catch { }
}

Write-Host ''
$results | Sort-Object Name | Format-Table `
    @{ n = '文件'; e = { $_.Name } },
    @{ n = 'GiB'; e = { [math]::Round($_.Size / 1GB, 2) } },
    @{ n = '耗时'; e = { Format-Eta $_.Seconds } },
    @{ n = '平均 MB/s'; e = { if ($_.Seconds -gt 0) { [math]::Round(($_.Size / 1MB) / $_.Seconds, 2) } else { 0 } } },
    @{ n = '重试'; e = { [math]::Max($_.Attempts - 1, 0) } } -AutoSize |
    Out-String -Width 200 | Write-Host

$failed = @($results | Where-Object { -not $_.Ok })
if ($failed.Count -gt 0) {
    $names = ($failed | ForEach-Object { $_.Name }) -join '、'
    throw "以下资产上传失败：$names。已成功的不会重传，直接重跑本脚本即可继续"
}

Write-Host ''
Write-Host "完成：https://github.com/$Repo/releases/tag/$Tag" -ForegroundColor Green
