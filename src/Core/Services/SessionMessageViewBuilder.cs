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
    private const int LongContentLength = 8_192;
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
                // 任务卡片已展示这次变更，只省略能唯一配对的纯文字工具组。
                if (result is { IsRepresentedInPlan: true, ImageDataUrls.Count: 0 })
                {
                    continue;
                }

                views.Add(NewToolGroup(message, result, providerId));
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
                Title = string.IsNullOrWhiteSpace(message.PlanTitle) ? "Updated Plan" : message.PlanTitle,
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

        var isUser = string.Equals(message.Role, "user", StringComparison.OrdinalIgnoreCase);
        // AGENTS.md 和 Ponytail 指令沿用各自的角色标题，带图片的消息仍直接显示。
        if (message.IsCodexInputInstruction && message.ImageDataUrls.Count == 0 && SessionService.IsCodex(providerId))
        {
            return NewCollapsed(SessionService.GetRoleDisplayName(message.Role), message.Content, timestampText, isUser);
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
            if (isFirstInstruction || (isCodex && message.ImageDataUrls.Count == 0 && isMultiAgentRole))
            {
                return NewCollapsed("developer", message.Content, timestampText);
            }
        }

        return NewBubble(message, timestampText, isUser);
    }

    private static CollapsedMessageView NewToolGroup(SessionMessage call, SessionMessage? result, string? providerId)
    {
        var input = call.Content;
        if (SessionService.IsClaude(providerId) && string.Equals(call.ToolName, "PowerShell", StringComparison.OrdinalIgnoreCase))
        {
            // 先跳过 JSON 中成对的反斜杠，避免把路径里的 \\new 或脚本中的字面量 \\n 拆行。
            input = Regex.Replace(input, @"\\\\|\\r\\n|\\n", match => match.Value == @"\\" ? @"\\" : "\n");
        }

        var resultText = result is null
            ? "未找到对应结果"
            : $"结果{(result.IsToolError ? "（错误）" : string.Empty)} {result.Timestamp?.ToString(TimestampFormat)}\n{result.Content}";
        return new CollapsedMessageView
        {
            Title = GetToolTitle(call, SessionService.IsCodex(providerId)),
            Content = string.IsNullOrWhiteSpace(input) ? resultText : $"调用\n{input}\n\n{resultText}",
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

    private static BubbleMessageView NewBubble(SessionMessage message, string timestampText, bool isUser)
    {
        // 超长 assistant 回复或 Claude API 错误可能回显整份日志。先限制首行长度，避免滚动到该条时同步排版整份内容。
        var content = message.Content;
        var summarize = content.Length > LongContentLength &&
                        (message.IsClaudeApiError || string.Equals(message.Role, "assistant", StringComparison.OrdinalIgnoreCase));
        if (summarize)
        {
            const int limit = 256;
            var end = content.AsSpan(0, limit).IndexOfAny('\r', '\n');
            if (end < 0)
            {
                // 截断位置不能拆开 emoji 等字符的 UTF-16 代理对。
                end = char.IsHighSurrogate(content[limit - 1]) ? limit - 1 : limit;
            }

            content = content[..end] + "…";
        }

        return new BubbleMessageView
        {
            Title = SessionService.GetRoleDisplayName(message.Role),
            Content = content,
            FullContent = summarize ? message.Content : null,
            TimestampText = timestampText,
            IsUser = isUser,
            // 只渲染助手回复；纯文本沿用原控件，保留原有空白和换行。
            IsMarkdown = !summarize && string.Equals(message.Role, "assistant", StringComparison.OrdinalIgnoreCase)
                && ContainsMarkdown(content),
            ImageDataUrls = message.ImageDataUrls
        };
    }

    private static bool ContainsMarkdown(string content) =>
        Markdown.Parse(content, MarkdownPipeline).Any(block =>
            block is not ParagraphBlock paragraph ||
            paragraph.Inline?.Any(inline => inline is not (LiteralInline or LineBreakInline)) == true);

    // 渲染前修正 MdXaml 1.27 与 Markdown.Avalonia 11.0.3 和 CommonMark 的差异；复制原文仍用未处理的正文。
    public static string PrepareMarkdownForRendering(string content) =>
        UnescapeDollarSigns(SplitEmphasisAroundCode(content));

    // 两个库都先切出行内代码和链接，再在剩余片段里配对 **，强调里夹代码或链接时两侧各剩半个 ** 原样显示。
    // 按 CommonMark 找到这类强调，在代码和链接两侧断开再接上：**a `c` b** 改为 **a** `c` **b**，代码本身不加粗。
    private static string SplitEmphasisAroundCode(string content)
    {
        if (!content.Contains('`') && !content.Contains('['))
        {
            return content;
        }

        var builder = new StringBuilder(content);
        // 只改写外层没有强调的强调，嵌套的在递归里处理，改写区间互不重叠；从后往前替换，前面的位置不受影响。
        // ContainsParentOfType 会把节点自身算进去，所以从父节点开始查。
        foreach (var emphasis in Markdown.Parse(content, MarkdownPipeline).Descendants<EmphasisInline>()
                     .Where(emphasis => emphasis.Parent?.ContainsParentOfType<EmphasisInline>() == false &&
                                        ContainsParsedFirst(emphasis))
                     .OrderByDescending(emphasis => emphasis.Span.Start))
        {
            builder.Remove(emphasis.Span.Start, emphasis.Span.Length)
                .Insert(emphasis.Span.Start, string.Concat(SplitEmphasis(content, emphasis)));
        }

        return builder.ToString();
    }

    // 两个库先于强调解析的行内元素：行内代码、链接和图片。
    private static bool IsParsedFirst(Inline inline) => inline is CodeInline or LinkInline;

    private static bool ContainsParsedFirst(EmphasisInline emphasis) =>
        emphasis.Any(child => IsParsedFirst(child) || (child is EmphasisInline nested && ContainsParsedFirst(nested)));

    // 返回交替的文字和断点 [文字, 断点, 文字, ...]，首尾都是文字；文字已补上本层及内层的分隔符。
    private static List<string> SplitEmphasis(string content, EmphasisInline emphasis)
    {
        var delimiter = new string(emphasis.DelimiterChar, emphasis.DelimiterCount);
        var segments = new List<string> { string.Empty };
        var position = emphasis.Span.Start + delimiter.Length;
        foreach (var child in emphasis)
        {
            // 子节点之间的源码只出现在换行后（引用的 "> "、续行缩进），并入前面的换行断点，避免被包进分隔符。
            var gap = content[position..child.Span.Start];
            if (segments.Count > 1 && segments[^1].Length == 0)
            {
                segments[^2] += gap;
            }
            else
            {
                segments[^1] += gap;
            }

            // 换行也作为断点，跨行强调按行分别包上分隔符。
            if (IsParsedFirst(child) || child is LineBreakInline)
            {
                segments.Add(content.Substring(child.Span.Start, child.Span.Length));
                segments.Add(string.Empty);
            }
            else if (child is EmphasisInline nested && ContainsParsedFirst(nested))
            {
                // 内层被断开时外层也要在同一处断开，内层首段并入当前文字。
                var nestedSegments = SplitEmphasis(content, nested);
                segments[^1] += nestedSegments[0];
                segments.AddRange(nestedSegments.Skip(1));
            }
            else
            {
                segments[^1] += content.Substring(child.Span.Start, child.Span.Length);
            }

            position = child.Span.End + 1;
        }

        segments[^1] += content[position..(emphasis.Span.End + 1 - delimiter.Length)];

        // 两个库不认紧贴空白的 **，空白移到分隔符外侧；纯空白段（如 **`c`** 的两侧）不加分隔符。
        for (var index = 0; index < segments.Count; index += 2)
        {
            var text = segments[index];
            var core = text.Trim();
            if (core.Length > 0)
            {
                var leading = text.Length - text.TrimStart().Length;
                var trailing = text.Length - text.TrimEnd().Length;
                segments[index] = text[..leading] + delimiter + core + delimiter + text[^trailing..];
            }
        }

        return segments;
    }

    // MdXaml 1.27 与 Markdown.Avalonia 11.0.3 不识别 \$ 转义，会连反斜杠一起显示。
    // 按 CommonMark 定位真正的转义再删除反斜杠，代码块、行内代码和 \\$ 保持原样。
    private static string UnescapeDollarSigns(string content)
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

    private static CollapsedMessageView NewCollapsed(string title, string content, string timestampText, bool isUser = false) => new()
    {
        Title = title,
        Content = content,
        IsUser = isUser,
        TimestampText = timestampText
    };
}
