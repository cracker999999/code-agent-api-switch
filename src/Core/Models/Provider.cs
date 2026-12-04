namespace APISwitch.Models;

public class Provider
{
    public int Id { get; set; }

    public int ToolType { get; set; }

    public string Name { get; set; } = string.Empty;

    public string BaseUrl { get; set; } = string.Empty;

    public bool UseChatCompletions { get; set; }

    public bool UseGeminiNative { get; set; }

    public bool ReplaceGeminiSystemPrompt { get; set; }

    public bool UseGeminiNonStreaming { get; set; }

    public bool UsesProxy => UseChatCompletions || (ToolType is 0 or 1 && UseGeminiNative);

    public string AdapterDisplay => ToolType is 0 or 1 && UseGeminiNative ? "Gemini 适配" : "Chat 适配";

    public string ApiKey { get; set; } = string.Empty;

    public bool IsActive { get; set; }

    public int SortOrder { get; set; }

    public int TestStatus { get; set; }

    public bool IsTestSuccess => TestStatus == 1;

    public bool IsTestFailed => TestStatus == 2;

    public bool IsTestUntested => TestStatus == 0;

    public bool HasRemark => !string.IsNullOrWhiteSpace(Remark);

    public bool IsTesting { get; set; }

    public string ActivateButtonText => IsActive ? "使用中" : "启用";

    public string TestButtonText => IsTesting ? "测试中..." : "测试";

    public string TestModel { get; set; } = string.Empty;

    public string TestModelDisplay { get; set; } = string.Empty;

    public string Remark { get; set; } = string.Empty;

    public bool CanMoveUp { get; set; }

    public bool CanMoveDown { get; set; }
}
