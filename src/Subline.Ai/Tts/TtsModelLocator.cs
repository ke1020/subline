using Subline.Ai.Engine;
using Subline.Ai.Models;

namespace Subline.Ai.Tts;

/// <summary>
/// 配音模型一律来自模型清单（<c>models.json</c>）里 <c>kind=tts</c> 且已安装的条目：
/// 目录固定为 <c>&lt;模型根&gt;/tts/&lt;id&gt;</c>，由模型管理页下载安装，
/// 不再扫描模型根目录下的任意子目录。
/// </summary>
public static class TtsModelLocator
{
    public const string IndexTtsBackend = "indextts";
    public const string VoxCpmBackend = "voxcpm2-tts";
    public const string Qwen3TtsBackend = "qwen3-tts";

    /// <summary>
    /// CustomVoice 系列使用内置固定音色：<c>--voice</c> 收音色名，不需要参考音频与参考文本。
    /// </summary>
    public static bool UsesBuiltInSpeaker(string backend)
        => backend.Contains("customvoice", StringComparison.OrdinalIgnoreCase);

    /// <summary>需要参考音频逐字转写（<c>--ref-text</c>）才能启动的后端。</summary>
    public static bool RequiresReferenceText(string backend)
        => backend.StartsWith(Qwen3TtsBackend, StringComparison.OrdinalIgnoreCase)
           && !UsesBuiltInSpeaker(backend);

    /// <summary>
    /// 参考音频必须是 24 kHz 的后端：qwen3-tts 的 codec 在 24 kHz 下训练，
    /// 其它采样率会在合成阶段被引擎拒绝（"voice prompt must be 24kHz"）。
    /// </summary>
    public static bool Requires24kVoice(string backend)
        => backend.StartsWith(Qwen3TtsBackend, StringComparison.OrdinalIgnoreCase)
           && !UsesBuiltInSpeaker(backend);

    /// <summary>CustomVoice 内置音色（与上游 GGUF 仓库一致）。</summary>
    public static IReadOnlyList<string> BuiltInSpeakers { get; } =
        ["aiden", "dylan", "eric", "ono_anna", "ryan", "serena", "sohee", "uncle_fu", "vivian"];

    /// <summary>未配置音色时使用的内置音色。</summary>
    public const string DefaultSpeaker = "ryan";

    /// <summary>
    /// 参考音色是否可选：audio.cpp 的 <c>tts</c> 任务没有参考音频也能用默认音色合成，
    /// 因此 UI 不该把它当成必填项。crispasr 的克隆模型仍然必填。
    /// </summary>
    public static bool UsesOptionalReferenceVoice(string? engine)
        => string.Equals(EngineSpecs.Resolve(engine).Id, EngineSpecs.AudioCppId, StringComparison.OrdinalIgnoreCase);

    /// <summary>该引擎是否支持显式语言选项（audio.cpp 的 Ming 系列按语言切换前端处理）。</summary>
    public static bool SupportsLanguageOption(string? engine)
        => string.Equals(EngineSpecs.Resolve(engine).Id, EngineSpecs.AudioCppId, StringComparison.OrdinalIgnoreCase);

    /// <summary>列出清单里已安装的配音模型；未安装的条目不出现在配音下拉中。</summary>
    public static IReadOnlyList<TtsModelInfo> ScanInstalled(IModelInstaller installer)
    {
        var models = new List<TtsModelInfo>();

        foreach (var descriptor in ModelCatalog.All)
        {
            if (descriptor.Kind != ModelKind.Tts || !installer.IsInstalled(descriptor))
            {
                continue;
            }

            var model = Resolve(installer, descriptor);
            if (model is not null)
            {
                models.Add(model);
            }
        }

        return models
            .OrderBy(model => model.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>按清单 id（即模型目录名）查找已安装的配音模型；未配置或未安装时回退到第一个。</summary>
    public static TtsModelInfo? FindInstalled(IModelInstaller installer, string? modelId)
    {
        var models = ScanInstalled(installer);
        if (models.Count == 0)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(modelId))
        {
            var match = models.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, modelId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(candidate.DisplayName, modelId, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return match;
            }
        }

        return models[0];
    }

    /// <summary>把已安装的清单条目解析成引擎需要的「主模型 + 可选 codec」。</summary>
    private static TtsModelInfo? Resolve(IModelInstaller installer, ModelDescriptor descriptor)
    {
        var directory = installer.GetModelPath(descriptor);
        var mainPath = Path.Combine(directory, descriptor.FileName);
        if (!File.Exists(mainPath))
        {
            return null;
        }

        // 附加文件目前都是 codec / 声码器（IndexTTS 的 bigvgan、Qwen3-TTS 的 tokenizer），
        // 由 --codec-model 传入；主模型在 Files 的第一位。
        var codec = descriptor.Files
            .Skip(1)
            .FirstOrDefault(file => IsCodecFile(file.FileName));
        var codecPath = codec is null ? null : Path.Combine(directory, codec.FileName);
        if (codecPath is not null && !File.Exists(codecPath))
        {
            codecPath = null;
        }

        var backend = string.IsNullOrWhiteSpace(descriptor.Backend)
            ? InferBackend(descriptor.FileName, codecPath is not null)
            : descriptor.Backend.Trim();

        return new TtsModelInfo(descriptor.Id, descriptor.Name, backend, directory, mainPath, codecPath,
            descriptor.EngineId);
    }

    private static bool IsCodecFile(string fileName)
    {
        var name = fileName.ToLowerInvariant();
        return name.Contains("bigvgan", StringComparison.Ordinal)
               || name.Contains("tokenizer", StringComparison.Ordinal)
               || name.Contains("codec", StringComparison.Ordinal);
    }

    /// <summary>
    /// 清单未声明 <c>backend</c> 时（例如用户自定义清单）按主模型文件名推断 crispasr 后端 id
    /// （见 <c>crispasr --list-backends-json</c>）。
    /// </summary>
    private static string InferBackend(string mainFileName, bool hasCodec)
    {
        var name = mainFileName.ToLowerInvariant();

        if (name.Contains("qwen3-tts", StringComparison.Ordinal))
        {
            if (name.Contains("customvoice", StringComparison.Ordinal))
            {
                return name.Contains("1.7b", StringComparison.Ordinal)
                    ? "qwen3-tts-1.7b-customvoice"
                    : "qwen3-tts-customvoice";
            }

            if (name.Contains("voicedesign", StringComparison.Ordinal))
            {
                return "qwen3-tts-1.7b-voicedesign";
            }

            return name.Contains("1.7b", StringComparison.Ordinal) ? "qwen3-tts-1.7b-base" : Qwen3TtsBackend;
        }

        if (name.Contains("indextts", StringComparison.Ordinal))
        {
            return IndexTtsBackend;
        }

        if (name.Contains("voxcpm", StringComparison.Ordinal))
        {
            return VoxCpmBackend;
        }

        // 文件名没有线索时沿用历史行为：带 codec 的按 IndexTTS 处理，否则按 VoxCPM。
        return hasCodec ? IndexTtsBackend : VoxCpmBackend;
    }
}
