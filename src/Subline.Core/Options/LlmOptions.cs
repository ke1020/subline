namespace Subline.Core;

public sealed class LlmOptions
{
    public string Endpoint { get; set; } = "https://api.openai.com/v1";
    public string Model { get; set; } = "gpt-4o-mini";
    public string ApiKeyEnvironmentVariable { get; set; } = "SUBLINE_LLM_API_KEY";
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(60);
    public int MaxRetries { get; set; } = 2;
    public bool DisableThinking { get; set; } = true;
    public double Temperature { get; set; } = 0.2;
}