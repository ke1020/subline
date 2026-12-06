namespace Subline.Core;

/// <summary>本地翻译模型（llama.cpp）的推理参数。</summary>
public sealed class LlmOptions
{
    public double Temperature { get; set; } = 0.2;
}
