using System.Formats.Tar;
using System.IO.Compression;
using System.Text.RegularExpressions;
using Subline.Ai.Engine;
using Subline.Core;

namespace Subline.Services;

/// <summary>归档条目解析后越出目标目录：与「文件损坏」区分开，导入端据此提示路径不安全。</summary>
internal sealed class UnsafeArchiveEntryException : Exception
{
    public UnsafeArchiveEntryException(string entry)
        : base($"归档包含越界路径：{entry}")
        => Entry = entry;

    public string Entry { get; }
}

/// <summary>
/// 官方发布包的归档读取：按可执行文件名识别引擎、按归档文件名推断变体、解压到暂存目录。
/// 官方包没有清单，识别不到时由调用方给出「不支持直接导入」的提示，绝不猜一个引擎往里装。
/// </summary>
internal static class EngineArchive
{
    public const string ZipExtension = ".zip";
    public const string TarGzExtension = ".tar.gz";
    public const string TgzExtension = ".tgz";

    /// <summary>兜底变体名：归档名里没有任何硬件标记时使用，排序靠后但导入后仍能被定位到。</summary>
    public const string FallbackVariant = "imported";

    private static readonly Regex CudaToken = new(@"cuda[0-9.]*(?![a-z])", RegexOptions.Compiled);
    private static readonly Regex HipToken = new(@"(^|[-_.])hip[0-9]*([-_.]|$)", RegexOptions.Compiled);
    private static readonly Regex PlatformToken = new(
        @"(^|[-_.])(ubuntu|linux|windows|win|macos|osx|arm64|x64|x86_64|amd64)([-_.]|$)",
        RegexOptions.Compiled);

    public static bool IsSupported(string archivePath)
        => !string.IsNullOrWhiteSpace(archivePath) && (IsZip(archivePath) || IsTarGz(archivePath));

    public static bool IsZip(string archivePath)
        => archivePath.EndsWith(ZipExtension, StringComparison.OrdinalIgnoreCase);

    public static bool IsTarGz(string archivePath)
        => archivePath.EndsWith(TarGzExtension, StringComparison.OrdinalIgnoreCase)
           || archivePath.EndsWith(TgzExtension, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 归档里是否带某个引擎的可执行文件。<paramref name="platformMatches"/> 为 false 表示只找到
    /// 其它平台的文件名（如 Windows 上遇到不带 .exe 的 crispasr），调用方应提示平台不匹配。
    /// </summary>
    public static bool TryResolveEngine(string archivePath, IReadOnlyList<EngineSpec> specs,
        out EngineSpec? spec, out bool platformMatches)
    {
        spec = null;
        platformMatches = false;

        if (!IsSupported(archivePath) || !File.Exists(archivePath))
        {
            return false;
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var name in EnumerateFileNames(archivePath))
            {
                var fileName = Path.GetFileName(name);
                if (!string.IsNullOrEmpty(fileName))
                {
                    names.Add(fileName);
                }
            }
        }
        catch (Exception ex) when (IsArchiveFailure(ex))
        {
            return false;
        }

        return MatchSpec(names, specs, out spec, out platformMatches);
    }

    /// <summary>在已解压的目录里识别引擎：官方包解压一次即可判定，避免 tar.gz 被重复扫描。</summary>
    public static bool TryResolveEngineInDirectory(string directory, IReadOnlyList<EngineSpec> specs,
        out EngineSpec? spec, out bool platformMatches)
    {
        spec = null;
        platformMatches = false;
        if (!Directory.Exists(directory))
        {
            return false;
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                var name = Path.GetFileName(file);
                if (!string.IsNullOrEmpty(name))
                {
                    names.Add(name);
                }
            }
        }
        catch (Exception ex) when (IsArchiveFailure(ex))
        {
            return false;
        }

        return MatchSpec(names, specs, out spec, out platformMatches);
    }

    private static bool MatchSpec(HashSet<string> names, IReadOnlyList<EngineSpec> specs,
        out EngineSpec? spec, out bool platformMatches)
    {
        spec = null;
        platformMatches = false;

        foreach (var candidate in specs)
        {
            var current = candidate.ExecutableName;
            var alternate = current.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? current[..^4]
                : current + ".exe";

            if (names.Contains(current))
            {
                spec = candidate;
                platformMatches = true;
                return true;
            }

            if (names.Contains(alternate))
            {
                spec = candidate;
                platformMatches = false;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 从归档文件名推断变体。官方包没有变体元数据，这里只影响安装目录名与变体优先级；
    /// 推断不出时用 <see cref="FallbackVariant"/>，导入仍可用。
    /// </summary>
    public static string InferVariant(string archivePath, string rid)
    {
        var name = Path.GetFileName(archivePath).ToLowerInvariant();
        string variant;

        if (name.Contains("cpu-legacy", StringComparison.Ordinal))
        {
            variant = "cpu-legacy";
        }
        else if (name.Contains("avx512", StringComparison.Ordinal))
        {
            variant = "avx512";
        }
        else if (CudaToken.Match(name) is { Success: true } cuda)
        {
            variant = cuda.Value.TrimEnd('.');
        }
        else if (name.Contains("vulkan", StringComparison.Ordinal))
        {
            variant = "vulkan";
        }
        else if (name.Contains("metal", StringComparison.Ordinal))
        {
            variant = "metal";
        }
        else if (name.Contains("rocm", StringComparison.Ordinal))
        {
            variant = "rocm";
        }
        else if (HipToken.IsMatch(name))
        {
            variant = "hip";
        }
        else if (name.Contains("sycl", StringComparison.Ordinal))
        {
            variant = "sycl";
        }
        else if (name.Contains("openvino", StringComparison.Ordinal))
        {
            variant = "openvino";
        }
        else if (name.Contains("opencl", StringComparison.Ordinal))
        {
            variant = "opencl";
        }
        else if (rid.StartsWith("osx-", StringComparison.OrdinalIgnoreCase)
                 || name.Contains("macos", StringComparison.Ordinal))
        {
            // 官方 macOS 构建一律带 Metal 后端。
            variant = "metal";
        }
        else if (name.Contains("cpu", StringComparison.Ordinal) || PlatformToken.IsMatch(name))
        {
            // 不带硬件标记的通用构建（如 llama.cpp 的 ubuntu-x64）按 CPU 处理。
            variant = "cpu";
        }
        else
        {
            variant = FallbackVariant;
        }

        var safe = new string(variant
            .Where(character => char.IsLetterOrDigit(character) || character is '.' or '-' or '_')
            .ToArray());
        return safe.Length is > 0 and <= 32 ? safe : FallbackVariant;
    }

    /// <summary>解压到暂存目录；越界路径直接判为损坏，软 / 硬链接在解压后落成实体文件。</summary>
    public static void Extract(string archivePath, string destination,
        IProgress<EnginePackageProgress>? progress, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(destination);
        if (IsTarGz(archivePath))
        {
            ExtractTarGz(archivePath, destination, progress, cancellationToken);
        }
        else
        {
            ExtractZip(archivePath, destination, progress, cancellationToken);
        }
    }

    /// <summary>去掉发行包自带的一层根目录（如 llama-b13171/）：只有一个子目录且无其它文件时返回该子目录。</summary>
    public static string NormalizeSingleRoot(string directory)
    {
        var entries = Directory.EnumerateFileSystemEntries(directory).ToArray();
        return entries.Length == 1 && Directory.Exists(entries[0]) ? entries[0] : directory;
    }

    /// <summary>
    /// 与 <c>EngineInstaller.HoistExecutable</c> 一致：可执行文件在子目录时把该层内容整体上提到根，
    /// 导入端只认 <c>&lt;目标目录&gt;/&lt;可执行文件&gt;</c>。
    /// </summary>
    public static bool HoistExecutable(string directory, string executableName)
    {
        var direct = Path.Combine(directory, executableName);
        if (File.Exists(direct))
        {
            return true;
        }

        string? found;
        try
        {
            found = Directory
                .EnumerateFiles(directory, executableName, SearchOption.AllDirectories)
                .FirstOrDefault();
        }
        catch (Exception ex) when (IsArchiveFailure(ex))
        {
            return false;
        }

        if (found is null)
        {
            return false;
        }

        var sourceDirectory = Path.GetDirectoryName(found);
        if (!string.IsNullOrEmpty(sourceDirectory)
            && !string.Equals(Path.GetFullPath(sourceDirectory), Path.GetFullPath(directory),
                PathComparison.Comparison))
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(sourceDirectory))
                {
                    File.Move(file, Path.Combine(directory, Path.GetFileName(file)), overwrite: true);
                }

                foreach (var sub in Directory.EnumerateDirectories(sourceDirectory))
                {
                    var target = Path.Combine(directory, Path.GetFileName(sub));
                    if (Directory.Exists(target))
                    {
                        Directory.Delete(target, recursive: true);
                    }

                    Directory.Move(sub, target);
                }

                Directory.Delete(sourceDirectory);
            }
            catch (Exception ex) when (IsArchiveFailure(ex))
            {
                // 上提失败时按「可执行文件不在根目录」处理，让调用方给出明确错误。
            }
        }

        return File.Exists(direct);
    }

    private static IEnumerable<string> EnumerateFileNames(string archivePath)
    {
        if (IsTarGz(archivePath))
        {
            using var file = File.OpenRead(archivePath);
            using var gzip = new GZipStream(file, CompressionMode.Decompress);
            using var reader = new TarReader(gzip);
            while (reader.GetNextEntry() is { } entry)
            {
                if (entry.EntryType is TarEntryType.Directory or TarEntryType.GlobalExtendedAttributes)
                {
                    continue;
                }

                if (!string.IsNullOrEmpty(entry.Name))
                {
                    yield return entry.Name;
                }
            }

            yield break;
        }

        using var archive = ZipFile.OpenRead(archivePath);
        foreach (var entry in archive.Entries)
        {
            if (!string.IsNullOrEmpty(entry.Name))
            {
                yield return entry.FullName;
            }
        }
    }

    private static void ExtractZip(string archivePath, string destination,
        IProgress<EnginePackageProgress>? progress, CancellationToken cancellationToken)
    {
        var root = Path.GetFullPath(destination);
        using var archive = ZipFile.OpenRead(archivePath);
        var entries = archive.Entries.Where(entry => !string.IsNullOrEmpty(entry.Name)).ToList();

        for (var index = 0; index < entries.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = entries[index];
            var relative = entry.FullName.Replace('\\', '/');
            var target = Path.GetFullPath(Path.Combine(root, relative));
            if (!PathComparison.IsUnder(root, target))
            {
                throw new UnsafeArchiveEntryException(relative);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);

            progress?.Report(new EnginePackageProgress(EnginePackageStage.Importing, relative,
                index + 1, entries.Count, Percent(index + 1, entries.Count)));
        }
    }

    private static void ExtractTarGz(string archivePath, string destination,
        IProgress<EnginePackageProgress>? progress, CancellationToken cancellationToken)
    {
        var root = Path.GetFullPath(destination);
        var links = new List<(string Path, string Link, bool Hard)>();
        var done = 0;

        using (var file = File.OpenRead(archivePath))
        using (var gzip = new GZipStream(file, CompressionMode.Decompress))
        using (var reader = new TarReader(gzip))
        {
            while (reader.GetNextEntry() is { } entry)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var name = entry.Name.Replace('\\', '/');
                if (string.IsNullOrEmpty(name))
                {
                    continue;
                }

                var target = Path.GetFullPath(Path.Combine(root, name));
                if (!PathComparison.IsUnder(root, target))
                {
                    throw new UnsafeArchiveEntryException(name);
                }

                switch (entry.EntryType)
                {
                    case TarEntryType.Directory:
                        Directory.CreateDirectory(target);
                        break;
                    case TarEntryType.RegularFile:
                    case TarEntryType.V7RegularFile:
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        entry.ExtractToFile(target, overwrite: true);
                        done++;
                        break;
                    case TarEntryType.SymbolicLink:
                    case TarEntryType.HardLink:
                        links.Add((target, entry.LinkName ?? string.Empty,
                            entry.EntryType == TarEntryType.HardLink));
                        break;
                }

                // tar.gz 没有可靠的文件总数：按已读压缩字节给进度，至少让进度条动起来。
                var percent = file.Length > 0 ? Math.Min(99, file.Position * 100d / file.Length) : 0;
                progress?.Report(new EnginePackageProgress(EnginePackageStage.Importing, name,
                    done, 0, Math.Round(percent, 1)));
            }
        }

        MaterializeLinks(root, links);
    }

    /// <summary>
    /// 把软 / 硬链接落成实体文件：导入目标是普通目录，链接目标在归档内时复制内容，指向归档外则跳过。
    /// </summary>
    private static void MaterializeLinks(string root, List<(string Path, string Link, bool Hard)> links)
    {
        if (links.Count == 0)
        {
            return;
        }

        var map = new Dictionary<string, (string Link, bool Hard)>(PathComparison.Comparer);
        foreach (var link in links)
        {
            map[link.Path] = (link.Link, link.Hard);
        }

        string? Resolve(string path, int depth)
        {
            if (depth > 32)
            {
                return null;
            }

            if (!map.TryGetValue(path, out var link))
            {
                return path;
            }

            var baseDirectory = link.Hard ? root : Path.GetDirectoryName(path)!;
            var next = Path.GetFullPath(Path.Combine(baseDirectory, link.Link));
            return PathComparison.IsUnder(root, next) ? Resolve(next, depth + 1) : null;
        }

        foreach (var link in links)
        {
            var final = Resolve(link.Path, 0);
            if (final is null
                || string.Equals(final, link.Path, PathComparison.Comparison)
                || !File.Exists(final))
            {
                continue;
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(link.Path)!);
                File.Copy(final, link.Path, overwrite: true);
            }
            catch (Exception ex) when (IsArchiveFailure(ex))
            {
                // 单个链接还原失败不影响其余文件；运行时缺库会由引擎自检暴露。
            }
        }
    }

    private static bool IsArchiveFailure(Exception exception)
        => exception is IOException or InvalidDataException or UnauthorizedAccessException
            or NotSupportedException or PathTooLongException or ArgumentException;

    private static double Percent(int done, int total)
        => total <= 0 ? 0 : Math.Round(done * 100d / total, 1);
}
