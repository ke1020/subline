namespace Subline.Core;

/// <summary>
/// 在线模型平台的接入预设：选中后自动填好服务端点与默认模型，用户仍可继续手改。
/// 只收录 OpenAI Chat Completions 兼容协议的端点，与 <c>HttpLlmClient</c> 的实现保持一致。
/// </summary>
/// <param name="Id">稳定标识，同时用于按端点反查预设。</param>
/// <param name="Name">平台名（品牌名不翻译，为空表示「自定义」由界面取本地化文案）。</param>
/// <param name="Endpoint">服务端点（OpenAI 兼容基地址）。</param>
/// <param name="Model">默认模型；用户可在表单里改成该平台的其它模型。</param>
public sealed record ApiPlatformPreset(string Id, string Name, string Endpoint, string Model)
{
    /// <summary>自定义：不覆盖任何字段，端点与模型由用户自己填。</summary>
    public static ApiPlatformPreset Custom { get; } = new("custom", string.Empty, string.Empty, string.Empty);

    /// <summary>表单里「平台预设」下拉的固定顺序；自定义排在最前，避免误点覆盖已填内容。</summary>
    public static IReadOnlyList<ApiPlatformPreset> All { get; } = new[]
    {
        Custom,
        new ApiPlatformPreset("openai", "OpenAI", "https://api.openai.com/v1", "gpt-4o-mini"),
        new ApiPlatformPreset("deepseek", "DeepSeek", "https://api.deepseek.com", "deepseek-chat"),
        new ApiPlatformPreset("dashscope", "阿里云百炼", "https://dashscope.aliyuncs.com/compatible-mode/v1", "qwen-plus"),
        new ApiPlatformPreset("zhipu", "智谱 GLM", "https://open.bigmodel.cn/api/paas/v4", "glm-4-flash"),
        new ApiPlatformPreset("moonshot", "Moonshot", "https://api.moonshot.cn/v1", "moonshot-v1-8k"),
        new ApiPlatformPreset("siliconflow", "硅基流动", "https://api.siliconflow.cn/v1", "Qwen/Qwen2.5-7B-Instruct"),
        new ApiPlatformPreset("groq", "Groq", "https://api.groq.com/openai/v1", "llama-3.3-70b-versatile"),
        new ApiPlatformPreset("ollama", "Ollama（本地）", "http://localhost:11434/v1", "qwen2.5:7b")
    };

    /// <summary>按端点反查预设：忽略大小写与末尾斜杠，找不到时回落到 <see cref="Custom"/>。</summary>
    public static ApiPlatformPreset Match(string? endpoint)
    {
        var normalized = Normalize(endpoint);
        if (normalized.Length == 0)
        {
            return Custom;
        }

        foreach (var preset in All)
        {
            if (preset.Endpoint.Length > 0 && string.Equals(Normalize(preset.Endpoint), normalized,
                    StringComparison.OrdinalIgnoreCase))
            {
                return preset;
            }
        }

        return Custom;
    }

    private static string Normalize(string? endpoint)
        => string.IsNullOrWhiteSpace(endpoint) ? string.Empty : endpoint.Trim().TrimEnd('/');
}
