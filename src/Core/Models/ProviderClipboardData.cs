namespace APISwitch.Models;

public class ProviderClipboardData
{
    public string Name { get; set; } = string.Empty;

    public string BaseUrl { get; set; } = string.Empty;

    public bool UseChatCompletions { get; set; }

    public bool UseGeminiNative { get; set; }

    public bool ReplaceGeminiSystemPrompt { get; set; }

    public bool UseGeminiNonStreaming { get; set; }

    public string ApiKey { get; set; } = string.Empty;

    public string TestModel { get; set; } = string.Empty;

    public string Remark { get; set; } = string.Empty;
}
