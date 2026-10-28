using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using Subline.Core;

namespace Subline.Ai.Engine;

public enum CrispAsrInstallStage
{
    Downloading,
    Extracting,
    Completed,
}

public sealed record CrispAsrInstallProgress(CrispAsrInstallStage Stage, long Received, long Total);

/// <summary>
/// 把清单里的构建安装到 <c>tools/crispasr/&lt;rid&gt;/&lt;variant&gt;/</c>：
/// 下载（带进度与 sha256 校验）→ staging 解压 → 原子移动 → 补执行位。失败不留半成品。
/// </summary>
public sealed class CrispAsrInstaller
{
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(200);

    private readonly CrispAsrManifest _manifest;
    private readonly NetworkOptions _network;
    private readonly string _baseDirectory;

    public CrispAsrInstaller(CrispAsrManifest manifest, NetworkOptions network, string? baseDirectory = null)
    {
        _manifest = manifest;
        _network = network;
        _baseDirectory = baseDirectory ?? AppContext.BaseDirectory;
    }

    /// <summary>引擎安装根：老位置（安装目录）存在就沿用，否则落到用户数据目录（安装目录常常只读）。</summary>
    public string ToolsRoot => AppPaths.ResolveWritableRoot(
        Path.Combine(_baseDirectory, "tools", "crispasr"), "tools", "crispasr");

    public string GetTargetDirectory(CrispAsrAsset asset)
        => Path.Combine(ToolsRoot, CrispAsrPlatform.Rid, asset.Variant);

    public bool IsInstalled(CrispAsrAsset asset)
        => File.Exists(Path.Combine(GetTargetDirectory(asset), CrispAsrPlatform.ExecutableName));

    public async Task<CrispAsrRuntime> InstallAsync(CrispAsrAsset asset, IProgress<CrispAsrInstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        var downloads = Path.Combine(ToolsRoot, ".downloads");
        Directory.CreateDirectory(downloads);
        var archivePath = Path.Combine(downloads, asset.FileName);

        try
        {
            await DownloadAsync(asset, archivePath, progress, cancellationToken).ConfigureAwait(false);
            return await InstallFromArchiveAsync(asset, archivePath, progress, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            TryDeleteFile(archivePath);
            TryDeleteFile(archivePath + ".part");
            TryDeleteEmptyDirectory(Path.Combine(downloads, "staging"));
        }
    }

    public async Task DownloadAsync(CrispAsrAsset asset, string archivePath,
        IProgress<CrispAsrInstallProgress>? progress, CancellationToken cancellationToken)
    {
        var url = _manifest.ResolveUrl(asset)
                  ?? throw new InvalidOperationException("未配置引擎下载源，无法自动安装");

        using var handler = ProxyFactory.CreateHandler(_network);
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        using var response = await client
            .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var total = asset.SizeBytes > 0
            ? asset.SizeBytes
            : response.Content.Headers.ContentLength ?? 0;

        var partial = archivePath + ".part";
        var lastReport = Stopwatch.StartNew();
        long received = 0;

        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
        await using (var target = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None,
                         81920, useAsync: true))
        {
            var buffer = new byte[81920];
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                hasher.AppendData(buffer, 0, read);
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                received += read;

                if (lastReport.Elapsed >= ProgressInterval)
                {
                    lastReport.Restart();
                    progress?.Report(new CrispAsrInstallProgress(CrispAsrInstallStage.Downloading, received, total));
                }
            }
        }

        progress?.Report(new CrispAsrInstallProgress(CrispAsrInstallStage.Downloading, received, total));

        if (!string.IsNullOrWhiteSpace(asset.Sha256))
        {
            var actual = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
            if (!string.Equals(actual, asset.Sha256.Trim().ToLowerInvariant(), StringComparison.Ordinal))
            {
                TryDeleteFile(partial);
                throw new InvalidDataException(
                    $"引擎包校验失败：期望 {asset.Sha256}，实际 {actual}");
            }
        }

        File.Move(partial, archivePath, overwrite: true);
    }

    public async Task<CrispAsrRuntime> InstallFromArchiveAsync(CrispAsrAsset asset, string archivePath,
        IProgress<CrispAsrInstallProgress>? progress, CancellationToken cancellationToken)
    {
        if (!File.Exists(archivePath))
        {
            throw new FileNotFoundException("引擎压缩包不存在", archivePath);
        }

        var staging = Path.Combine(ToolsRoot, ".downloads", "staging", Guid.NewGuid().ToString("N"));
        var completed = false;

        try
        {
            progress?.Report(new CrispAsrInstallProgress(CrispAsrInstallStage.Extracting, 0, 0));
            Directory.CreateDirectory(staging);
            await ExtractAsync(asset, archivePath, staging, cancellationToken).ConfigureAwait(false);

            var source = NormalizeRoot(staging);
            var target = GetTargetDirectory(asset);
            if (Directory.Exists(target))
            {
                Directory.Delete(target, recursive: true);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            Directory.Move(source, target);
            completed = true;

            var executable = Path.Combine(target, CrispAsrPlatform.ExecutableName);
            if (!File.Exists(executable))
            {
                throw new InvalidDataException(
                    $"引擎包内未找到 {CrispAsrPlatform.ExecutableName}：{target}");
            }

            CrispAsrLocator.EnsureExecutable(executable);
            progress?.Report(new CrispAsrInstallProgress(CrispAsrInstallStage.Completed, 0, 0));

            return new CrispAsrRuntime(executable, target, asset.Variant, _manifest.Version, FromPath: false);
        }
        finally
        {
            // 成功后内容已移到目标目录，staging 只剩空壳；失败时整棵删掉。
            TryDeleteDirectory(staging);
            _ = completed;
        }
    }

    private static async Task ExtractAsync(CrispAsrAsset asset, string archivePath, string destination,
        CancellationToken cancellationToken)
    {
        if (string.Equals(asset.Archive, "tar.gz", StringComparison.OrdinalIgnoreCase)
            || string.Equals(asset.Archive, "tgz", StringComparison.OrdinalIgnoreCase))
        {
            await ExtractTarGzAsync(archivePath, destination, cancellationToken).ConfigureAwait(false);
            return;
        }

        ZipFile.ExtractToDirectory(archivePath, destination, overwriteFiles: true);

        // zip 不带 POSIX 权限位：统一补执行位（Windows 上为空操作）。
        foreach (var file in Directory.EnumerateFiles(destination, CrispAsrPlatform.ExecutableName,
                     SearchOption.AllDirectories))
        {
            CrispAsrLocator.EnsureExecutable(file);
        }
    }

    private static async Task ExtractTarGzAsync(string archivePath, string destination,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo(ResolveTarExecutable())
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        startInfo.ArgumentList.Add("-xzf");
        startInfo.ArgumentList.Add(archivePath);
        startInfo.ArgumentList.Add("-C");
        startInfo.ArgumentList.Add(destination);

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("无法启动 tar 解压进程");

        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }

        var message = await stderr.ConfigureAwait(false);
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"tar 解压失败（退出码 {process.ExitCode}）：{message.Trim()}");
        }
    }

    private static string ResolveTarExecutable()
    {
        if (OperatingSystem.IsWindows())
        {
            var systemTar = Path.Combine(Environment.SystemDirectory, "tar.exe");
            if (File.Exists(systemTar))
            {
                return systemTar;
            }
        }

        return "tar";
    }

    private static string NormalizeRoot(string staging)
    {
        var entries = Directory.EnumerateFileSystemEntries(staging).ToList();
        return entries.Count == 1 && Directory.Exists(entries[0]) ? entries[0] : staging;
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void TryDeleteEmptyDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
            {
                Directory.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
