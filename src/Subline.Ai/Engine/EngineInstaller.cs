using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using Downloader;
using Subline.Ai.Downloads;
using Subline.Core;

namespace Subline.Ai.Engine;

public enum EngineInstallStage
{
    Downloading,
    Extracting,
    Completed,
}

public sealed record EngineInstallProgress(EngineInstallStage Stage, long Received, long Total);

/// <summary>
/// 把清单里的构建安装到 <c>tools/&lt;engine&gt;/&lt;rid&gt;/&lt;variant&gt;/</c>：
/// 下载（带进度与 sha256 校验）→ staging 解压 → 原子移动 → 补执行位。失败不留半成品。
/// </summary>
public sealed class EngineInstaller
{
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(200);

    private readonly EngineSpec _spec;
    private readonly EngineManifest _manifest;
    private readonly NetworkOptions _network;
    private readonly string _baseDirectory;

    public EngineInstaller(EngineSpec spec, EngineManifest manifest, NetworkOptions network,
        string? baseDirectory = null)
    {
        _spec = spec;
        _manifest = manifest;
        _network = network;
        _baseDirectory = baseDirectory ?? AppContext.BaseDirectory;
    }

    /// <summary>引擎安装根：与 <see cref="EngineLocator"/> 共用 <see cref="EngineSpec.ResolveToolsRoot"/>。</summary>
    public string ToolsRoot => _spec.ResolveToolsRoot(_baseDirectory);

    public string GetTargetDirectory(EngineAsset asset)
        => Path.Combine(ToolsRoot, _spec.Rid, asset.Variant);

    public bool IsInstalled(EngineAsset asset)
        => File.Exists(Path.Combine(GetTargetDirectory(asset), _spec.ExecutableName));

    /// <summary>
    /// 卸载整个引擎目录（该引擎下所有 RID / 构建），返回失败原因，成功时为 null。
    /// 直接删 <see cref="ToolsRoot"/>：只删当前构建会留下别的变体，卡片依旧显示「已安装」。
    /// </summary>
    public string? Uninstall()
    {
        try
        {
            if (Directory.Exists(ToolsRoot))
            {
                Directory.Delete(ToolsRoot, recursive: true);
            }

            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }

    public async Task<EngineRuntime> InstallAsync(EngineAsset asset, IProgress<EngineInstallProgress>? progress,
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

    public async Task DownloadAsync(EngineAsset asset, string archivePath,
        IProgress<EngineInstallProgress>? progress, CancellationToken cancellationToken)
    {
        var rawUrl = _manifest.ResolveUrl(asset)
                     ?? throw new InvalidOperationException("未配置引擎下载源，无法自动安装");

        // 国内版：引擎清单指向 GitHub releases，下载前统一套 gh-proxy 镜像前缀。
        var url = GitHubMirror.Apply(rawUrl, _network);

        // 引擎包（几十 ~ 几百 MB）以前是单连接 80 KB 缓冲手写拷贝，跑不满带宽；
        // 现在与模型下载共用分片并行 + 断点续传配置，只是校验放在下载完成后做。
        var config = DownloadTuning.Create(asset.SizeBytes, _network);
        using var service = new DownloadService(config);

        Exception? failure = null;
        service.DownloadFileCompleted += (_, args) =>
        {
            if (args.Error is not null)
            {
                failure = args.Error;
            }
        };

        var lastReport = Stopwatch.StartNew();
        var total = asset.SizeBytes;
        service.DownloadProgressChanged += (_, args) =>
        {
            if (lastReport.Elapsed < ProgressInterval)
            {
                return;
            }

            lastReport.Restart();
            var expected = args.TotalBytesToReceive > 0 ? args.TotalBytesToReceive : total;
            progress?.Report(new EngineInstallProgress(EngineInstallStage.Downloading,
                args.ReceivedBytesSize, expected));
        };

        await service.DownloadFileTaskAsync(url, archivePath, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        if (failure is not null)
        {
            throw failure;
        }

        if (!string.IsNullOrWhiteSpace(asset.Sha256))
        {
            string actual;
            await using (var stream = File.OpenRead(archivePath))
            {
                actual = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken)
                    .ConfigureAwait(false)).ToLowerInvariant();
            }

            if (!string.Equals(actual, asset.Sha256.Trim().ToLowerInvariant(), StringComparison.Ordinal))
            {
                TryDeleteFile(archivePath);
                throw new InvalidDataException(
                    $"引擎包校验失败：期望 {asset.Sha256}，实际 {actual}");
            }
        }

        progress?.Report(new EngineInstallProgress(EngineInstallStage.Downloading,
            asset.SizeBytes, asset.SizeBytes));
    }

    public async Task<EngineRuntime> InstallFromArchiveAsync(EngineAsset asset, string archivePath,
        IProgress<EngineInstallProgress>? progress, CancellationToken cancellationToken)
    {
        if (!File.Exists(archivePath))
        {
            throw new FileNotFoundException("引擎压缩包不存在", archivePath);
        }

        var staging = Path.Combine(ToolsRoot, ".downloads", "staging", Guid.NewGuid().ToString("N"));

        try
        {
            progress?.Report(new EngineInstallProgress(EngineInstallStage.Extracting, 0, 0));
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

            var executable = HoistExecutable(target);
            if (executable is null)
            {
                throw new InvalidDataException(
                    $"引擎包内未找到 {_spec.ExecutableName}：{target}");
            }

            EngineLocator.EnsureExecutable(executable);
            progress?.Report(new EngineInstallProgress(EngineInstallStage.Completed, 0, 0));

            return new EngineRuntime(_spec, executable, target, asset.Variant, _manifest.Version, FromPath: false);
        }
        finally
        {
            // 成功后内容已移到目标目录，staging 只剩空壳；失败时整棵删掉。
            TryDeleteDirectory(staging);
        }
    }

    /// <summary>
    /// 定位安装目录里的可执行文件。发布包结构不统一（crispasr 放在根目录，audio.cpp 可能多一层
    /// <c>bin/</c>），找不到时把所在子目录的内容整体上提到根，保证「装好即可执行」。
    /// </summary>
    private string? HoistExecutable(string target)
    {
        var direct = Path.Combine(target, _spec.ExecutableName);
        if (File.Exists(direct))
        {
            return direct;
        }

        string? found;
        try
        {
            found = Directory
                .EnumerateFiles(target, _spec.ExecutableName, SearchOption.AllDirectories)
                .FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        if (found is null)
        {
            return null;
        }

        var sourceDirectory = Path.GetDirectoryName(found);
        if (string.IsNullOrEmpty(sourceDirectory) || PathsEqual(sourceDirectory, target))
        {
            return found;
        }

        try
        {
            foreach (var file in Directory.EnumerateFiles(sourceDirectory))
            {
                File.Move(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
            }

            foreach (var directory in Directory.EnumerateDirectories(sourceDirectory))
            {
                var destination = Path.Combine(target, Path.GetFileName(directory));
                if (Directory.Exists(destination))
                {
                    Directory.Delete(destination, recursive: true);
                }

                Directory.Move(directory, destination);
            }

            Directory.Delete(sourceDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 上提失败也让后续「可执行文件是否位于根目录」的判定给出明确错误。
        }

        var hoisted = Path.Combine(target, _spec.ExecutableName);
        return File.Exists(hoisted) ? hoisted : null;
    }

    private static bool PathsEqual(string left, string right)
        => string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private async Task ExtractAsync(EngineAsset asset, string archivePath, string destination,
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
        foreach (var file in Directory.EnumerateFiles(destination, _spec.ExecutableName,
                     SearchOption.AllDirectories))
        {
            EngineLocator.EnsureExecutable(file);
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
