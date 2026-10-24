namespace Subline.Ai.Tts;

/// <summary>
/// 扫描模型根目录下的本地 TTS 模型：每个子目录视为一个模型，
/// 依据 gguf 文件名推断 crispasr 后端与配套 codec 文件。
/// </summary>
public static class TtsModelLocator
{
    public const string IndexTtsBackend = "indextts";
    public const string VoxCpmBackend = "voxcpm2-tts";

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

        var codec = files.FirstOrDefault(file =>
            Path.GetFileName(file).Contains("bigvgan", StringComparison.OrdinalIgnoreCase));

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
        var indexTts = mainName.Contains("indextts", StringComparison.OrdinalIgnoreCase)
                       || codec is not null;

        var backend = indexTts ? IndexTtsBackend : VoxCpmBackend;

        return new TtsModelInfo(name, DisplayNameOf(name), backend, directory, main, codec);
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

        if (directoryName.StartsWith("VoxCPM", StringComparison.OrdinalIgnoreCase))
        {
            var rest = directoryName["VoxCPM".Length..].Trim();
            return rest.Length == 0 ? "VoxCPM" : "VoxCPM " + rest;
        }

        return directoryName;
    }
}
