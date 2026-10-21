using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using Subline.Core;

namespace Subline.Ai.Models;

public sealed class ModelInstaller : IModelInstaller
{
    private const string PartialSuffix = ".part";
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(120);

    private readonly NetworkOptions _network;

    public ModelInstaller(NetworkOptions network)
        : this(network, null)
    {
    }

    public ModelInstaller(NetworkOptions network, string? modelsRoot)
    {
        _network = network;
        ModelsRoot = string.IsNullOrWhiteSpace(modelsRoot)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Subline", "models")
            : modelsRoot;
    }

    public string ModelsRoot { get; }

    public bool IsInstalled(ModelDescriptor model)
    {
        var path = GetModelPath(model);
        if (!Directory.Exists(path))
        {
            return false;
        }

        try
        {
            return Directory.EnumerateFiles(path, "*.onnx", SearchOption.AllDirectories).Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public string GetModelPath(ModelDescriptor model) => Path.Combine(ModelsRoot, model.Id);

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
            await DownloadAsync(model, archivePath, progress, cancellationToken).ConfigureAwait(false);
            await InstallFromArchiveAsync(model, archivePath, progress, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            TryDeleteEmptyDirectory(Path.Combine(downloads, "staging"));
        }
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

    private async Task DownloadAsync(ModelDescriptor model, string archivePath,
        IProgress<ModelInstallProgress>? progress, CancellationToken cancellationToken)
    {
        var partPath = archivePath + PartialSuffix;
        var existing = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;

        using var handler = ProxyFactory.CreateHandler(_network);
        using var client = new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Subline/1.0");

        HttpResponseMessage? response = null;
        try
        {
            response = await SendAsync(client, model.DownloadUrl, existing, cancellationToken).ConfigureAwait(false);

            if (existing > 0 && response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                response.Dispose();
                response = null;
                TryDeleteFile(partPath);
                existing = 0;
                response = await SendAsync(client, model.DownloadUrl, 0, cancellationToken).ConfigureAwait(false);
            }
            else if (existing > 0 && response.StatusCode != HttpStatusCode.PartialContent)
            {
                response.Dispose();
                response = null;
                TryDeleteFile(partPath);
                existing = 0;
                response = await SendAsync(client, model.DownloadUrl, 0, cancellationToken).ConfigureAwait(false);
            }

            response.EnsureSuccessStatusCode();

            var declared = response.Content.Headers.ContentLength ?? 0;
            var total = declared > 0 ? declared + existing : model.SizeBytes;
            if (total > 0 && total < existing)
            {
                total = model.SizeBytes;
            }

            var buffer = new byte[81920];
            var received = existing;
            var lastReport = Stopwatch.StartNew();
            progress?.Report(new ModelInstallProgress(ModelInstallStage.Downloading, received, total));

            await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken)
                             .ConfigureAwait(false))
            await using (var target = new FileStream(partPath,
                             existing > 0 ? FileMode.Append : FileMode.Create,
                             FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    received += read;

                    if (lastReport.Elapsed >= ProgressInterval)
                    {
                        lastReport.Restart();
                        progress?.Report(new ModelInstallProgress(ModelInstallStage.Downloading, received, total));
                    }
                }

                await target.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            progress?.Report(new ModelInstallProgress(ModelInstallStage.Downloading, received,
                total > received ? total : received));

            if (total > 0 && received != total)
            {
                throw new IOException($"下载未完成：{received} / {total} 字节");
            }

            File.Move(partPath, archivePath, overwrite: true);
        }
        finally
        {
            response?.Dispose();
        }
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, string url, long rangeStart,
        CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (rangeStart > 0)
        {
            request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(rangeStart, null);
        }

        return client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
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