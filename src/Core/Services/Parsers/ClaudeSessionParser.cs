using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using APISwitch.Models;

namespace APISwitch.Services.Parsers;

/// <summary>
/// Claude 会话解析器 - 封装所有 Claude JSONL 解析逻辑
/// </summary>
public class ClaudeSessionParser : BaseSessionParser, ISessionParser
{
    private const int HeadLineCount = 10;
    private const int TailLineCount = 30;

    // 匹配 Claude 本地斜杠命令的独立完整标签块，支持 name/message 任意先后及可选 args，避免误匹配混有正文的普通消息。
    private static readonly Regex LocalCommandBlockPattern = new(
        @"^\s*(?:<command-name>(?<name>[^<]*)</command-name>\s*<command-message>(?<message>[^<]*)</command-message>|<command-message>(?<message>[^<]*)</command-message>\s*<command-name>(?<name>[^<]*)</command-name>)(?:\s*<command-args>(?<args>(?:(?!</command-args>).)*)</command-args>)?\s*$",
        RegexOptions.Compiled | RegexOptions.Singleline);

    public SessionMeta? ParseSession(string filePath)
    {
        var (headLines, tailLines) = SessionFileUtils.ReadHeadAndTailLines(filePath, HeadLineCount, TailLineCount);

        string? sessionId = null;
        string? projectDir = null;
        string? customTitle = null;
        string? aiTitle = null;
        DateTime? createdAt = null;
        DateTime? lastActiveAt = null;
        var hasMessage = false;

        // 从头部行提取基本信息
        foreach (var line in headLines)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;

            sessionId ??= JsonFieldExtractor.FindString(root, "sessionId");
            projectDir ??= JsonFieldExtractor.FindString(root, "cwd");
            createdAt ??= JsonFieldExtractor.FindDateTime(root, "timestamp");

            if (!TryExtractMessage(root, out _))
            {
                continue;
            }

            hasMessage = true;
        }

        // 从尾部行提取会话标题和最后活跃时间
        for (var index = tailLines.Count - 1; index >= 0; index--)
        {
            var line = tailLines[index];
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;

            // 查找 custom-title 事件
            if (string.IsNullOrWhiteSpace(customTitle) &&
                JsonFieldExtractor.TryGetString(root, "type", out var lineType) &&
                string.Equals(lineType, "custom-title", StringComparison.OrdinalIgnoreCase) &&
                JsonFieldExtractor.TryGetString(root, "customTitle", out var parsedCustomTitle))
            {
                customTitle = parsedCustomTitle;
            }

            customTitle ??= JsonFieldExtractor.FindString(root, "customTitle");

            // 未手动重命名时，使用 Claude 自动生成的 aiTitle 作为会话标题。
            if (string.IsNullOrWhiteSpace(aiTitle) &&
                JsonFieldExtractor.TryGetString(root, "type", out var aiTitleLineType) &&
                string.Equals(aiTitleLineType, "ai-title", StringComparison.OrdinalIgnoreCase) &&
                JsonFieldExtractor.TryGetString(root, "aiTitle", out var parsedAiTitle))
            {
                aiTitle = parsedAiTitle;
            }

            aiTitle ??= JsonFieldExtractor.FindString(root, "aiTitle");

            // 查找最后活跃时间 (多个可能的字段名)
            lastActiveAt ??= FindDateTimeMultiple(root, "last_active_at", "lastActiveAt", "timestamp");

            if (TryExtractMessage(root, out _))
            {
                hasMessage = true;
            }
        }

        if (!hasMessage)
        {
            return null;
        }

        projectDir ??= string.Empty;
        var fallbackTime = File.GetLastWriteTime(filePath);
        var resolvedCreatedAt = createdAt ?? lastActiveAt ?? fallbackTime;
        var resolvedLastActiveAt = lastActiveAt ?? resolvedCreatedAt;
        var title = FirstNonEmpty(
            NormalizeTitleText(customTitle),
            NormalizeTitleText(aiTitle),
            BuildSessionTitle(projectDir, string.Empty));

        return new SessionMeta
        {
            ProviderId = SessionService.ProviderClaude,
            SessionId = sessionId ?? string.Empty,
            Title = title,
            ProjectDir = projectDir,
            CreatedAt = resolvedCreatedAt,
            LastActiveAt = resolvedLastActiveAt,
            SourcePath = Path.GetFullPath(filePath)
        };
    }

    public List<SessionMessage> LoadMessages(string filePath, CancellationToken cancellationToken = default)
    {
        var messages = new List<SessionMessage>();
        var calls = new Dictionary<string, TaskCall>();
        var tasks = new List<PlanTask>();
        DateTime? pendingPlanTime = null;

        try
        {
            foreach (var line in SessionFileUtils.EnumerateLinesShared(filePath, cancellationToken))
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                using var document = JsonDocument.Parse(line);
                var root = document.RootElement;
                // 完整快照优先，也作为后续增量更新的起点。
                if (TryReadTaskReminder(root, out var reminder))
                {
                    tasks = reminder;
                    pendingPlanTime = null;
                    messages.Add(BuildPlan(tasks, FindDateTimeMultiple(root, "timestamp", "created_at", "createdAt")));
                    continue;
                }

                // 只认记录顶层的错误标记，工具参数或普通回复中也可能包含同名字段。
                var isApiError = JsonFieldExtractor.TryGetProperty(root, "isApiErrorMessage", out var flag) &&
                                 flag.ValueKind == JsonValueKind.True;

                foreach (var message in ExtractMessages(root, calls))
                {
                    if (IsStandaloneLocalCommandStdout(message))
                    {
                        continue;
                    }

                    // 并行任务的结果会乱序返回，连续的成功结果只展示一张完整卡片。
                    if (message.Role == "tool" && message.ToolCallId is { } callId &&
                        calls.Remove(callId, out var call) && !message.IsToolError &&
                        ApplyTaskResult(root, call, tasks))
                    {
                        message.IsRepresentedInPlan = true;
                        pendingPlanTime = message.Timestamp;
                    }
                    else
                    {
                        FlushPlan();
                    }

                    message.IsClaudeApiError = isApiError && message.Role == "assistant" && message.ToolName is null;
                    FormatStandaloneLocalCommand(message);
                    messages.Add(message);
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new List<SessionMessage>();
        }

        FlushPlan();
        return messages;

        void FlushPlan()
        {
            if (pendingPlanTime.HasValue)
            {
                messages.Add(BuildPlan(tasks, pendingPlanTime));
                pendingPlanTime = null;
            }
        }
    }

    // 将独立的本地斜杠命令标签块格式化为 "/<command> <args>"，保留带正文、图片或其他角色的正常消息。
    private static void FormatStandaloneLocalCommand(SessionMessage message)
    {
        if (message.ToolName is not null ||
            message.ImageDataUrls.Count > 0 ||
            !string.Equals(message.Role, "user", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var trimmed = message.Content.AsSpan().Trim();
        if (!trimmed.StartsWith("<command-", StringComparison.Ordinal) || !trimmed.EndsWith(">", StringComparison.Ordinal))
        {
            return;
        }

        var match = LocalCommandBlockPattern.Match(message.Content);
        if (!match.Success)
        {
            return;
        }

        var command = FirstNonEmpty(
            match.Groups["name"].Value.Trim().TrimStart('/'),
            match.Groups["message"].Value.Trim().TrimStart('/'));
        if (command.Length == 0)
        {
            return;
        }

        var args = match.Groups["args"].Value.Trim();
        message.Content = args.Length > 0 ? $"/{command} {args}" : $"/{command}";
    }

    // 本地斜杠命令输出以 user 角色写入且不带 isMeta；仅过滤独立完整标签块，保留带正文、图片或其他角色的正常消息。
    private static bool IsStandaloneLocalCommandStdout(SessionMessage message)
    {
        if (message.ToolName is not null ||
            message.ImageDataUrls.Count > 0 ||
            !string.Equals(message.Role, "user", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        const string openTag = "<local-command-stdout>";
        const string closeTag = "</local-command-stdout>";
        var trimmed = message.Content.AsSpan().Trim();
        return trimmed.StartsWith(openTag, StringComparison.Ordinal) &&
               trimmed.EndsWith(closeTag, StringComparison.Ordinal) &&
               trimmed.IndexOf(closeTag, StringComparison.Ordinal) == trimmed.Length - closeTag.Length;
    }

    private static IEnumerable<SessionMessage> ExtractMessages(JsonElement root, Dictionary<string, TaskCall> calls)
    {
        var messageRoot = SelectMessageRoot(root);
        if (!JsonFieldExtractor.TryGetProperty(messageRoot, "content", out var content) ||
            content.ValueKind != JsonValueKind.Array ||
            !content.EnumerateArray().Any(item => JsonFieldExtractor.TryGetString(item, "type", out var type) &&
                (string.Equals(type, "tool_use", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(type, "tool_result", StringComparison.OrdinalIgnoreCase))))
        {
            if (TryExtractMessage(root, out var message))
            {
                yield return message;
            }

            yield break;
        }

        if (!TryExtractMessageHeader(root, out _, out var role, out var timestamp))
        {
            yield break;
        }

        var textItems = new List<JsonElement>();
        foreach (var item in content.EnumerateArray())
        {
            JsonFieldExtractor.TryGetString(item, "type", out var type);
            var isCall = string.Equals(type, "tool_use", StringComparison.OrdinalIgnoreCase);
            if (!isCall && !string.Equals(type, "tool_result", StringComparison.OrdinalIgnoreCase))
            {
                textItems.Add(item);
                continue;
            }

            // 同一条消息可以混合文字、图片和多个工具块；只拆工具，前后的普通内容保持原顺序。
            if (FlushText() is { } textMessage)
            {
                yield return textMessage;
            }

            var toolMessage = new SessionMessage
            {
                Role = isCall ? "assistant" : "tool",
                Timestamp = timestamp,
                ToolCallId = JsonFieldExtractor.TryGetString(item, isCall ? "id" : "tool_use_id", out var id) ? id : null
            };
            if (isCall)
            {
                toolMessage.ToolName = JsonFieldExtractor.TryGetString(item, "name", out var name) ? name : "unknown";
                toolMessage.Content = JsonFieldExtractor.TryGetProperty(item, "input", out var input) ? input.ToString() : string.Empty;
                if (toolMessage.ToolCallId is { } callId && name is "TaskCreate" or "TaskUpdate")
                {
                    JsonFieldExtractor.TryGetString(input, "activeForm", out var activeForm);
                    JsonFieldExtractor.TryGetString(input, "taskId", out var taskId);
                    calls[callId] = new TaskCall(name, taskId, activeForm);
                }
            }
            else
            {
                // 空结果也必须留下，否则会把已完成但没有输出的调用误判为缺少结果。
                TryExtractContent(item, out var resultText, out var images, out _);
                toolMessage.Content = resultText;
                toolMessage.ImageDataUrls = images;
                toolMessage.IsToolError = JsonFieldExtractor.TryGetProperty(item, "is_error", out var isError) && isError.ValueKind == JsonValueKind.True;
            }

            yield return toolMessage;
        }

        if (FlushText() is { } trailingText)
        {
            yield return trailingText;
        }

        SessionMessage? FlushText()
        {
            var hasContent = TryExtractContentItems(textItems, out var text, out var images, out _);
            textItems.Clear();
            return hasContent ? new SessionMessage
            {
                Role = NormalizeRole(role), Content = text, ImageDataUrls = images, Timestamp = timestamp
            } : null;
        }
    }

    private sealed record TaskCall(string Name, string TaskId, string ActiveForm);
    private sealed record PlanTask(string Id, SessionPlanStep Step, string ActiveForm);

    private static bool ApplyTaskResult(JsonElement root, TaskCall call, List<PlanTask> tasks)
    {
        if (!TryGetObject(root, "toolUseResult", out var result) ||
            (JsonFieldExtractor.TryGetProperty(result, "success", out var success) && success.ValueKind != JsonValueKind.True))
        {
            return false;
        }

        // TaskCreate 成功时才分配任务 ID，不能从调用顺序推断。
        if (call.Name == "TaskCreate")
        {
            if (!TryGetObject(result, "task", out var task) ||
                !JsonFieldExtractor.TryGetString(task, "id", out var id) ||
                !JsonFieldExtractor.TryGetString(task, "subject", out var subject) ||
                tasks.Any(item => item.Id == id))
            {
                return false;
            }

            tasks.Add(new PlanTask(id, new SessionPlanStep(subject, "pending"), call.ActiveForm));
            return true;
        }

        if (success.ValueKind != JsonValueKind.True ||
            !JsonFieldExtractor.TryGetString(result, "taskId", out var taskId) || taskId != call.TaskId ||
            !TryGetObject(result, "statusChange", out var change) ||
            !JsonFieldExtractor.TryGetString(change, "to", out var status) ||
            status is not ("pending" or "in_progress" or "completed"))
        {
            return false;
        }

        var index = tasks.FindIndex(task => task.Id == taskId);
        if (index < 0 || tasks[index].Step.Status == status)
        {
            return false;
        }

        var current = tasks[index];
        tasks[index] = current with
        {
            Step = current.Step with { Status = status },
            ActiveForm = FirstNonEmpty(call.ActiveForm, current.ActiveForm)
        };
        return true;
    }

    // Claude 用 attachment.task_reminder 保存计划快照：subject 是步骤名，activeForm 是当前进行中的标题。
    private static bool TryReadTaskReminder(JsonElement root, out List<PlanTask> reminder)
    {
        reminder = [];
        if (!TryGetObject(root, "attachment", out var attachment) ||
            !JsonFieldExtractor.TryGetString(attachment, "type", out var type) ||
            !string.Equals(type, "task_reminder", StringComparison.OrdinalIgnoreCase) ||
            !JsonFieldExtractor.TryGetProperty(attachment, "content", out var tasks) ||
            tasks.ValueKind != JsonValueKind.Array || tasks.GetArrayLength() == 0)
        {
            return false;
        }

        foreach (var task in tasks.EnumerateArray())
        {
            if (!JsonFieldExtractor.TryGetString(task, "subject", out var subject) ||
                !JsonFieldExtractor.TryGetString(task, "status", out var status))
            {
                return false;
            }

            status = status.ToLowerInvariant();
            if (status is not ("pending" or "in_progress" or "completed"))
            {
                return false;
            }

            JsonFieldExtractor.TryGetString(task, "id", out var id);
            JsonFieldExtractor.TryGetString(task, "activeForm", out var activeForm);
            reminder.Add(new PlanTask(id, new SessionPlanStep(subject, status), activeForm));
        }

        return true;
    }

    private static SessionMessage BuildPlan(List<PlanTask> tasks, DateTime? timestamp) => new()
    {
        Role = "assistant",
        PlanTitle = tasks.FirstOrDefault(task => task.Step.IsInProgress && !string.IsNullOrWhiteSpace(task.ActiveForm))?.ActiveForm,
        Plan = tasks.Select(task => task.Step).ToList(),
        Timestamp = timestamp
    };

    /// <summary>
    /// 提取 Claude 消息
    /// </summary>
    private static bool TryExtractMessage(JsonElement root, out SessionMessage message)
    {
        message = new SessionMessage();
        if (!TryExtractMessageHeader(root, out var messageRoot, out var role, out var timestamp))
        {
            return false;
        }

        if (!TryExtractContent(messageRoot, out var content, out var imageDataUrls, out var allToolResults))
        {
            return false;
        }

        // 如果是用户消息但全部是工具结果,则标记为 tool 角色
        if (string.Equals(role, "user", StringComparison.OrdinalIgnoreCase) && allToolResults)
        {
            role = "tool";
        }

        message = new SessionMessage
        {
            Role = NormalizeRole(role),
            Content = content,
            ImageDataUrls = imageDataUrls,
            Timestamp = timestamp
        };

        return true;
    }

    private static bool TryExtractMessageHeader(JsonElement root, out JsonElement messageRoot, out string role, out DateTime timestamp)
    {
        messageRoot = default;
        role = string.Empty;
        timestamp = default;

        // 跳过元数据行
        if (JsonFieldExtractor.FindBoolean(root, "isMeta") == true)
        {
            return false;
        }

        // 选择消息根节点 (可能在 root 或 root.message 下)
        messageRoot = SelectMessageRoot(root);
        role = JsonFieldExtractor.FindString(messageRoot, "role") ?? JsonFieldExtractor.FindString(root, "role") ?? string.Empty;
        if (string.IsNullOrWhiteSpace(role))
        {
            return false;
        }

        timestamp = FindDateTimeMultiple(root, "timestamp", "created_at", "createdAt", "last_active_at", "lastActiveAt")
            ?? DateTime.Now;
        return true;
    }

    /// <summary>
    /// 选择消息根节点 - Claude 消息可能嵌套在 message 字段下
    /// </summary>
    private static JsonElement SelectMessageRoot(JsonElement root)
    {
        if (TryGetObject(root, "message", out var message))
        {
            return message;
        }

        return root;
    }

    /// <summary>
    /// 提取 Claude 消息内容
    /// </summary>
    private static bool TryExtractContent(
        JsonElement messageRoot,
        out string content,
        out List<string> imageDataUrls,
        out bool allToolResults)
    {
        content = string.Empty;
        imageDataUrls = new List<string>();
        allToolResults = false;

        if (!JsonFieldExtractor.TryGetProperty(messageRoot, "content", out var contentElement))
        {
            // 回退到 text 字段
            if (JsonFieldExtractor.TryGetString(messageRoot, "text", out var textValue) && !string.IsNullOrWhiteSpace(textValue))
            {
                content = textValue.Trim();
                return true;
            }

            return false;
        }

        // content 是字符串
        if (contentElement.ValueKind == JsonValueKind.String)
        {
            content = (contentElement.GetString() ?? string.Empty).Trim();
            return !string.IsNullOrWhiteSpace(content);
        }

        // content 必须是数组
        if (contentElement.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        return TryExtractContentItems(contentElement.EnumerateArray(), out content, out imageDataUrls, out allToolResults);
    }

    private static bool TryExtractContentItems(
        IEnumerable<JsonElement> items,
        out string content,
        out List<string> imageDataUrls,
        out bool allToolResults)
    {
        imageDataUrls = new List<string>();
        var parts = new List<string>();
        var totalStructuredItems = 0;
        var toolResultItems = 0;

        // 遍历 content 数组
        foreach (var item in items)
        {
            if (item.ValueKind == JsonValueKind.Object)
            {
                totalStructuredItems++;
                var itemType = JsonFieldExtractor.FindString(item, "type");
                if (string.Equals(itemType, "tool_result", StringComparison.OrdinalIgnoreCase))
                {
                    toolResultItems++;
                }
            }

            if (TryExtractImageDataUrl(item, out var imageDataUrl))
            {
                imageDataUrls.Add(imageDataUrl);
                continue;
            }

            var part = ExtractText(item);
            if (!string.IsNullOrWhiteSpace(part))
            {
                parts.Add(part.Trim());
            }
        }

        allToolResults = totalStructuredItems > 0 && toolResultItems == totalStructuredItems;
        content = string.Join(Environment.NewLine, parts).Trim();
        return !string.IsNullOrWhiteSpace(content) || imageDataUrls.Count > 0;
    }

    /// <summary>
    /// 提取 Claude image 内容块并转换为渲染层使用的 data URL
    /// </summary>
    private static bool TryExtractImageDataUrl(JsonElement item, out string imageDataUrl)
    {
        imageDataUrl = string.Empty;
        if (item.ValueKind != JsonValueKind.Object ||
            !JsonFieldExtractor.TryGetString(item, "type", out var itemType) ||
            !string.Equals(itemType, "image", StringComparison.OrdinalIgnoreCase) ||
            !TryGetObject(item, "source", out var source) ||
            !JsonFieldExtractor.TryGetString(source, "type", out var sourceType) ||
            !string.Equals(sourceType, "base64", StringComparison.OrdinalIgnoreCase) ||
            !JsonFieldExtractor.TryGetString(source, "media_type", out var mediaType) ||
            !JsonFieldExtractor.TryGetString(source, "data", out var imageData))
        {
            return false;
        }

        // Claude 记录的是 MIME 类型和原始 Base64，现有图片控件接收完整 data URL。
        imageDataUrl = $"data:{mediaType.Trim()};base64,{imageData.Trim()}";
        return true;
    }

    /// <summary>
    /// 从 JSON 元素中提取文本内容 - 处理各种嵌套结构
    /// </summary>
    private static string ExtractText(JsonElement source, string? propertyName = null)
    {
        JsonElement target = source;
        if (!string.IsNullOrWhiteSpace(propertyName))
        {
            if (!JsonFieldExtractor.TryGetProperty(source, propertyName, out target))
            {
                return string.Empty;
            }
        }

        return target.ValueKind switch
        {
            JsonValueKind.String => target.GetString() ?? string.Empty,
            JsonValueKind.Array => string.Join(
                Environment.NewLine,
                target.EnumerateArray()
                    .Select(ExtractTextFromArrayItem)
                    .Where(text => !string.IsNullOrWhiteSpace(text))),
            JsonValueKind.Object => ExtractTextFromObject(target),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => target.ToString(),
            _ => string.Empty
        };
    }

    /// <summary>
    /// 从数组项中提取文本
    /// </summary>
    private static string ExtractTextFromArrayItem(JsonElement item)
    {
        if (item.ValueKind == JsonValueKind.Object &&
            JsonFieldExtractor.TryGetString(item, "type", out var itemType))
        {
            // tool_use 类型
            if (string.Equals(itemType, "tool_use", StringComparison.OrdinalIgnoreCase))
            {
                var toolName = JsonFieldExtractor.TryGetString(item, "name", out var parsedToolName) ? parsedToolName : "unknown";
                return $"[Tool: {toolName}]";
            }

            // tool_result 类型
            if (string.Equals(itemType, "tool_result", StringComparison.OrdinalIgnoreCase) &&
                JsonFieldExtractor.TryGetProperty(item, "content", out var toolContent))
            {
                return ExtractText(toolContent);
            }
        }

        return ExtractText(item);
    }

    /// <summary>
    /// 从对象中提取文本 - 按优先级尝试多个可能的字段
    /// </summary>
    private static string ExtractTextFromObject(JsonElement element)
    {
        // tool_use 类型特殊处理
        if (JsonFieldExtractor.TryGetString(element, "type", out var elementType) &&
            string.Equals(elementType, "tool_use", StringComparison.OrdinalIgnoreCase))
        {
            var toolName = JsonFieldExtractor.TryGetString(element, "name", out var parsedToolName) ? parsedToolName : "unknown";
            return $"[Tool: {toolName}]";
        }

        // 按优先级尝试各个文本字段
        if (JsonFieldExtractor.TryGetString(element, "text", out var textValue))
        {
            return textValue;
        }

        if (JsonFieldExtractor.TryGetString(element, "input_text", out var inputText))
        {
            return inputText;
        }

        if (JsonFieldExtractor.TryGetString(element, "output_text", out var outputText))
        {
            return outputText;
        }

        // 尝试嵌套的 content 字段
        if (JsonFieldExtractor.TryGetProperty(element, "content", out var contentElement))
        {
            var content = ExtractText(contentElement);
            if (!string.IsNullOrWhiteSpace(content))
            {
                return content;
            }
        }

        // 尝试嵌套的 output 字段
        if (JsonFieldExtractor.TryGetProperty(element, "output", out var outputElement))
        {
            var output = ExtractText(outputElement);
            if (!string.IsNullOrWhiteSpace(output))
            {
                return output;
            }
        }

        return string.Empty;
    }
}
