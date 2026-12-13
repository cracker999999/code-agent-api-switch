using System.Text;
using System.Text.RegularExpressions;
using APISwitch.Models;
using APISwitch.Services.Parsers;
using Markdig;
using Markdig.Extensions.EmphasisExtras;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace APISwitch.Services;

// 把会话消息映射为展示模型。分派规则原先在 WPF / Avalonia 两份 code-behind 里各写一遍,统一到这里。
public static class SessionMessageViewBuilder
{
    private const string TimestampFormat = "yyyy/M/d HH:mm:ss";
    private static readonly MarkdownPipeline MarkdownPipeline = new MarkdownPipelineBuilder()
        .DisableHtml()
        .UsePipeTables()
        .UseEmphasisExtras(EmphasisExtraOptions.Strikethrough)
        .Build();

    public static List<SessionMessageView> Build(string? providerId, IReadOnlyList<SessionMessage> messages)
    {
        // 并行调用的结果可能乱序返回，只按唯一 ID 配对；重复或缺失 ID 的记录原样保留。
        var calls = messages.Where(message => message.ToolName is not null && !string.IsNullOrWhiteSpace(message.ToolCallId))
            .ToLookup(message => message.ToolCallId!, StringComparer.Ordinal);
        var results = messages.Where(message => string.Equals(message.Role, "tool", StringComparison.OrdinalIgnoreCase) &&
                                               !string.IsNullOrWhiteSpace(message.ToolCallId))
            .ToLookup(message => message.ToolCallId!, StringComparer.Ordinal);
        var pairs = calls.Where(call => call.Count() == 1 && results[call.Key].Count() == 1)
            .ToDictionary(call => call.Single(), call => results[call.Key].Single());
        var pairedResults = pairs.Values.ToHashSet();

        var views = new List<SessionMessageView>(messages.Count);
        for (var index = 0; index < messages.Count; index++)
        {
            var message = messages[index];
            if (pairedResults.Contains(message))
            {
                continue;
            }

            if (message.ToolName is not null)
            {
                pairs.TryGetValue(message, out var result);
                views.Add(NewToolGroup(message, result, SessionService.IsCodex(providerId)));
            }
            else
            {
                views.Add(BuildOne(message, index, providerId));
            }
        }

        return views;
    }

    private static SessionMessageView BuildOne(SessionMessage message, int index, string? providerId)
    {
        var timestampText = message.Timestamp.HasValue
            ? message.Timestamp.Value.ToString(TimestampFormat)
            : string.Empty;

        if (message.Plan is not null)
        {
            return new PlanMessageView
            {
                Title = "Updated Plan",
                Content = message.Content,
                TimestampText = timestampText,
                Steps = message.Plan
            };
        }

        if (string.Equals(message.Role, "tool", StringComparison.OrdinalIgnoreCase))
        {
            // 带图片的工具结果必须直接可见,折叠起来用户看不到图。
            return message.ImageDataUrls.Count > 0
                ? NewBubble(message, timestampText, isUser: false)
                : NewCollapsed("工具", message.Content, timestampText);
        }

        if (string.Equals(message.Role, "error", StringComparison.OrdinalIgnoreCase))
        {
            return new ErrorMessageView
            {
                Title = "错误",
                Content = message.Content,
                TimestampText = timestampText
            };
        }

        if (string.Equals(message.Role, "developer", StringComparison.OrdinalIgnoreCase))
        {
            // Codex 与 Grok 的首条 developer 消息是系统指令,折叠显示;Claude 会话没有这个约定。
            var isCodex = SessionService.IsCodex(providerId);
            var isFirstInstruction = index == 0 && (isCodex || SessionService.IsGrok(providerId));
            // Codex 的多代理角色指令可能不在首条，按完整标签块识别，带图片的消息仍直接显示。
            var content = message.Content.AsSpan().Trim();
            var isMultiAgentRole = content.StartsWith("<multi_agent_role>", StringComparison.Ordinal) &&
                                   content.EndsWith("</multi_agent_role>", StringComparison.Ordinal);
            if (isFirstInstruction || (isCodex && message.ImageDataUrls.Count == 0 &&
                                       (message.IsPonytailInstruction || isMultiAgentRole)))
            {
                return NewCollapsed("developer", message.Content, timestampText);
            }
        }

        var isUser = string.Equals(message.Role, "user", StringComparison.OrdinalIgnoreCase);
        return NewBubble(message, timestampText, isUser);
    }

    private static CollapsedMessageView NewToolGroup(SessionMessage call, SessionMessage? result, bool isCodex)
    {
        var resultText = result is null
            ? "未找到对应结果"
            : $"结果{(result.IsToolError ? "（错误）" : string.Empty)} {result.Timestamp?.ToString(TimestampFormat)}\n{result.Content}";
        return new CollapsedMessageView
        {
            Title = GetToolTitle(call, isCodex),
            Content = string.IsNullOrWhiteSpace(call.Content) ? resultText : $"调用\n{call.Content}\n\n{resultText}",
            TimestampText = call.Timestamp?.ToString(TimestampFormat) ?? string.Empty,
            ImageDataUrls = result?.ImageDataUrls ?? [],
            // 图片结果继续直接可见，纯文本工具组沿用默认折叠和延迟创建控件。
            IsExpanded = result?.ImageDataUrls.Count > 0
        };
    }

    private static string GetToolTitle(SessionMessage call, bool isCodex)
    {
        var title = $"工具 · {call.ToolName}";
        if (!isCodex || call.ToolName is not ("exec" or "functions.exec"))
        {
            return title;
        }

        // shortcut: 只摘要 tools/functions 的直接调用和字面量命令；需解析动态参数时再扩展语法识别。
        // 跳过注释，把字符串作为整体读取，避免将命令或补丁里的示例误识别为工具调用。
        var tokens = CodexScriptTokenizer.Tokenize(call.Content);
        var summaries = new List<string>();
        for (var index = 0; index + 3 < tokens.Length; index++)
        {
            if (tokens[index].Value is not ("tools" or "functions") ||
                (index > 0 && tokens[index - 1].Value == ".") ||
                tokens[index + 1].Value != "." || !tokens[index + 2].Groups["identifier"].Success ||
                tokens[index + 3].Value != "(")
            {
                continue;
            }

            var summary = tokens[index + 2].Value;
            if (summary == "exec_command" && index + 4 < tokens.Length && tokens[index + 4].Value == "{")
            {
                var depth = 1;
                for (var argument = index + 5; argument + 3 < tokens.Length && depth > 0; argument++)
                {
                    var value = tokens[argument].Value;
                    if (value is "{" or "[" or "(") depth++;
                    if (value is "}" or "]" or ")") depth--;
                    if (depth == 1 && value is ("cmd" or "\"cmd\"" or "'cmd'") &&
                        tokens[argument - 1].Value is ("{" or ",") && tokens[argument + 1].Value == ":" &&
                        tokens[argument + 2].Groups["literal"].Success &&
                        tokens[argument + 3].Value is ("," or "}"))
                    {
                        summary += ": " + tokens[argument + 2].Value[1..^1];
                        break;
                    }
                }
            }

            summaries.Add(summary);
        }

        var preview = summaries.Count > 0
            ? string.Join("；", summaries)
            : tokens.Length > 0 ? call.Content[tokens[0].Index..] : string.Empty;
        preview = Regex.Replace(preview, @"\s+", " ").Trim();
        if (preview.Length > 80)
        {
            preview = preview[..80] + "…";
        }

        return preview.Length > 0 ? $"工具 · {preview}" : "工具";
    }

    private static BubbleMessageView NewBubble(SessionMessage message, string timestampText, bool isUser) => new()
    {
        Title = SessionService.GetRoleDisplayName(message.Role),
        Content = message.Content,
        TimestampText = timestampText,
        IsUser = isUser,
        // 只渲染助手回复；纯文本沿用原控件，保留原有空白和换行。
        IsMarkdown = string.Equals(message.Role, "assistant", StringComparison.OrdinalIgnoreCase)
            && ContainsMarkdown(message.Content),
        ImageDataUrls = message.ImageDataUrls
    };

    private static bool ContainsMarkdown(string content) =>
        Markdown.Parse(content, MarkdownPipeline).Any(block =>
            block is not ParagraphBlock paragraph ||
            paragraph.Inline?.Any(inline => inline is not (LiteralInline or LineBreakInline)) == true);

    // MdXaml 1.27 与 Markdown.Avalonia 11.0.3 不识别 \$ 转义，会连反斜杠一起显示。
    // 按 CommonMark 定位真正的转义再删除反斜杠，代码块、行内代码和 \\$ 保持原样；复制原文仍用未处理的正文。
    public static string UnescapeDollarSigns(string content)
    {
        if (!content.Contains(@"\$", StringComparison.Ordinal))
        {
            return content;
        }

        var builder = new StringBuilder(content);
        // 从后往前删除，前面转义的位置不受影响。
        foreach (var backslash in Markdown.Parse(content, MarkdownPipeline).Descendants<LiteralInline>()
                     .Where(literal => literal.IsFirstCharacterEscaped && literal.Content.CurrentChar == '$')
                     .Select(literal => literal.Span.Start)
                     .OrderDescending())
        {
            builder.Remove(backslash, 1);
        }

        return builder.ToString();
    }

    private static CollapsedMessageView NewCollapsed(string title, string content, string timestampText) => new()
    {
        Title = title,
        Content = content,
        TimestampText = timestampText
    };
}
