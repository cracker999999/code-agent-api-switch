namespace APISwitch.Models;

public class SessionMessage
{
    public string Role { get; set; } = string.Empty;

    public string Content { get; set; } = string.Empty;

    internal bool IsCodexInputInstruction { get; set; }

    internal bool IsClaudeApiError { get; set; }

    internal bool IsRepresentedInPlan { get; set; }

    public List<string> ImageDataUrls { get; set; } = new();

    public string? PlanTitle { get; set; }

    public List<SessionPlanStep>? Plan { get; set; }

    public DateTime? Timestamp { get; set; }

    // 调用与结果共用 ID；ToolName 仅在调用端设置，缺少 ID 时也保留调用本身。
    public string? ToolCallId { get; set; }

    public string? ToolName { get; set; }

    public bool IsToolError { get; set; }
}

public sealed record SessionPlanStep(string Step, string Status)
{
    public bool IsCompleted => Status == "completed";

    public bool IsInProgress => Status == "in_progress";

    public string Marker => Status switch
    {
        "completed" => "✓",
        "in_progress" => "▶",
        _ => "○"
    };
}
