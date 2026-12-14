using Subline.Ai.Engine;

namespace Subline.Ai.Models;

public enum ModelArchiveKind
{
    TarBz2,
    Zip,

    /// <summary>无压缩包：下载的就是模型文件本身（如 crispasr 用的 .gguf）。</summary>
    Gguf,

    /// <summary>无压缩包的单文件权重（如语音增强用的 .onnx），安装方式与 <see cref="Gguf"/> 一致。</summary>
    File
}

/// <summary>清单里的一个下载文件；<see cref="ModelArchiveKind.Gguf"/> / <see cref="ModelArchiveKind.File"/>
/// 条目按此逐个下载到模型目录。</summary>
public sealed record ModelFileRef(string FileName, long SizeBytes, IReadOnlyList<string> Urls);

public enum ModelKind
{
    Asr,
    Punctuation,
    Tts,

    /// <summary>强制对齐器：把已知文本对齐到音频，不能单独做识别。</summary>
    Aligner,

    /// <summary>语音增强（GTCRN 降噪）：转写前的可选预处理。</summary>
    Enhance,

    /// <summary>本地文本翻译模型（GGUF）：由 llama.cpp 承载，供「处理模型」选择。</summary>
    Translate
}

/// <param name="Backend">
/// 引擎后端 id（如 <c>indextts</c> / <c>voxcpm2-tts</c>），配音模型必需；
/// 为空时由调用方按文件名推断。
/// </param>
/// <param name="Hidden">
/// 旧版模型：不再出现在可下载列表里，但清单仍保留，已安装的副本照常识别、选择与卸载。
/// </param>
public sealed record ModelDescriptor(
    string Id,
    string Name,
    string Priority,
    IReadOnlyList<string> Languages,
    bool IsStreaming,
    string Quantization,
    long SizeBytes,
    string FileName,
    ModelArchiveKind Archive,
    IReadOnlyList<string> DownloadUrls,
    IReadOnlyDictionary<string, string> Descriptions,
    ModelKind Kind = ModelKind.Asr,
    IReadOnlyList<string>? RequiredFiles = null,
    IReadOnlyList<ModelFileRef>? ExtraFiles = null,
    string? Subdirectory = null,
    string? Backend = null,
    string? Engine = null,
    bool Hidden = false)
{
    /// <summary>运行该模型所需的引擎 id（<see cref="EngineSpecs"/>）；识别模型同样适用，默认 crispasr。</summary>
    public string EngineId => EngineSpecs.Resolve(Engine).Id;

    public IReadOnlyList<string> RequiredFilePatterns => RequiredFiles ?? Array.Empty<string>();

    /// <summary>该模型需要落盘的全部文件（主文件在前，附加文件在后）。</summary>
    public IReadOnlyList<ModelFileRef> Files
    {
        get
        {
            if (ExtraFiles is null || ExtraFiles.Count == 0)
            {
                return [new ModelFileRef(FileName, SizeBytes, DownloadUrls)];
            }

            var files = new List<ModelFileRef>(ExtraFiles.Count + 1)
            {
                new(FileName, SizeBytes, DownloadUrls),
            };
            files.AddRange(ExtraFiles);
            return files;
        }
    }

    public string GetDescription(string cultureName)
    {
        if (Descriptions.TryGetValue(cultureName, out var text))
        {
            return text;
        }

        if (Descriptions.TryGetValue("zh-Hans", out var fallback))
        {
            return fallback;
        }

        return Descriptions.Values.FirstOrDefault() ?? string.Empty;
    }
}

public enum ModelInstallStage
{
    Downloading,
    Extracting
}

public sealed record ModelInstallProgress(ModelInstallStage Stage, long ReceivedBytes, long TotalBytes)
{
    public double Percent => TotalBytes <= 0
        ? 0
        : Math.Clamp(ReceivedBytes * 100d / TotalBytes, 0, 100);
}