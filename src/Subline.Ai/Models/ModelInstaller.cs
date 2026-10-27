using System.Diagnostics;
using System.IO.Compression;
using Downloader;
using Subline.Core;

namespace Subline.Ai.Models;

public sealed class ModelInstaller : IModelInstaller
{
    private const string PartialSuffix = ".part";
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(120);

    private readonly NetworkOptions _network;
    private readonly ModelOptions _models;

    /// <summary>已经找过历史布局的模型 id：同一个进程只尝试迁移一次。</summary>
    private readonly HashSet<string> _legacyChecked = new(StringComparer.Ordinal);

    public static string DefaultModelsRoot => Path.Combine(AppContext.BaseDirectory, "models");

    public ModelInstaller(NetworkOptions network)
        : this(network, new ModelOptions())
    {
    }

    public ModelInstaller(NetworkOptions network, string? modelsRoot)
        : this(network, new ModelOptions { ModelsRoot = modelsRoot })
    {
    }

    public ModelInstaller(NetworkOptions network, ModelOptions models)
    {
        _network = network;
        _models = models;
    }

    public string ModelsRoot
    {
        get
        {
            var configured = _models.ResolveRoot();
            if (configured is null)
            {
                return DefaultModelsRoot;
            }

            try
            {
                return Path.GetFullPath(configured);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return DefaultModelsRoot;
            }
        }
    }

    public bool IsInstalled(ModelDescriptor model)
    {
        var path = GetModelPath(model);
        if (!Directory.Exists(path))
        {
            // 目录约定统一前，配音模型可能躺在模型根目录下的任意目录里；
            // 首次检查安装状态时把它们搬到 <子目录>/<id>，避免升级后要求重新下载。
            AdoptLegacyLayout(model, path);
        }

        if (!Directory.Exists(path))
        {
            return false;
        }

        // GGUF 条目没有压缩包：清单里声明的每个文件都到位才算装好
        if (model.Archive == ModelArchiveKind.Gguf)
        {
            return model.Files.All(file => File.Exists(Path.Combine(path, file.FileName)));
        }

        try
        {
            var required = model.RequiredFilePatterns;
            if (required.Count == 0)
            {
                return Directory.EnumerateFiles(path, "*.onnx", SearchOption.AllDirectories).Any();
            }

            foreach (var pattern in required)
            {
                if (pattern.Contains('*') || pattern.Contains('?'))
                {
                    if (!Directory.EnumerateFiles(path, pattern, SearchOption.AllDirectories).Any())
                    {
                        return false;
                    }

                    continue;
                }

                var found = Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                    .Any(file => string.Equals(Path.GetFileName(file), pattern, StringComparison.OrdinalIgnoreCase));
                if (!found)
                {
                    return false;
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>模型落盘目录：<c>&lt;根&gt;/[&lt;子目录&gt;/]&lt;id&gt;</c>。</summary>
    public string GetModelPath(ModelDescriptor model)
        => string.IsNullOrWhiteSpace(model.Subdirectory)
            ? Path.Combine(ModelsRoot, model.Id)
            : Path.Combine(ModelsRoot, model.Subdirectory, model.Id);

    /// <summary>
    /// 兼容历史布局：早期配音模型由用户手工放进 <c>models/&lt;任意目录&gt;</c>。
    /// 目录约定统一为 <c>&lt;根&gt;/&lt;子目录&gt;/&lt;id&gt;</c> 后，只要旧目录里清单声明的文件齐全，
    /// 就把这些文件搬进规范目录（同目录的其它权重不动），避免升级后要求重新下载几个 GB。
    /// </summary>
    private void AdoptLegacyLayout(ModelDescriptor model, string target)
    {
        if (string.IsNullOrWhiteSpace(model.Subdirectory))
        {
            return;
        }

        lock (_legacyChecked)
        {
            if (!_legacyChecked.Add(model.Id))
            {
                return;
            }
        }

        try
        {
            var root = ModelsRoot;
            if (!Directory.Exists(root))
            {
                return;
            }

            var source = Directory.EnumerateDirectories(root)
                .Where(directory =>
                {
                    var name = Path.GetFileName(directory);
                    return !name.StartsWith('.')
                           && !string.Equals(name, model.Subdirectory, StringComparison.OrdinalIgnoreCase)
                           && !string.Equals(directory, target, StringComparison.OrdinalIgnoreCase);
                })
                .FirstOrDefault(directory => model.Files.All(file =>
                    File.Exists(Path.Combine(directory, file.FileName))));

            if (source is null)
            {
                return;
            }

            Directory.CreateDirectory(target);
            foreach (var file in model.Files)
            {
                File.Move(Path.Combine(source, file.FileName), Path.Combine(target, file.FileName),
                    overwrite: true);
            }

            Debug.WriteLine($"模型 {model.Id} 已迁移到统一目录布局：{source} → {target}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 搬不动就按“未安装”处理：用户在模型管理里重新下载即可。
        }
    }

    public IReadOnlyList<InstalledModelInfo> ScanInstalled()
    {
        var installed = new List<InstalledModelInfo>();
        foreach (var model in ModelCatalog.All)
        {
            if (!IsInstalled(model))
            {
                continue;
            }

            var path = GetModelPath(model);
            installed.Add(new InstalledModelInfo(model, DirectorySize(path), path));
        }

        return installed;
    }

    public long GetInstalledSize()
    {
        long total = 0;
        foreach (var model in ModelCatalog.All)
        {
            if (IsInstalled(model))
            {
                total += DirectorySize(GetModelPath(model));
            }
        }

        return total;
    }

    public async Task InstallAsync(ModelDescriptor model, IProgress<ModelInstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (IsInstalled(model))
        {
            progress?.Report(new ModelInstallProgress(ModelInstallStage.Extracting, 1, 1));
            return;
        }

        var downloads = Path.Combine(ModelsRoot, ".downloads");
        var archivePath = Path.Combine(downloads, model.FileName);

        try
        {
            Directory.CreateDirectory(downloads);

            if (model.Archive == ModelArchiveKind.Gguf)
            {
                await InstallGgufAsync(model, progress, cancellationToken).ConfigureAwait(false);
                return;
            }

            await DownloadAsync(model, archivePath, progress, cancellationToken).ConfigureAwait(false);
            await InstallFromArchiveAsync(model, archivePath, progress, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            TryDeleteEmptyDirectory(Path.Combine(downloads, "staging"));
        }
    }

    /// <summary>GGUF 条目：清单里每个文件逐个下载到模型目录（<c>[&lt;子目录&gt;/]&lt;id&gt;/</c>），全部到位才算完成。</summary>
    private async Task InstallGgufAsync(ModelDescriptor model, IProgress<ModelInstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        var target = GetModelPath(model);
        var downloads = Path.Combine(ModelsRoot, ".downloads", model.Id);
        Directory.CreateDirectory(target);
        Directory.CreateDirectory(downloads);

        var total = model.Files.Sum(file => Math.Max(0, file.SizeBytes));
        long completed = 0;

        foreach (var file in model.Files)
        {
            var destination = Path.Combine(target, file.FileName);
            EnsureContained(target, destination);

            if (File.Exists(destination) && (file.SizeBytes <= 0 || new FileInfo(destination).Length == file.SizeBytes))
            {
                completed += Math.Max(0, file.SizeBytes);
                progress?.Report(new ModelInstallProgress(
                    ModelInstallStage.Downloading, completed, Math.Max(total, completed)));
                continue;
            }

            var staging = Path.Combine(downloads, file.FileName);
            var offset = completed;
            var fileSize = file.SizeBytes;
            IProgress<ModelInstallProgress>? fileProgress = progress is null
                ? null
                : new OffsetProgress(progress, offset, () => Math.Max(total, offset + fileSize));

            await DownloadAnyAsync(file.Urls, file.SizeBytes, staging, fileProgress, cancellationToken)
                .ConfigureAwait(false);

            File.Move(staging, destination, overwrite: true);
            completed += Math.Max(0, file.SizeBytes);
            progress?.Report(new ModelInstallProgress(
                ModelInstallStage.Downloading, completed, Math.Max(total, completed)));
        }

        TryDeleteEmptyDirectory(downloads);
    }

    /// <summary>把单个文件的下载进度换算成整模型进度（多文件条目用）。</summary>
    private sealed class OffsetProgress(IProgress<ModelInstallProgress> inner, long offset, Func<long> total)
        : IProgress<ModelInstallProgress>
    {
        public void Report(ModelInstallProgress value)
            => inner.Report(new ModelInstallProgress(value.Stage, offset + value.ReceivedBytes, total()));
    }

    public async Task InstallFromArchiveAsync(ModelDescriptor model, string archivePath,
        IProgress<ModelInstallProgress>? progress, CancellationToken cancellationToken)
    {
        if (!File.Exists(archivePath))
        {
            throw new FileNotFoundException("模型压缩包不存在", archivePath);
        }

        var staging = Path.Combine(ModelsRoot, ".downloads", "staging", $"{model.Id}-{Guid.NewGuid():N}");
        var completed = false;

        try
        {
            progress?.Report(new ModelInstallProgress(ModelInstallStage.Extracting, 0, 0));
            Directory.CreateDirectory(staging);
            await ExtractAsync(model, archivePath, staging, cancellationToken).ConfigureAwait(false);

            foreach (var entry in Directory.EnumerateFileSystemEntries(staging, "*", SearchOption.AllDirectories))
            {
                EnsureContained(staging, entry);
            }

            var source = NormalizeRoot(staging);
            var target = GetModelPath(model);
            if (Directory.Exists(target))
            {
                Directory.Delete(target, true);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            Directory.Move(source, target);
            completed = true;
        }
        finally
        {
            TryDeleteDirectory(staging);

            if (completed && archivePath.StartsWith(
                    Path.Combine(ModelsRoot, ".downloads"), StringComparison.OrdinalIgnoreCase))
            {
                TryDeleteFile(archivePath);
                TryDeleteFile(archivePath + PartialSuffix);
            }
        }
    }

    public Task DeleteAsync(ModelDescriptor model, CancellationToken cancellationToken)
    {
        var path = GetModelPath(model);
        EnsureContained(ModelsRoot, path);

        if (Directory.Exists(path))
        {
            Directory.Delete(path, true);
        }

        return Task.CompletedTask;
    }

    private Task DownloadAsync(ModelDescriptor model, string archivePath,
        IProgress<ModelInstallProgress>? progress, CancellationToken cancellationToken)
        => DownloadAnyAsync(model.DownloadUrls, model.SizeBytes, archivePath, progress, cancellationToken);

    private async Task DownloadAnyAsync(IReadOnlyList<string> urls, long expectedSize, string archivePath,
        IProgress<ModelInstallProgress>? progress, CancellationToken cancellationToken)
    {
        var errors = new List<string>();

        foreach (var url in urls)
        {
            try
            {
                await DownloadFromAsync(url, expectedSize, archivePath, progress, cancellationToken)
                    .ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                errors.Add($"{url}：{ex.Message}");
                TryDeleteFile(archivePath + PartialSuffix);
            }
        }

        throw new IOException(errors.Count == 0
            ? "模型没有可用的下载地址"
            : $"所有下载地址均失败：{string.Join(" | ", errors)}");
    }

    private async Task DownloadFromAsync(string url, long expectedSize, string archivePath,
        IProgress<ModelInstallProgress>? progress, CancellationToken cancellationToken)
    {
        var config = new DownloadConfiguration
        {
            ChunkCount = 4,
            ParallelDownload = true,
            ParallelCount = 2,
            MaxTryAgainOnFailure = 3,
            EnableAutoResumeDownload = true,
            DownloadFileExtension = PartialSuffix,
            FileExistPolicy = FileExistPolicy.IgnoreDownload,
            CheckDiskSizeBeforeDownload = true,
            MaximumMemoryBufferBytes = 64L * 1024 * 1024,
            RequestConfiguration = new RequestConfiguration
            {
                UserAgent = "Subline/1.0",
                Proxy = ProxyFactory.Create(_network)
            }
        };

        using var service = new DownloadService(config);

        Exception? failure = null;
        service.DownloadFileCompleted += (_, e) =>
        {
            if (e.Error is not null)
            {
                failure = e.Error;
            }
        };

        var lastReport = Stopwatch.StartNew();

        service.DownloadStarted += (_, _) => progress?.Report(
            new ModelInstallProgress(ModelInstallStage.Downloading, 0, expectedSize));

        service.DownloadProgressChanged += (_, e) =>
        {
            if (lastReport.Elapsed < ProgressInterval)
            {
                return;
            }

            lastReport.Restart();
            var total = e.TotalBytesToReceive > 0 ? e.TotalBytesToReceive : expectedSize;
            var received = e.ReceivedBytesSize > 0
                ? e.ReceivedBytesSize
                : e.ProgressPercentage > 0 && total > 0
                    ? (long)(total * e.ProgressPercentage / 100d)
                    : 0;
            progress?.Report(new ModelInstallProgress(ModelInstallStage.Downloading, received, total));
        };

        await service.DownloadFileTaskAsync(url, archivePath, cancellationToken)
            .ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();

        if (failure is OperationCanceledException canceled)
        {
            throw new OperationCanceledException(canceled.Message, canceled, cancellationToken);
        }

        if (failure is not null)
        {
            throw new IOException($"下载失败：{failure.Message}", failure);
        }

        if (service.Status != DownloadStatus.Completed)
        {
            throw new IOException($"下载未完成（状态：{service.Status}）");
        }

        var size = service.Package.TotalFileSize > 0 ? service.Package.TotalFileSize : expectedSize;
        progress?.Report(new ModelInstallProgress(ModelInstallStage.Downloading, size, size));
    }


    private static async Task ExtractAsync(ModelDescriptor model, string archivePath, string destination,
        CancellationToken cancellationToken)
    {
        switch (model.Archive)
        {
            case ModelArchiveKind.Zip:
                ZipFile.ExtractToDirectory(archivePath, destination, overwriteFiles: true);
                break;
            case ModelArchiveKind.TarBz2:
                await ExtractTarBz2Async(archivePath, destination, cancellationToken).ConfigureAwait(false);
                break;
            default:
                throw new NotSupportedException($"不支持的压缩格式：{model.Archive}");
        }
    }

    private static async Task ExtractTarBz2Async(string archivePath, string destination,
        CancellationToken cancellationToken)
    {
        var tar = ResolveTarExecutable();
        var startInfo = new ProcessStartInfo(tar)
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("-xjf");
        startInfo.ArgumentList.Add(archivePath);
        startInfo.ArgumentList.Add("-C");
        startInfo.ArgumentList.Add(destination);

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("无法启动 tar 解压进程");

        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }

        var stderr = await stderrTask.ConfigureAwait(false);

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"tar 解压失败（退出码 {process.ExitCode}）：{stderr.Trim()}");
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
        if (entries.Count == 1 && Directory.Exists(entries[0]))
        {
            return entries[0];
        }

        return staging;
    }

    private static void EnsureContained(string root, string path)
    {
        var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        var targetFull = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
        if (!targetFull.Equals(rootFull, StringComparison.OrdinalIgnoreCase)
            && !targetFull.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"目标路径越界：{path}");
        }
    }

    private static long DirectorySize(string path)
    {
        try
        {
            if (!Directory.Exists(path))
            {
                return 0;
            }

            long total = 0;
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                try
                {
                    total += new FileInfo(file).Length;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }

            return total;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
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
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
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
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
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
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
    }
}