namespace Subline.Ai.Tts;

/// <summary>
/// 扫描模型根目录下的本地 TTS 模型：每个子目录视为一个模型，
/// 依据 gguf 文件名推断 crispasr 后端与配套 codec 文件。
/// </summary>
public static class TtsModelLocator
{
    public const string IndexTtsBackend = "indextts";
    public const string VoxCpmBackend = "voxcpm2-tts";
    public const string Qwen3TtsBackend = "qwen3-tts";

    /// <summary>需要参考音频逐字转写（<c>--ref-text</c>）才能启动的后端。</summary>
    public static bool RequiresReferenceText(string backend)
        => backend.StartsWith(Qwen3TtsBackend, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 同一目录存在多份量化权重时的优先顺序：q4_k 在 CPU 上速度与音质最均衡，作为默认选择；
    /// 未命中的量化按文件大小降序兜底。
    /// </summary>
    private static readonly string[] QuantizationPreference = ["q4_k", "q4", "q5_k", "q6_k", "q8_0"];

    public static IReadOnlyList<TtsModelInfo> Scan(string modelsRoot)
    {
        if (string.IsNullOrWhiteSpace(modelsRoot) || !Directory.Exists(modelsRoot))
        {
            return Array.Empty<TtsModelInfo>();
        }

        var models = new List<TtsModelInfo>();

        foreach (var directory in Directory.EnumerateDirectories(modelsRoot))
        {
            var name = Path.GetFileName(directory);
            if (name.StartsWith('.'))
            {
                continue;
            }

            // 模型清单里 subdirectory=asr 的条目（crispasr gguf 识别/对齐模型）不是配音模型。
            if (string.Equals(name, "asr", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var model = TryResolve(directory);
            if (model is not null)
            {
                models.Add(model);
            }
        }

        return models
            .OrderBy(model => model.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>按目录名（模型 Id）在扫描结果中查找。</summary>
    public static TtsModelInfo? Find(string modelsRoot, string? modelId)
    {
        var models = Scan(modelsRoot);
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

    public static TtsModelInfo? TryResolve(string directory)
    {
        string[] files;
        try
        {
            files = Directory.GetFiles(directory, "*.gguf", SearchOption.TopDirectoryOnly);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        if (files.Length == 0)
        {
            return null;
        }

        var name = Path.GetFileName(directory);

        // 编解码/分词器文件（BigVGAN、Qwen3-TTS tokenizer 等）不是主模型，别当成可加载的 talker。
        var codec = files.FirstOrDefault(file => IsCodecFile(Path.GetFileName(file)));

        var main = files
            .Where(file => !string.Equals(file, codec, StringComparison.OrdinalIgnoreCase))
            .OrderBy(file => QuantizationRank(Path.GetFileName(file)))
            .ThenByDescending(file => new FileInfo(file).Length)
            .FirstOrDefault();

        if (main is null)
        {
            return null;
        }

        var mainName = Path.GetFileName(main);
        var backend = InferBackend(mainName, codec is not null);

        return new TtsModelInfo(name, DisplayNameOf(name), backend, directory, main, codec);
    }

    private static bool IsCodecFile(string fileName)
    {
        var name = fileName.ToLowerInvariant();
        return name.Contains("bigvgan", StringComparison.Ordinal)
               || name.Contains("tokenizer", StringComparison.Ordinal)
               || name.Contains("codec", StringComparison.Ordinal);
    }

    /// <summary>按主模型文件名推断 crispasr 的后端 id（见 <c>crispasr --list-backends-json</c>）。</summary>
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

    private static int QuantizationRank(string fileName)
    {
        var name = fileName.ToLowerInvariant();
        for (var index = 0; index < QuantizationPreference.Length; index++)
        {
            if (name.Contains(QuantizationPreference[index], StringComparison.Ordinal))
            {
                return index;
            }
        }

        return QuantizationPreference.Length;
    }

    /// <summary>把目录名整理成展示名：IndexTTS1.5 → IndexTTS 1.5。</summary>
    private static string DisplayNameOf(string directoryName)
    {
        if (directoryName.StartsWith("IndexTTS", StringComparison.OrdinalIgnoreCase))
        {
            var rest = directoryName["IndexTTS".Length..].Trim();
            return rest.Length == 0 ? "IndexTTS" : "IndexTTS " + rest;
        }

        if (directoryName.StartsWith("qwen3-tts", StringComparison.OrdinalIgnoreCase))
        {
            var rest = directoryName["qwen3-tts".Length..].Trim('-', '_', ' ');
            return rest.Length == 0 ? "Qwen3-TTS" : "Qwen3-TTS " + rest;
        }

        if (directoryName.StartsWith("VoxCPM", StringComparison.OrdinalIgnoreCase))
        {
            var rest = directoryName["VoxCPM".Length..].Trim();
            return rest.Length == 0 ? "VoxCPM" : "VoxCPM " + rest;
        }

        return directoryName;
    }
}
