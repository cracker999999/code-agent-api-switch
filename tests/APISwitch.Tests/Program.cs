using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using APISwitch.Models;
using APISwitch.Services;
using APISwitch.Services.Parsers;
using APISwitch.Utilities;
#if AVALONIA
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ColorTextBlock.Avalonia;
using SessionView = APISwitch.UI.Views.SessionView;
#else
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using SessionView = WPF.Views.SessionView;
#endif

internal static class Program
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string PixelImage = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAAAMSURBVBhXY0ADDAwAABIAAaMn47oAAAAASUVORK5CYII=";

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
#if AVALONIA
            AppBuilder.Configure<APISwitch.UI.App>().UsePlatformDetect().SetupWithoutStarting();
#else
            var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            application.Resources["SearchTextBoxStyle"] = new Style(typeof(TextBox));
            application.MainWindow = new Window();
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
#endif
            if (args.Contains("--measure-session-list"))
            {
                MeasureSessionList();
                return 0;
            }

#if !AVALONIA
            if (args.Contains("--measure-session-details"))
            {
                ReportMemory("before");
                for (var iteration = 0; iteration < 3; iteration++)
                {
                    var references = OpenAndCloseSessionWindow(measureMemory: true);
                    var timeout = Stopwatch.StartNew();
                    do
                    {
                        PumpDispatcher();
                        if (references.All(reference => !reference.IsAlive))
                        {
                            break;
                        }

                        Thread.Sleep(20);
                    } while (timeout.Elapsed < TimeSpan.FromSeconds(10));
                    ReportMemory($"closed-details-{iteration + 1}");
                    // 只依赖窗口自身的关闭回收，防止测试 GC 掩盖实际释放时机的问题。
                    Assert(references.All(reference => !reference.IsAlive), "详情关闭后窗口或消息未被回收。");
                }

                return 0;
            }
#endif

            CanceledReadsStopAndReleaseFile();
            ChunkedReadsPreserveLines();
            ParsersAndScansHonorCancellation();
            PlanCardsPreserveStepStates();
            ClaudeTaskRemindersRenderAsPlans();
            ClaudeTaskResultsRebuildPlans();
            ClaudeToolCallsStayPaired();
            ClaudePowerShellCallsRenderLineBreaks();
            ClaudeHeadersApplyToScanAndDetails();
            ClaudeLocalCommandStdoutIsFiltered();
            ClaudeLocalCommandTagsAreFormatted();
            ClaudeLongApiErrorsAreSummarized();
            CodexToolCallsStayPaired();
            CodexMultiAgentModeIsFiltered();
            CodexMultiAgentRoleDefaultsToCollapsed();
            CodexInputInstructionsDefaultToCollapsed();
            CodexExecTitlesDescribeCalls();
            CodexExecPlansIgnoreExamples();
            UnmatchedToolCallsStayVisible();
            SessionFileSizeSwitchesToMbAt1000Kb();
            SessionGroupSummaryCountsMatchedFilesOnce();
            ProviderDragControllerHandlesVirtualizedList();
            MarkdownLinkCommandValidatesTargets();
            MarkdownRenderingMatchesCommonMark();
#if !AVALONIA
            SessionDetailsScrollWithinLongMessages();
#endif
            for (var iteration = 0; iteration < 3; iteration++)
            {
                var references = OpenAndCloseSessionWindow();
                var timeout = Stopwatch.StartNew();
                do
                {
                    PumpDispatcher();
                    // 仅测试中强制回收，用弱引用区分真正泄漏和运行时暂留的堆空间。
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();
                    if (references.All(reference => !reference.IsAlive))
                    {
                        break;
                    }

                    Thread.Sleep(20);
                } while (timeout.Elapsed < TimeSpan.FromSeconds(10));

                Assert(references.All(reference => !reference.IsAlive),
                    $"第 {iteration + 1} 次关闭后仍有对象被引用（窗口、视图、消息控件、计划、旧集合、正文、终结后正文、占位集合、新集合）：{string.Join(", ", references.Select(reference => reference.IsAlive))}。");
            }

            Console.WriteLine("PASS: Claude/Codex 工具配对、计划状态、取消读取、释放文件、关闭清理及连续三次窗口/消息回收。");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static void CanceledReadsStopAndReleaseFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"apiswitch-memory-{Guid.NewGuid():N}.jsonl");
        try
        {
            File.WriteAllText(path, "first\nsecond\n", new UTF8Encoding(false));
            using var cancellation = new CancellationTokenSource();
            using (var lines = SessionFileUtils.EnumerateLinesShared(path, cancellation.Token).GetEnumerator())
            {
                Assert(lines.MoveNext() && lines.Current == "first", "逐行读取应保留消息顺序。");
                cancellation.Cancel();
                ExpectCanceled(() => lines.MoveNext());
            }

            using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void MeasureSessionList()
    {
        ReportMemory("before");
        for (var iteration = 0; iteration < 3; iteration++)
        {
            var reference = OpenAndCloseSessionList();
            PumpDispatcher();
            ReportMemory($"closed-{iteration + 1}");
            // 此路径不调用测试 GC，验证实际关闭流程已完成回收。
            Assert(!reference.IsAlive, "列表关闭后窗口仍被引用。");
        }

        var collections = GC.CollectionCount(GC.MaxGeneration);
        var pendingReference = CloseWhileListLoads();
        var timeout = Stopwatch.StartNew();
        while (GC.CollectionCount(GC.MaxGeneration) == collections)
        {
            Assert(timeout.Elapsed < TimeSpan.FromSeconds(10), "关闭后后台读取没有退出并触发回收。");
            PumpDispatcher();
            Thread.Sleep(10);
        }

        Assert(!pendingReference.IsAlive, "加载中关闭的窗口未被回收。");
        ReportMemory("closed-during-load");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CloseWhileListLoads()
    {
        var (window, _) = CreateSessionHost("codex");
        window.Show();
        window.Close();
        return new WeakReference(window);
    }

    private static void ChunkedReadsPreserveLines()
    {
        var path = Path.Combine(Path.GetTempPath(), $"apiswitch-lines-{Guid.NewGuid():N}.jsonl");
        try
        {
            foreach (var content in new[]
            {
                "", "\r\n", "first\rsecond\n\nthird\r\nlast",
                new string('中', 4095) + "\r\n尾行\n",
                string.Join('\n', Enumerable.Range(0, 50).Select(index => new string('文', index % 5 == 0 ? 90_000 : 32)))
            })
            {
                File.WriteAllText(path, content, new UTF8Encoding(true));
                var expected = new List<string>();
                using var reader = new StringReader(content);
                while (reader.ReadLine() is { } line)
                {
                    expected.Add(line);
                }

                Assert(SessionFileUtils.EnumerateLinesShared(path).SequenceEqual(expected), "分块读取改变了换行或 Unicode 内容。");
                var (head, tail) = SessionFileUtils.ReadHeadAndTailLines(path, 10, 30);
                Assert(head.SequenceEqual(expected.Take(10)) && tail.SequenceEqual(expected.TakeLast(30)), "大记录的头尾读取不完整。");
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference OpenAndCloseSessionList()
    {
        var (window, view) = CreateSessionHost("codex");
        window.Show();
        try
        {
            var timeout = Stopwatch.StartNew();
            while (GetControl<TextBlock>(view, "SessionCountTextBlock").Text!.Contains("加载"))
            {
                Assert(timeout.Elapsed < TimeSpan.FromSeconds(60), "会话列表加载超时。");
                PumpDispatcher();
                Thread.Sleep(10);
            }

            PumpDispatcher();
            ReportMemory("opened");
            return new WeakReference(window);
        }
        finally
        {
            window.Close();
        }
    }

    private static void ReportMemory(string stage)
    {
        using var process = Process.GetCurrentProcess();
        var heap = GC.GetGCMemoryInfo();
        Console.WriteLine($"{stage}: working={process.WorkingSet64 / 1048576d:F1} MB, private={process.PrivateMemorySize64 / 1048576d:F1} MB, managed={GC.GetTotalMemory(false) / 1048576d:F1} MB, committed={heap.TotalCommittedBytes / 1048576d:F1} MB");
    }

    private static void ParsersAndScansHonorCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var path = Path.Combine(Path.GetTempPath(), $"apiswitch-missing-{Guid.NewGuid():N}");
        ISessionParser[] parsers = [new CodexSessionParser(), new ClaudeSessionParser(), new GrokSessionParser()];
        foreach (var parser in parsers)
        {
            ExpectCanceled(() => parser.LoadMessages(path, cancellation.Token));
        }

        var service = new SessionService(path, path, path);
        ExpectCanceled(() => service.ScanCodexSessions(cancellation.Token));
        ExpectCanceled(() => service.ScanClaudeSessions(cancellation.Token));
        ExpectCanceled(() => service.ScanGrokSessions(cancellation.Token));
        foreach (var provider in new[] { "codex", "claude", "grok" })
        {
            ExpectCanceled(() => service.LoadMessages(provider, path, cancellation.Token));
        }
    }

    private static void PlanCardsPreserveStepStates()
    {
        var timestamp = new DateTime(2026, 12, 5, 14, 15, 0);
        List<SessionMessage> messages =
        [
            new() { Content = "保留说明", Timestamp = timestamp, Plan = [new("完成", "completed"), new("进行中", "in_progress"), new("待开始", "pending")] },
            new() { Plan = [] }
        ];
        var views = SessionMessageViewBuilder.Build("codex", messages).Cast<PlanMessageView>().ToArray();
        var plan = views[0];
        Assert(plan.Title == "Updated Plan" && plan.Content == "保留说明" && plan.HasExplanation &&
               plan.TimestampText == "2026/12/5 14:15:00", "计划卡片应保留原标题、说明和时间。");
        Assert(plan.Steps.Select(step => step.Marker).SequenceEqual(new[] { "✓", "▶", "○" }), "三种计划状态应使用各自的符号。");
        Assert(plan.Steps.Select(step => step.IsCompleted).SequenceEqual(new[] { true, false, false }) &&
               plan.Steps.Select(step => step.IsInProgress).SequenceEqual(new[] { false, true, false }), "进度条及文字强调应与步骤状态一致。");
        Assert(views[1].Steps.Count == 0 && !views[1].HasExplanation && !views[1].HasTimestamp && plan.Steps.Count == 3,
               "空计划应正常显示，后续计划不得覆盖之前的步骤。");
    }

    private static void ClaudeTaskRemindersRenderAsPlans()
    {
        var messages = LoadTestMessages(new ClaudeSessionParser(), """
            {"type":"attachment","timestamp":"2026-12-23T08:34:51.174Z","attachment":{"type":"task_reminder","content":[{"id":"1","subject":"P3-T1｜内容数据扩展","activeForm":"扩展六区 120 关与 8 种敌人行为数据","status":"in_progress"},{"id":"2","subject":"P3-T2｜魂契与构筑补齐","activeForm":"实现并配置全部 24 种魂契","status":"pending"},{"id":"3","subject":"P3-T3｜五区域美术批量生产","activeForm":"批量生成五区域美术资源","status":"completed"}]}}
            """);
        var plan = SessionMessageViewBuilder.Build("claude", messages).Single() as PlanMessageView;
        Assert(messages.Count == 1 && plan is not null &&
               plan.Title == "扩展六区 120 关与 8 种敌人行为数据" &&
               plan.Steps.Select(step => step.Step).SequenceEqual(new[] { "P3-T1｜内容数据扩展", "P3-T2｜魂契与构筑补齐", "P3-T3｜五区域美术批量生产" }) &&
               plan.Steps.Select(step => step.Marker).SequenceEqual(new[] { "▶", "○", "✓" }),
               "Claude task_reminder 应渲染为保留当前任务标题和各步骤状态的计划卡片。");
    }

    private static void ClaudeTaskResultsRebuildPlans()
    {
        var messages = LoadTestMessages(new ClaudeSessionParser(), """
            {"attachment":{"type":"task_reminder","content":[]}}
            {"role":"assistant","content":[{"type":"tool_use","id":"a","name":"TaskCreate","input":{"subject":"准备","activeForm":"正在准备"}},{"type":"tool_use","id":"b","name":"TaskCreate","input":{"subject":"检查","activeForm":"正在检查"}}]}
            {"role":"user","content":[{"type":"tool_result","tool_use_id":"a"}],"toolUseResult":{"task":{"id":"1","subject":"准备"}}}
            {"role":"user","content":[{"type":"tool_result","tool_use_id":"b"}],"toolUseResult":{"task":{"id":"2","subject":"检查"}}}
            {"role":"assistant","content":[{"type":"tool_use","id":"c","name":"TaskUpdate","input":{"taskId":"1","status":"completed"}},{"type":"tool_use","id":"d","name":"TaskUpdate","input":{"taskId":"2","status":"in_progress"}}]}
            {"role":"user","content":[{"type":"tool_result","tool_use_id":"d"}],"toolUseResult":{"success":true,"taskId":"2","statusChange":{"to":"in_progress"}}}
            {"role":"user","content":[{"type":"tool_result","tool_use_id":"c"}],"toolUseResult":{"success":true,"taskId":"1","statusChange":{"to":"completed"}}}
            {"role":"assistant","content":[{"type":"tool_use","id":"e","name":"TaskUpdate","input":{"taskId":"2","status":"completed"}}]}
            {"role":"user","content":[{"type":"tool_result","tool_use_id":"e","is_error":true,"content":"失败"}],"toolUseResult":{"success":false,"taskId":"2","statusChange":{"to":"completed"}}}
            """);
        var views = SessionMessageViewBuilder.Build("claude", messages);
        var plans = views.OfType<PlanMessageView>().ToArray();
        Assert(plans.Length == 2 && plans[0].Steps.Select(step => step.Step).SequenceEqual(new[] { "准备", "检查" }) &&
               plans[0].Steps.All(step => step.Status == "pending") && plans[1].Title == "正在检查" &&
               plans[1].Steps.Select(step => step.Marker).SequenceEqual(new[] { "✓", "▶" }),
               "缺少任务快照时，连续的成功结果应合并为一张卡片，乱序更新按任务 ID 生效，历史状态不变。");
        Assert(views.Count == 3 && views[^1] is CollapsedMessageView { Title: "工具 · TaskUpdate" } &&
               views[^1].Content.Contains("失败"),
               "已生成卡片的任务调用和结果不重复显示，失败的任务更新仍保留工具组。");

        messages = LoadTestMessages(new ClaudeSessionParser(), """
            {"role":"assistant","content":[{"type":"tool_use","id":"a","name":"TaskCreate","input":{"subject":"准备"}}]}
            {"role":"user","content":[{"type":"tool_result","tool_use_id":"a"}],"toolUseResult":{"task":{"id":"1","subject":"准备"}}}
            {"attachment":{"type":"task_reminder","content":[{"id":"1","subject":"准备","status":"completed"},{"id":"2","subject":"检查","activeForm":"正在检查","status":"pending"}]}}
            {"role":"assistant","content":[{"type":"tool_use","id":"b","name":"TaskUpdate","input":{"taskId":"2","status":"in_progress"}}]}
            {"role":"user","content":[{"type":"tool_result","tool_use_id":"b"}],"toolUseResult":{"success":true,"taskId":"2","statusChange":{"to":"in_progress"}}}
            """);
        plans = SessionMessageViewBuilder.Build("claude", messages).Cast<PlanMessageView>().ToArray();
        Assert(plans.Length == 2 && plans[0].Steps.Select(step => step.Marker).SequenceEqual(new[] { "✓", "○" }) &&
               plans[1].Title == "正在检查" && plans[1].Steps.Select(step => step.Marker).SequenceEqual(new[] { "✓", "▶" }),
               "紧随结果的完整快照应取代推算卡片，文件末尾的更新应在该快照上继续生效。");
    }

    private static void ClaudeToolCallsStayPaired()
    {
        var timestamp = new DateTime(2026, 12, 5, 14, 15, 0, DateTimeKind.Utc).ToLocalTime();
        var imageData = PixelImage[(PixelImage.IndexOf(',') + 1)..];
        var messages = LoadTestMessages(new ClaudeSessionParser(), $$$"""
            {"timestamp":"2026-12-05T14:15:00","message":{"role":"assistant","content":[{"type":"text","text":"开始"},{"type":"tool_use","id":"read-a","name":"Read","input":{"file_path":"a.txt"}},{"type":"text","text":"中间说明"},{"type":"tool_use","id":"read-b","name":"Read","input":{"file_path":"b.txt"}},{"type":"text","text":"调用完成"}]}}
            {"timestamp":"2026-12-05T14:15:01","message":{"role":"user","content":[{"type":"tool_result","tool_use_id":"read-b","is_error":true,"content":[{"type":"text","text":"denied-b"}]},{"type":"text","text":"继续"},{"type":"image","source":{"type":"base64","media_type":"image/png","data":"{{{imageData}}}"}},{"type":"tool_result","tool_use_id":"read-a","content":[{"type":"text","text":"content-a"},{"type":"image","source":{"type":"base64","media_type":"image/png","data":"{{{imageData}}}"}}]}]}}
            {"timestamp":"2026-12-05T14:15:02","message":{"role":"assistant","content":"完成"}}
            {"timestamp":"2026-12-05T14:15:03","message":{"role":"assistant","content":[{"type":"tool_use","id":"empty","name":"NoOutput","input":{}}]}}
            {"timestamp":"2026-12-05T14:15:04","message":{"role":"user","content":[{"type":"tool_result","tool_use_id":"empty","content":""}]}}
            """);
        var views = SessionMessageViewBuilder.Build("claude", messages);
        Assert(messages.Count == 11 && views.Count == 8, "Claude 应拆开多个工具块，并把每个结果归入对应调用。");
        var first = (CollapsedMessageView)views[1];
        var second = (CollapsedMessageView)views[3];
        Assert(first.Title == "工具 · Read" && second.Title == "工具 · Read" &&
               first.Content.Contains("a.txt") && first.Content.Contains("content-a") && !first.Content.Contains("denied-b") &&
               second.Content.Contains("b.txt") && second.Content.Contains("denied-b") && !second.Content.Contains("content-a"),
               "同名工具的结果即使逆序返回，也应按 ID 配对并按调用顺序显示。");
        Assert(first.TimestampText == timestamp.ToString("yyyy/M/d HH:mm:ss") &&
               first.Content.Contains(timestamp.AddSeconds(1).ToString("yyyy/M/d HH:mm:ss")) &&
               second.Content.Contains("结果（错误）"), "工具组应保留调用时间、结果时间及错误状态。");
        Assert(first.ImageDataUrls.SequenceEqual(new[] { PixelImage }) && first.IsExpanded && !second.IsExpanded,
               "图片结果应随工具组直接显示，纯文本结果默认折叠。");
        Assert(views[0].Content == "开始" && views[2].Content == "中间说明" && views[4].Content == "调用完成" &&
               views[5] is BubbleMessageView { IsUser: true } user && user.Content == "继续" &&
               user.ImageDataUrls.SequenceEqual(new[] { PixelImage }) && views[6].Content == "完成",
               "拆开工具后，混合消息中的普通文字、用户角色和图片应保持顺序。");
        Assert(messages[^1].Role == "tool" && messages[^1].Content.Length == 0 &&
               !views[^1].Content.Contains("未找到对应结果"), "Claude 的空结果也应完成配对。");
    }

    private static void ClaudePowerShellCallsRenderLineBreaks()
    {
        var messages = LoadTestMessages(new ClaudeSessionParser(), """
            {"role":"assistant","content":[{"type":"tool_use","id":"ps","name":"PowerShell","input":{"command":"@'\n    第一行\r\n\n'@ | C:\\new\\python.exe","description":"运行脚本"}},{"type":"tool_use","name":"Bash","input":{"command":"a\nb"}}]}
            {"role":"user","content":[{"type":"tool_result","tool_use_id":"ps","content":"结果\\n原文"}]}
            """);
        var views = SessionMessageViewBuilder.Build("claude", messages);
        Assert(views[0] is CollapsedMessageView { Title: "工具 · PowerShell", IsExpanded: false } ps &&
               ps.Content.Contains("@'\n    第一行\n\n'@") && ps.Content.Contains(@"C:\\new\\python.exe") &&
               ps.Content.Contains("运行脚本") && ps.Content.EndsWith(@"结果\n原文"),
               "Claude PowerShell 调用应显示换行、空行和缩进，保留路径、其他参数及结果原文。");
        Assert(messages[0].Content.Contains(@"@'\n") && views[1].Content.Contains(@"a\nb") &&
               SessionMessageViewBuilder.Build("codex", messages)[0].Content.Contains(@"@'\n"),
               "换行仅用于显示 Claude PowerShell 调用，不改变原始消息、其他工具或其他会话。");
    }

    private static void ClaudeHeadersApplyToScanAndDetails()
    {
        var parser = new ClaudeSessionParser();
        var timestamp = new DateTime(2026, 12, 5, 14, 15, 0, DateTimeKind.Utc).ToLocalTime();
        var path = Path.Combine(Path.GetTempPath(), $"apiswitch-headers-{Guid.NewGuid():N}.jsonl");
        try
        {
            object[] contents = ["正文", new[] { new { type = "tool_use", id = "read", name = "Read", input = new { path = "a.txt" } } }];
            foreach (var content in contents)
            {
                (object Record, bool Keep)[] cases =
                [
                    (new { role = "ASSISTANT", created_at = "2026-12-05T14:15:00Z", content }, true),
                    (new { role = "user", timestamp = "2026-12-05T14:15:00Z", message = new { role = "assistant", content } }, true),
                    (new { role = "assistant", createdAt = "2026-12-05T14:15:00Z", message = new { content } }, true),
                    (new { isMeta = true, message = new { role = "assistant", content } }, false),
                    (new { content }, false)
                ];
                foreach (var (record, keep) in cases)
                {
                    File.WriteAllText(path, JsonSerializer.Serialize(record), new UTF8Encoding(false));
                    var messages = parser.LoadMessages(path);
                    Assert(messages.Count == (keep ? 1 : 0) && (parser.ParseSession(path) is not null) == keep,
                           "普通消息和工具消息在扫描、详情中都应过滤元数据及无角色记录。");
                    if (keep)
                    {
                        Assert(messages[0].Role == "assistant" && messages[0].Timestamp == timestamp,
                               "消息头合并后应保留嵌套角色优先级、角色标准化和时间字段回退。");
                    }
                }
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void ClaudeLocalCommandStdoutIsFiltered()
    {
        var messages = LoadTestMessages(new ClaudeSessionParser(), $$$"""
            {"type":"user","timestamp":"2026-12-13T10:00:44Z","message":{"role":"user","content":"<local-command-stdout>Set model to {{{"\\u" + "001b"}}}[1mgemini-4-neon{{{"\\u" + "001b"}}}[22m</local-command-stdout>"}}
            {"type":"user","timestamp":"2026-12-13T10:00:45Z","message":{"role":"user","content":" \n<local-command-stdout></local-command-stdout>\n "}}
            {"type":"user","timestamp":"2026-12-13T10:00:46Z","message":{"role":"user","content":[{"type":"text","text":"<local-command-stdout>第一行\n第二行</local-command-stdout>"}]}}
            {"type":"user","timestamp":"2026-12-13T10:00:47Z","message":{"role":"user","content":"让 <local-command-stdout>...</local-command-stdout> 不渲染"}}
            {"type":"user","timestamp":"2026-12-13T10:00:48Z","message":{"role":"user","content":"<local-command-stdout>a</local-command-stdout> 补充 <local-command-stdout>b</local-command-stdout>"}}
            {"type":"user","timestamp":"2026-12-13T10:00:49Z","message":{"role":"user","content":"<local-command-stdout>未闭合"}}
            {"type":"user","timestamp":"2026-12-13T10:00:50Z","message":{"role":"user","content":[{"type":"text","text":"<local-command-stdout>带图</local-command-stdout>"},{"type":"image","source":{"type":"base64","media_type":"image/png","data":"{{{PixelImage.Split(',')[1]}}}"}}]}}
            {"type":"assistant","timestamp":"2026-12-13T10:00:51Z","message":{"role":"assistant","content":"<local-command-stdout>助手示例</local-command-stdout>"}}
            {"type":"user","timestamp":"2026-12-13T10:00:52Z","message":{"role":"user","content":[{"type":"tool_result","tool_use_id":"cmd-1","content":"<local-command-stdout>工具输出</local-command-stdout>"}]}}
            """);
        var views = SessionMessageViewBuilder.Build("claude", messages);
        Assert(messages.Count == 6 && views.Count == 6,
               "仅应过滤独立的 Claude local-command-stdout user 消息，其余正常消息、带图消息、助手和工具消息应保留。");
        Assert(messages[0].Content == "让 <local-command-stdout>...</local-command-stdout> 不渲染" &&
               messages[1].Content == "<local-command-stdout>a</local-command-stdout> 补充 <local-command-stdout>b</local-command-stdout>" &&
               messages[2].Content == "<local-command-stdout>未闭合" &&
               messages[3].ImageDataUrls.SequenceEqual(new[] { PixelImage }) &&
               messages[4].Role == "assistant" &&
               messages[5].Role == "tool",
               "保留的消息内容、图片、角色和顺序不得改变。");
    }

    private static void ClaudeLocalCommandTagsAreFormatted()
    {
        var messages = LoadTestMessages(new ClaudeSessionParser(), $$$"""
            {"type":"user","timestamp":"2026-12-13T10:00:44Z","message":{"role":"user","content":"<command-name>/model</command-name>\n            <command-message>model</command-message>\n            <command-args>gemini-4-neon-cc-format</command-args>"}}
            {"type":"user","timestamp":"2026-12-13T10:00:45Z","message":{"role":"user","content":"<command-name>/compact</command-name>\n            <command-message>compact</command-message>\n            <command-args></command-args>"}}
            {"type":"user","timestamp":"2026-12-13T10:00:46Z","message":{"role":"user","content":"<command-message>model</command-message>\n<command-name>/model</command-name>\n<command-args>a < b</command-args>"}}
            {"type":"user","timestamp":"2026-12-13T10:00:47Z","message":{"role":"user","content":"<command-name></command-name>\n<command-message>model</command-message>\n<command-args>fallback</command-args>"}}
            {"type":"user","timestamp":"2026-12-13T10:00:48Z","message":{"role":"user","content":"说明\n<command-name>/model</command-name>\n<command-message>model</command-message>\n<command-args>gemini-4-neon-cc-format</command-args>"}}
            {"type":"user","timestamp":"2026-12-13T10:00:49Z","message":{"role":"user","content":"<command-name>/model</command-name><command-message>model</command-message><command-args>a</command-args> 补充 <command-args>b</command-args>"}}
            {"type":"user","timestamp":"2026-12-13T10:00:50Z","message":{"role":"user","content":[{"type":"text","text":"<command-name>/model</command-name><command-message>model</command-message><command-args>img</command-args>"},{"type":"image","source":{"type":"base64","media_type":"image/png","data":"{{{PixelImage.Split(',')[1]}}}"}}]}}
            {"type":"assistant","timestamp":"2026-12-13T10:00:51Z","message":{"role":"assistant","content":"<command-name>/model</command-name><command-message>model</command-message><command-args>assistant</command-args>"}}
            {"type":"user","timestamp":"2026-12-13T10:00:52Z","message":{"role":"user","content":[{"type":"tool_result","tool_use_id":"cmd-2","content":"<command-name>/model</command-name><command-message>model</command-message><command-args>tool</command-args>"}]}}
            """);
        var views = SessionMessageViewBuilder.Build("claude", messages);
        Assert(messages.Count == 9 && views.Count == 9, "格式化命令消息不得增删消息数量。");
        Assert(views[0].Content == "/model gemini-4-neon-cc-format" &&
               views[1].Content == "/compact" &&
               views[2].Content == "/model a < b" &&
               views[3].Content == "/model fallback",
               "独立的 Claude 命令标签块应渲染为带斜杠的命令名和参数。");
        Assert(views[4].Content.StartsWith("说明", StringComparison.Ordinal) &&
               views[5].Content.Contains("补充", StringComparison.Ordinal) &&
               views[6].Content.Contains("<command-name>", StringComparison.Ordinal) &&
               views[7].Content.Contains("<command-name>", StringComparison.Ordinal) &&
               views[8].Content.Contains("<command-name>", StringComparison.Ordinal),
               "附带正文、重复块、带图、助手和工具消息应保持原文不变。");
    }

    private static void ClaudeLongApiErrorsAreSummarized()
    {
        static string Record(string text, bool isApiError) => JsonSerializer.Serialize(new
        {
            isApiErrorMessage = isApiError,
            message = new { role = "assistant", content = new[] { new { type = "text", text } } }
        });

        var content = "API Error: 500 **失败**\r\n请求正文：" + new string('x', 900_000);
        var singleLine = new string('a', 255) + "🚀" + new string('b', 8_192);
        var ordinary = "API Error: 500 **示例**\n" + new string('x', 8_000);
        var messages = LoadTestMessages(new ClaudeSessionParser(), string.Join('\n',
            Record(content, true), Record(singleLine, true), Record("API Error: 503\n重试", true), Record(ordinary, false)));
        var views = SessionMessageViewBuilder.Build("claude", messages).Cast<BubbleMessageView>().ToArray();
        Assert(views[0].FullContent == content && views[0].Content == "API Error: 500 **失败**…" && !views[0].IsMarkdown,
               "超长 Claude API 错误应只排版首行，并保留完整正文供复制。");
        Assert(views[1].Content == new string('a', 255) + "…" && views[1].FullContent == singleLine,
               "超长单行错误也应限制长度，且不能拆开表情字符。");
        Assert(views[2].Content == "API Error: 503\n重试" && views[2].FullContent is null &&
               views[3].Content == ordinary && views[3].IsMarkdown && views[3].FullContent is null,
               "短错误和包含错误示例的普通长回复应保留原有显示方式。");

        var codexContent = "[Tool result for Grep]\n" + new string('x', 32_000);
        var codexView = (BubbleMessageView)SessionMessageViewBuilder.Build("codex",
            [new() { Role = "assistant", Content = codexContent }]).Single();
        Assert(codexView.Content == "[Tool result for Grep]…" && codexView.FullContent == codexContent && !codexView.IsMarkdown,
               "超长 Codex/Claude assistant 回复应只显示首行，并保留完整正文供复制。");
    }

    private static void CodexToolCallsStayPaired()
    {
        var timestamp = new DateTime(2026, 12, 5, 14, 15, 0, DateTimeKind.Utc).ToLocalTime();
        var messages = LoadTestMessages(new CodexSessionParser(), $$$"""
            {"type":"response_item","timestamp":"2026-12-05T14:15:00","payload":{"type":"message","role":"developer","content":"系统指令"}}
            {"type":"response_item","timestamp":"2026-12-05T14:15:01","payload":{"type":"function_call","name":"read","call_id":"read-a","arguments":"{\"path\":\"a.txt\"}"}}
            {"type":"response_item","timestamp":"2026-12-05T14:15:02","payload":{"type":"function_call","name":"read","call_id":"read-b","arguments":"{\"path\":\"b.txt\"}"}}
            {"type":"response_item","timestamp":"2026-12-05T14:15:03","payload":{"type":"message","role":"assistant","content":"中间说明"}}
            {"type":"response_item","timestamp":"2026-12-05T14:15:04","payload":{"type":"function_call_output","call_id":"read-b","output":"denied-b","is_error":true}}
            {"type":"response_item","timestamp":"2026-12-05T14:15:05","payload":{"type":"function_call_output","call_id":"read-a","output":[{"type":"input_text","text":"content-a"},{"type":"input_image","image_url":"{{{PixelImage}}}"}]}}
            {"type":"response_item","timestamp":"2026-12-05T14:15:06","payload":{"type":"custom_tool_call","name":"exec","call_id":"exec-a","input":"text(await tools.exec_command({cmd: 'pwd'}));"}}
            {"type":"response_item","timestamp":"2026-12-05T14:15:07","payload":{"type":"custom_tool_call","name":"apply_patch","call_id":"patch-b","input":"*** Begin Patch\n*** End Patch"}}
            {"type":"response_item","timestamp":"2026-12-05T14:15:08","payload":{"type":"custom_tool_call_output","call_id":"patch-b","output":""}}
            {"type":"response_item","timestamp":"2026-12-05T14:15:09","payload":{"type":"custom_tool_call_output","call_id":"exec-a","output":"exec-result"}}
            {"type":"response_item","timestamp":"2026-12-05T14:15:10","payload":{"type":"function_call","name":"update_plan","call_id":"plan-a","arguments":"{\"plan\":[{\"step\":\"检查\",\"status\":\"in_progress\"}]}"}}
            {"type":"response_item","timestamp":"2026-12-05T14:15:11","payload":{"type":"message","role":"assistant","content":"完成"}}
            """);
        var views = SessionMessageViewBuilder.Build("codex", messages);
        Assert(messages.Count == 12 && views.Count == 8, "Codex 的 function 和 custom 调用均应与结果成组。");
        var first = (CollapsedMessageView)views[1];
        var second = (CollapsedMessageView)views[2];
        Assert(first.Title == "工具 · read" && first.Content.Contains("a.txt") && first.Content.Contains("content-a") &&
               !first.Content.Contains("denied-b") && second.Content.Contains("b.txt") && second.Content.Contains("denied-b") &&
               !second.Content.Contains("content-a") && second.Content.Contains("结果（错误）"),
               "Codex 同名工具的结果不得串到其他调用。");
        Assert(first.TimestampText == timestamp.AddSeconds(1).ToString("yyyy/M/d HH:mm:ss") &&
               first.Content.Contains(timestamp.AddSeconds(5).ToString("yyyy/M/d HH:mm:ss")) &&
               first.ImageDataUrls.SequenceEqual(new[] { PixelImage }) && first.IsExpanded,
               "Codex 工具组应保留图片和调用、结果各自的时间。");
        Assert(views[4] is CollapsedMessageView { Title: "工具 · exec_command: pwd", IsExpanded: false } exec &&
               exec.Content.Contains("tools.exec_command") && exec.Content.Contains("exec-result") &&
               views[5].Title == "工具 · apply_patch" && views[5].Content.Contains("*** Begin Patch") &&
               !views[5].Content.Contains("未找到对应结果"), "自定义工具应保留输入，并正确匹配空结果。");
        Assert(views[0] is CollapsedMessageView { Title: "developer" } && views[3].Content == "中间说明" &&
               views[6] is PlanMessageView { Title: "Updated Plan" } plan && plan.Steps[0].IsInProgress &&
               views[7].Content == "完成", "工具分组不得改变系统指令、普通消息和计划卡片。");
    }

    private static void CodexMultiAgentModeIsFiltered()
    {
        var messages = LoadTestMessages(new CodexSessionParser(), $$$"""
            {"type":"response_item","payload":{"type":"message","role":"user","content":"<multi_agent_mode>用户示例</multi_agent_mode>"}}
            {"type":"response_item","payload":{"type":"message","role":"developer","content":[{"type":"input_text","text":" \n<multi_agent_mode>第一行\n第二行</multi_agent_mode>  "}]}}
            {"type":"response_item","payload":{"type":"message","role":"developer","content":"<multi_agent_mode>a</multi_agent_mode>补充正文<multi_agent_mode>b</multi_agent_mode>"}}
            {"type":"response_item","payload":{"type":"message","role":"developer","content":"<multi_agent_mode>未闭合"}}
            {"type":"response_item","payload":{"type":"message","role":"developer","content":[{"type":"input_text","text":"<multi_agent_mode>带图</multi_agent_mode>"},{"type":"input_image","image_url":"{{{PixelImage}}}"}]}}
            """);
        var views = SessionMessageViewBuilder.Build("codex", messages);
        Assert(views.Count == 4 && views[0].Content == "<multi_agent_mode>用户示例</multi_agent_mode>" &&
               views[1].Content.Contains("补充正文") && views[2].Content == "<multi_agent_mode>未闭合" &&
               views[3] is BubbleMessageView bubble && bubble.ImageDataUrls.SequenceEqual(new[] { PixelImage }),
               "仅过滤独立的多代理模式指令，保留用户示例、附带正文、未闭合标签和图片。");
    }

    private static void CodexMultiAgentRoleDefaultsToCollapsed()
    {
        var messages = LoadTestMessages(new CodexSessionParser(), """
            {"type":"session_meta","payload":{"id":"multi-agent-test"}}
            {"type":"response_item","payload":{"type":"message","role":"developer","content":"系统指令"}}
            {"type":"response_item","payload":{"type":"message","role":"user","content":"项目指令"}}
            {"type":"response_item","timestamp":"2026-12-08T00:51:51Z","payload":{"type":"message","role":"developer","content":[{"type":"input_text","text":"<multi_agent_role>角色指令\n第二行</multi_agent_role>"}]}}
            """);
        Assert(messages.Count == 3, "第 4 行的多代理角色指令应保留为 developer 消息。");
        foreach (var provider in new[] { "codex", "claude", "grok" })
        {
            var views = SessionMessageViewBuilder.Build(provider, messages);
            Assert(views.Count == 3 && views[1] is BubbleMessageView,
                   "折叠不得删除消息或改变用户消息样式。");
            Assert((views[0] is CollapsedMessageView { IsExpanded: false }) == (provider != "claude"),
                   "首条 developer 消息应保留原有折叠规则。");
            Assert(provider == "codex"
                       ? views[2] is CollapsedMessageView { Title: "developer", IsExpanded: false }
                       : views[2] is BubbleMessageView,
                   "只有 Codex 的多代理角色指令应额外默认折叠。");
            Assert(views[2].Content == messages[2].Content &&
                   views[2].TimestampText == messages[2].Timestamp!.Value.ToString("yyyy/M/d HH:mm:ss"),
                   "折叠应保留完整正文和时间，供展开查看。");
        }

        var instruction = messages[2].Content;
        var padded = new SessionMessage { Role = "DEVELOPER", Content = $" \n{instruction}\n " };
        Assert(SessionMessageViewBuilder.Build("CODEX", [messages[1], padded])[1]
                   is CollapsedMessageView { IsExpanded: false },
               "标签识别应允许首尾空白，且不依赖固定行号或角色大小写。");

        SessionMessage[] ordinaryMessages =
        [
            new() { Role = "developer", Content = "普通指令" },
            new() { Role = "developer", Content = "<multi_agent_role>未闭合" },
            new() { Role = "developer", Content = "说明：" + instruction },
            new() { Role = "developer", Content = instruction + "补充正文" },
            new() { Role = "user", Content = instruction },
            new() { Role = "assistant", Content = instruction },
            new() { Role = "developer", Content = instruction, ImageDataUrls = [PixelImage] }
        ];
        foreach (var message in ordinaryMessages)
        {
            Assert(SessionMessageViewBuilder.Build("codex", [messages[1], message])[1]
                       is BubbleMessageView bubble && bubble.Content == message.Content &&
                   bubble.ImageDataUrls.SequenceEqual(message.ImageDataUrls),
                   "普通消息、非 developer、非完整标签块和图片消息应继续直接显示。");
        }
    }

    private static void CodexInputInstructionsDefaultToCollapsed()
    {
        var messages = LoadTestMessages(new CodexSessionParser(), $$$"""
            {"type":"response_item","payload":{"type":"message","role":"user","content":[{"type":"input_text","text":"PONYTAIL MODE ACTIVE"}]}}
            {"type":"response_item","timestamp":"2026-12-09T06:00:17.502Z","payload":{"type":"message","role":"developer","content":[{"type":"input_text","text":"PONYTAIL MODE ACTIVE — level: full\n正文"}]}}
            {"type":"response_item","payload":{"type":"message","role":"developer","content":[{"type":"input_text","text":"引用：PONYTAIL MODE ACTIVE"}]}}
            {"type":"response_item","payload":{"type":"message","role":"developer","content":[{"type":"output_text","text":"PONYTAIL MODE ACTIVE"}]}}
            {"type":"response_item","payload":{"type":"message","role":"developer","content":[{"type":"input_text","text":" "},{"type":"input_text","text":"PONYTAIL MODE ACTIVE"}]}}
            {"type":"response_item","payload":{"type":"message","role":"developer","content":[{"type":"input_text","text":"PONYTAIL MODE ACTIVE"},{"type":"input_image","image_url":"{{{PixelImage}}}"}]}}
            {"type":"response_item","payload":{"type":"message","role":"developer","content":[{"type":"input_text","text":"PONYTAIL MODE ACTIVE"},{"type":"input_text","text":"补充指令"}]}}
            {"type":"response_item","timestamp":"2026-12-15T01:00:00Z","payload":{"type":"message","role":"user","content":[{"type":"input_text","text":"# AGENTS.md instructions for E:\\APISwitch\n项目规则"},{"type":"input_text","text":"附加上下文"}]}}
            {"type":"response_item","payload":{"type":"message","role":"user","content":[{"type":"input_text","text":"引用：# AGENTS.md instructions"}]}}
            {"type":"response_item","payload":{"type":"message","role":"user","content":[{"type":"output_text","text":"# AGENTS.md instructions"}]}}
            {"type":"response_item","payload":{"type":"message","role":"user","content":[{"type":"input_text","text":"# AGENTS.md instructions"},{"type":"input_image","image_url":"{{{PixelImage}}}"}]}}
            """);
        var views = SessionMessageViewBuilder.Build("codex", messages);
        Assert(views.Count == 11 && views[0] is BubbleMessageView && views.Skip(2).Take(4).All(view => view is BubbleMessageView),
               "用户消息、引用、非首项 input_text 和带图片消息不应折叠。");
        foreach (var index in new[] { 1, 6 })
        {
            Assert(views[index] is CollapsedMessageView { Title: "developer", IsUser: false, IsExpanded: false } &&
                   views[index].Content == messages[index].Content &&
                   views[index].TimestampText == messages[index].Timestamp!.Value.ToString("yyyy/M/d HH:mm:ss"),
                   "每次出现的 Ponytail 指令都应默认折叠，保留完整正文和时间。");
        }

        Assert(views[7] is CollapsedMessageView { Title: "用户", IsUser: true, IsExpanded: false, HasTimestamp: true } &&
               views[7].Content == messages[7].Content && views[7].Content.EndsWith("附加上下文") &&
               views.Skip(8).All(view => view is BubbleMessageView { IsUser: true }),
               "AGENTS.md 指令应默认折叠并保留全部正文和时间，引用、非 input_text 和带图消息仍直接显示。");
        Assert(SessionMessageViewBuilder.Build("grok", messages).All(view => view is BubbleMessageView) &&
               SessionMessageViewBuilder.Build("claude", messages).All(view => view is BubbleMessageView),
               "Ponytail 和 AGENTS.md 折叠规则仅适用于 Codex。");
    }

    private static void CodexExecTitlesDescribeCalls()
    {
        (string Script, string Summary)[] cases =
        [
            ("text(await tools.exec_command({cmd: 'git status --short'}));", "exec_command: git status --short"),
            ("await tools.exec_command({workdir: 'E:/repo', \"cmd\": \"rg --files\"});", "exec_command: rg --files"),
            ("await Promise.all([tools.exec_command({cmd: 'pwd'}), tools.view_image({path: 'a.png'})]);", "exec_command: pwd；view_image"),
            ("// tools.exec_command({cmd: '假的命令'})\ntext(await tools.apply_patch('tools.exec_command({cmd: fake})'));", "apply_patch"),
            ("/* tools.apply_patch('fake') */\nawait functions.exec_command({cmd: `dotnet\n build`});", "exec_command: dotnet build"),
            ("await tools.exec_command({cmd: command});", "exec_command"),
            ("await tools.exec_command({cmd: 'git ' + action});", "exec_command"),
            ("await tools.exec_command({cmd: '});", "exec_command"),
            ("await tools.exec_command({extra: {cmd: 'inner'}, cmd: 'outer'});", "exec_command: outer"),
            ("// @exec: {}\nconst result = 1; text(result);", "const result = 1; text(result);"),
            ("// 只有注释", ""),
            ("", "")
        ];
        foreach (var (script, summary) in cases)
        {
            foreach (var name in new[] { "exec", "functions.exec" })
            {
                var call = new SessionMessage { Role = "assistant", ToolName = name, ToolCallId = "exec", Content = script };
                var result = new SessionMessage { Role = "tool", ToolCallId = "exec", Content = "原始结果" };
                var view = (CollapsedMessageView)SessionMessageViewBuilder.Build("codex", [call, result]).Single();
                Assert(view.Title == "工具" + (summary.Length > 0 ? $" · {summary}" : ""),
                       $"exec 折叠标题应显示实际工具和命令：{view.Title}");
                Assert(view.Content.Contains(script) && view.Content.Contains(result.Content) && !view.IsExpanded,
                       "摘要不得更改完整调用、结果或默认折叠状态。");
                Assert(SessionMessageViewBuilder.Build("claude", [call, result]).Single().Title == $"工具 · {name}",
                       "Codex exec 摘要不得改变 Claude 工具标题。");
            }
        }

        var longCall = new SessionMessage { ToolName = "exec", Content = "await tools.exec_command({cmd: '" + new string('a', 200) + "'});" };
        var title = SessionMessageViewBuilder.Build("codex", [longCall]).Single().Title;
        Assert(title.Length == "工具 · ".Length + 81 && title.EndsWith('…'), "长摘要应截断，避免撑开折叠标题。");
    }

    private static void CodexExecPlansIgnoreExamples()
    {
        var script = """
            // tools.update_plan({plan: []});
            const example = 'tools.update_plan({plan: []})';
            const template = `functions.update_plan({plan: []})`;
            const escaped = "\" tools.update_plan({plan: []})";
            text(await tools.update_plan({
                explanation: "保留 } 和 \"引号\"",
                plan: [{step: "检查", status: "in_progress"}],
            }));
            /* functions.update_plan({plan: []}); */
            await functions.update_plan({plan: [{step: "检查", status: "completed"}]});
            """;
        var messages = LoadTestMessages(new CodexSessionParser(), JsonSerializer.Serialize(new
        {
            type = "response_item",
            payload = new { type = "custom_tool_call", name = "exec", call_id = "plans", input = script }
        }));
        Assert(messages.Count == 2 && messages[0].Content == "保留 } 和 \"引号\"" &&
               messages[0].Plan is { Count: 1 } first && first[0].IsInProgress &&
               messages[1].Plan is { Count: 1 } last && last[0].IsCompleted,
               "共用分词后应只提取真实计划，保留字符串内容和调用顺序。");
    }

    private static void UnmatchedToolCallsStayVisible()
    {
        // 缺失、重复和大小写不同的 ID 都不能靠工具名或相邻位置猜测配对。
        List<SessionMessage>[] cases =
        [
            [new() { ToolName = "Read", Content = "call-a" }, new() { Role = "tool", Content = "result-a" }],
            [new() { ToolName = "Read", ToolCallId = "pending", Content = "call-a" }],
            [new() { Role = "tool", ToolCallId = "orphan", Content = "result-a" }],
            [new() { ToolName = "Read", ToolCallId = "same", Content = "call-a" },
             new() { ToolName = "Read", ToolCallId = "same", Content = "call-b" },
             new() { Role = "tool", ToolCallId = "same", Content = "result-a" }],
            [new() { ToolName = "Read", ToolCallId = "same", Content = "call-a" },
             new() { Role = "tool", ToolCallId = "same", Content = "result-a" },
             new() { Role = "tool", ToolCallId = "same", Content = "result-b" }],
            [new() { ToolName = "Read", ToolCallId = "ID", Content = "call-a" },
             new() { Role = "tool", ToolCallId = "id", Content = "result-a" }]
        ];
        foreach (var messages in cases)
        {
            var views = SessionMessageViewBuilder.Build("codex", messages);
            Assert(views.Count == messages.Count &&
                   messages.Select((message, index) => views[index].Content.Contains(message.Content)).All(retained => retained),
                   "无法唯一配对时，应按原顺序保留所有记录。");
            Assert(views.Where((_, index) => messages[index].ToolName is not null)
                .All(view => view.Content.Contains("未找到对应结果")), "无法匹配的调用应说明缺少对应结果。");
        }
    }

    private static void SessionFileSizeSwitchesToMbAt1000Kb()
    {
        Assert(SessionListBuilder.FormatFileSize(1023) == "1023 B", "小于 1 KB 应显示 B。");
        Assert(SessionListBuilder.FormatFileSize((long)(999.94 * 1024)) == "999.9 KB", "低于 1000 KB 应显示 KB。");
        Assert(SessionListBuilder.FormatFileSize((long)(999.96 * 1024)) == "1.0 MB", "四舍五入后达到 1000.0 KB 应换算为 MB。");
        Assert(SessionListBuilder.FormatFileSize(1000 * 1024) == "1.0 MB", "等于 1000 KB 应换算为 MB。");
        Assert(SessionListBuilder.FormatFileSize(1024 * 1024) == "1.0 MB", "1024 KB 应显示 1.0 MB。");
    }

    private static void SessionGroupSummaryCountsMatchedFilesOnce()
    {
        // 两项单独显示均为 1.0 KB，按原始字节相加后应为 2.1 KB。
        var child = new SessionListItem(new() { IsSubagent = true }, "child", "demo", "", 1060, 1, false, []);
        var root = new SessionListItem(new(), "root", "demo", "", 1060, 0, true, [child]);
        List<SessionListItem> items = [root, child];
        Assert(SessionListBuilder.BuildGroupSummary(items) == "2 个 · 2.1 KB", "折叠的子会话应计入一次，按字节汇总后再舍入。");
        var matches = SessionListBuilder.FilterItems(items, "child");
        Assert(SessionListBuilder.BuildGroupSummary(matches) == "1 个 · 1.0 KB", "搜索后只统计匹配会话的数量和大小。");
    }

    private static void MarkdownRenderingMatchesCommonMark()
    {
        // 只删除 CommonMark 中生效的 \$ 转义，覆盖表格、嵌套容器和 CRLF；代码、\\$ 和其他转义原样交给渲染器。
        (string Markdown, string Expected)[] dollarCases =
        [
            (@"**合计** \$176.67，\$\$x `\$y`", @"**合计** $176.67，$$x `\$y`"),
            ("| 成本 | 收益 |\r\n|---:|---:|\r\n| \\$176.67 | +\\$471.31 |", "| 成本 | 收益 |\r\n|---:|---:|\r\n| $176.67 | +$471.31 |"),
            ("- 成本 \\$1\n  > 引用 \\$2\n\n# 价格 [\\$3](https://example.com)", "- 成本 $1\n  > 引用 $2\n\n# 价格 [$3](https://example.com)"),
            (@"\\$1 \* $2", @"\\$1 \* $2"),
            ("```sh\necho \\$HOME\n```\n\n    echo \\$PATH", "```sh\necho \\$HOME\n```\n\n    echo \\$PATH")
        ];
        // 强调里夹代码或链接时在两侧断开，覆盖空白、纯代码、嵌套、删除线、跨行容器和表格；其他强调与代码里的 ** 不改。
        (string Markdown, string Expected)[] emphasisCases =
        [
            ("只用 **30 分钟（`σ30`）**，不用 `σ5`", "只用 **30 分钟（**`σ30`**）**，不用 `σ5`"),
            ("**≥ `p + 0.80×p×(1-p)`**（取消）、**`σ30`**", "**≥** `p + 0.80×p×(1-p)`（取消）、`σ30`"),
            ("**见 [文档](https://example.com) 和 ![图](a.png)**", "**见** [文档](https://example.com) **和** ![图](a.png)"),
            ("**a *b `c` d* e** ~~旧 `x`~~", "**a *b*** `c` ***d* e** ~~旧~~ `x`"),
            ("> **a\r\n> `c` b**\n\n- **d\n  `e` f**", "> **a**\r\n> `c` **b**\n\n- **d**\n  `e` **f**"),
            ("| **成本 `c`** | **21** |\n|---|---|\n| `**x**` | **y** |", "| **成本** `c` | **21** |\n|---|---|\n| `**x**` | **y** |"),
            (@"**合计 `c` \$5**", "**合计** `c` **$5**")
        ];
        foreach (var (markdown, expected) in dollarCases.Concat(emphasisCases))
        {
            var actual = SessionMessageViewBuilder.PrepareMarkdownForRendering(markdown);
            Assert(actual == expected, $"Markdown 渲染前处理错误：{actual}");
        }

#if !AVALONIA
        var (window, view) = CreateSessionHost("grok");
        window.Show();
        try
        {
            RichTextBox Render(string markdown) =>
                (RichTextBox)typeof(SessionView).GetMethod("CreateMarkdownElement", PrivateInstance)!.Invoke(view, [markdown])!;
            static string TextOf(System.Windows.Documents.TextElement element) =>
                new System.Windows.Documents.TextRange(element.ContentStart, element.ContentEnd).Text;

            var table = Render(dollarCases[1].Markdown).Document;
            var tableText = new System.Windows.Documents.TextRange(table.ContentStart, table.ContentEnd).Text;
            Assert(tableText.Contains("$176.67") && !tableText.Contains(@"\$"), $"表格中的金额不应显示转义反斜杠：{tableText}");

            var paragraph = (System.Windows.Documents.Paragraph)Render(emphasisCases[0].Markdown).Document.Blocks.Single();
            var bold = paragraph.Inlines.OfType<System.Windows.Documents.Bold>().Select(TextOf).ToArray();
            Assert(!TextOf(paragraph).Contains('*') && bold.SequenceEqual(["30 分钟（", "）"]),
                   $"强调里夹代码时应加粗两侧文字且不显示星号：{TextOf(paragraph)}");

            var log = string.Concat(Enumerable.Repeat(@"12:34:56 | $123.45 | 67.89%\r\n", 200));
            var logBox = Render("**日志**\n\n" + log);
            logBox.SelectAll();
            Assert(logBox is not Emoji.Wpf.RichTextBox && logBox.Selection.Text.Contains(log),
                   "无表情的长数字日志应跳过 Emoji 控件，并能完整选中复制。");

            var emojiBox = (Emoji.Wpf.RichTextBox)Render("### 🔴 1. 急跳后快速反弹，实盘可能漏撤单\n\n状态：✅ ⚠️ 🚀 12:30:00");
            var heading = (System.Windows.Documents.Paragraph)emojiBox.Document.Blocks.FirstBlock;
            var headingEmoji = heading.Inlines.OfType<Emoji.Wpf.EmojiInline>().Single();
            Assert(headingEmoji.Text == "🔴" && headingEmoji.Child?.Source != null,
                   $"Markdown 标题中的 emoji 应替换为彩色内联：{headingEmoji.Text}");
            Assert(Math.Abs(headingEmoji.FontSize - 13.5) < 0.01,
                   $"Heading3 emoji 字号应匹配标题 13.5，实际：{headingEmoji.FontSize}");
            var body = (System.Windows.Documents.Paragraph)emojiBox.Document.Blocks.LastBlock;
            var bodyEmojis = body.Inlines.OfType<Emoji.Wpf.EmojiInline>().Select(inline => inline.Text).ToArray();
            Assert(bodyEmojis.SequenceEqual(["✅", "⚠️", "🚀"]),
                   $"正文中的 emoji 应全部替换为彩色内联：{string.Join(",", bodyEmojis)}");
            emojiBox.SelectAll();
            var copied = emojiBox.Selection.Text;
            Assert(copied.Contains("🔴 1. 急跳后快速反弹，实盘可能漏撤单") && copied.Contains("✅ ⚠️ 🚀 12:30:00"),
                   $"全选复制应保留原 emoji 字符：{copied}");
        }
        finally
        {
            window.Close();
        }
#else
        var (window, view) = CreateSessionHost("grok");
        window.Show();
        try
        {
            var messages = new List<SessionMessage>
            {
                new() { Role = "user", Content = "普通文字选中测试" },
                new() { Role = "assistant", Content = "要改，主要同步：\n\n1. `行为`：在 `Terminal` 中执行。" }
            };
            typeof(SessionView).GetMethod("RenderMessages", PrivateInstance)!.Invoke(view, [messages]);
            PumpDispatcher();

            var plainTextBlock = view.GetVisualDescendants().OfType<SelectableTextBlock>().First(tb => tb.Text == "普通文字选中测试");
            var plainSelColor = (plainTextBlock.SelectionBrush as ISolidColorBrush)?.Color;
            Assert(plainSelColor == Color.Parse("#BBD6FB"), $"普通文字选中高亮应为 #BBD6FB，实际：{plainSelColor}");
            Assert(plainTextBlock.SelectionForegroundBrush is null, $"普通文字选中前景色应保持原色，实际：{plainTextBlock.SelectionForegroundBrush}");

            var searchBox = GetControl<TextBox>(view, "SessionSearchTextBox");
            var boxSelColor = (searchBox.SelectionBrush as ISolidColorBrush)?.Color;
            Assert(boxSelColor == Color.Parse("#BBD6FB"), $"输入框选中高亮应为 #BBD6FB，实际：{boxSelColor}");

            var messagesScrollViewer = GetControl<ScrollViewer>(view, "MessagesScrollViewer");
            var vScrollBar = messagesScrollViewer.GetVisualDescendants().OfType<ScrollBar>()
                .First(sb => sb.Orientation == Avalonia.Layout.Orientation.Vertical);
            vScrollBar.IsVisible = true;
            PumpDispatcher();
            var thumbBorder = vScrollBar.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == "ThumbBorder");
            Assert(thumbBorder is not null, $"自定义滚动条模板应包含 ThumbBorder（IsVisible={vScrollBar.IsVisible}, Visuals={string.Join(",", vScrollBar.GetVisualDescendants().Select(v => v.GetType().Name + "#" + (v as Control)?.Name))}）。");
            Assert((thumbBorder!.Background as ISolidColorBrush)?.Color == Color.Parse("#CDD7E4"),
                   $"滚动条滑块颜色应为 #CDD7E4，实际：{thumbBorder.Background}");
            var track = vScrollBar.GetVisualDescendants().OfType<Track>().Single();
            Assert(track.IsDirectionReversed, "垂直滚动条 Track 应启用 IsDirectionReversed。");

            var textBlocks = view.GetVisualDescendants().OfType<CTextBlock>().ToList();
            Assert(textBlocks.Count > 0, "Avalonia Markdown 应渲染出 CTextBlock。");

            var bodyBlock = textBlocks.First(tb => tb.Content.OfType<CCode>().Any());
            Assert(Math.Abs(bodyBlock.FontSize - 13) < 0.01, $"Markdown 正文字号应为 13，实际：{bodyBlock.FontSize}");
            var selColor = (bodyBlock.SelectionBrush as ISolidColorBrush)?.Color;
            Assert(selColor == Color.Parse("#BBD6FB"), $"Markdown 选中高亮应为 #BBD6FB，实际：{selColor}");

            var codeInline = bodyBlock.Content.OfType<CCode>().First();
            var codeFg = (codeInline.Foreground as ISolidColorBrush)?.Color;
            var codeBg = (codeInline.Background as ISolidColorBrush)?.Color;
            Assert(codeFg == Color.Parse("#2854A3"), $"行内代码前景色应为 #2854A3，实际：{codeFg}");
            Assert(codeBg == Color.Parse("#EBF3FE"), $"行内代码背景色应为 #EBF3FE，实际：{codeBg}");
        }
        finally
        {
            window.Close();
        }
#endif
    }

    private static void MarkdownLinkCommandValidatesTargets()
    {
        var command = new MarkdownLinkCommand(_ => { });
        var localPath = Path.Combine(Path.GetTempPath(), "research notes.md");
        Assert(command.CanExecute("https://example.com"), "Markdown 网页链接应继续可点击。");
        Assert(command.CanExecute(localPath), "绝对本地文件链接应可点击。");
        Assert(command.CanExecute($"{localPath}:1"), "带行号的绝对本地文件链接应可点击。");
        Assert(!command.CanExecute("notes.md"), "相对路径不应作为本地文件链接执行。");
        Assert(!command.CanExecute("javascript:alert(1)"), "自定义协议不应作为 Markdown 链接执行。");
    }

    private static void ProviderDragControllerHandlesVirtualizedList()
    {
        var providers = Enumerable.Range(0, 63)
            .Select(i => new Provider { Id = i + 1, ToolType = 0, Name = $"P{i}" })
            .ToList();
        const double cardHeight = 68;
        const double step = 76; // 68px 卡片 + 8px 间距
        var verticalOffset = 10 * step;
        double? indicator = null;

        var controller = new ProviderDragController(
            // 仅模拟第 10..17 张卡片处于虚拟化可见区间
            index => index is >= 10 and <= 17 ? new ProviderCardGeometry(index * step, cardHeight) : null,
            () => new ProviderDragScrollState(600, 500, verticalOffset, 63 * step - 500, 2),
            offset => indicator = offset);

        controller.BeginHandlePress(10, 10);
        Assert(controller.TryStartDrag(providers[12], 10, 30), "拖拽超过阈值后应启动拖拽。");

        // 滚到第 55 张卡片下半段，验证推算的插入槽位和目标索引准确。
        verticalOffset = 52 * step;
        var targetContentY = 55 * step + cardHeight * 0.75;
        controller.UpdateTarget(providers, 100, targetContentY - verticalOffset, targetContentY);
        var move = controller.GetPendingMove(providers);
        Assert(move is { ProviderId: 13, DestinationIndex: 55 }, $"虚拟化拖拽目标索引错误：{move}");
        Assert(indicator.HasValue, "虚拟化拖拽应正常显示插入指示线。");
    }

    private static List<SessionMessage> LoadTestMessages(ISessionParser parser, string jsonl)
    {
        var path = Path.Combine(Path.GetTempPath(), $"apiswitch-tools-{Guid.NewGuid():N}.jsonl");
        try
        {
            File.WriteAllText(path, jsonl, new UTF8Encoding(false));
            return parser.LoadMessages(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

#if !AVALONIA
    private static void SessionDetailsScrollWithinLongMessages()
    {
        var (window, view) = CreateSessionHost("grok");
        window.Show();
        try
        {
            List<SessionMessage> messages =
            [
                new() { Role = "assistant", Content = "# 长回复\n\n" + string.Join("\n\n", Enumerable.Repeat("需要逐段阅读的内容，滚轮不应跳过整条回复。", 100)) }
            ];
            messages.AddRange(Enumerable.Range(0, 5_000).Select(index => new SessionMessage
            {
                Role = index % 20 == 0 ? "assistant" : "tool",
                Content = index % 20 == 0 ? "## 回复\n\n" + new string('文', index % 7 * 500 + 50) : "工具结果"
            }));
            var items = GetControl<ItemsControl>(view, "MessagesListControl");
            int CountRealized() => Enumerable.Range(0, items.Items.Count)
                .Count(index => items.ItemContainerGenerator.ContainerFromIndex(index) is not null);

            typeof(SessionView).GetMethod("RenderMessages", PrivateInstance)!.Invoke(view, [messages]);
            window.UpdateLayout();
            // 首轮布局即须测出真实高度，否则虚拟化会按 0 高一次创建全部消息。
            Assert(CountRealized() < 200, $"首屏应仅创建可视区域附近的控件，实际 {CountRealized()} 个。");
            PumpDispatcher();

            var scroll = (ScrollViewer)items.Template.FindName("MessagesScrollViewer", items);
            var content = (FrameworkElement)items.ItemContainerGenerator.ContainerFromIndex(0);
            Assert(VirtualizingPanel.GetScrollUnit(items) == ScrollUnit.Pixel, "详情应按像素滚动。");
            Assert(content.ActualHeight > scroll.ViewportHeight * 2, "测试回复必须高于两屏。");
            var initialY = content.TranslatePoint(new Point(), scroll).Y;
            var wheel = new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, -120)
            {
                RoutedEvent = System.Windows.Input.Mouse.PreviewMouseWheelEvent
            };
            items.RaiseEvent(wheel);
            PumpDispatcher();
            window.UpdateLayout();

            var moved = initialY - content.TranslatePoint(new Point(), scroll).Y;
            Assert(wheel.Handled && moved > 0 && moved < scroll.ActualHeight / 2,
                $"滚动一格应只移动一小段文字，实际移动 {moved:F1}px。");
            Assert(content.TranslatePoint(new Point(0, content.ActualHeight), scroll).Y > scroll.ViewportHeight,
                "滚动一格后应仍可继续阅读同一条长回复。");

            // 混合长回复和折叠工具，覆盖首尾跳转，防止像素虚拟化递归测量或恢复全量控件创建。
            foreach (var position in new[] { 0.5, 1.0, 0.0, 0.75, 0.25 })
            {
                scroll.ScrollToVerticalOffset(scroll.ScrollableHeight * position);
                PumpDispatcher();
                window.UpdateLayout();
                var realized = CountRealized();
                Assert(realized > 0 && realized < 200, $"长会话应仅创建可视区域附近的控件，实际 {realized} 个。");
            }
            Console.WriteLine("PASS: 长回复单格滚动及 5001 条消息虚拟化。");
        }
        finally
        {
            window.Close();
        }
    }
#endif

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference[] OpenAndCloseSessionWindow(bool measureMemory = false)
    {
        var (window, view) = CreateSessionHost("grok");
        window.Show();
        try
        {
            List<SessionMessage> messages =
            [
                new() { Role = "assistant", Content = "# Memory check\n\n**Markdown** `inline_code`\n\n> quote line\n\n```json\n{\"a\": 1}\n```\n\n- item 1\n  ```csharp\n  var x = 1;\n  ```\n\n| K | V |\n| - | - |\n| a | b |\n\n" + new string('a', 200) },
                new() { Role = "assistant", ToolName = "view_image", ToolCallId = "preview", Content = "test.png" },
                new() { Role = "tool", ToolCallId = "preview", Content = "image", ImageDataUrls = [PixelImage] },
                new() { Role = "tool", Content = new string('b', 50_000) },
                new() { Role = "assistant", Content = new string('c', 50_000), Plan = [new("Read messages", "completed"), new("Check memory", "in_progress"), new("Close window", "pending")] }
            ];
            if (measureMemory)
            {
                // 大文本放在首屏外，覆盖虚拟化保留数据但未创建控件的消息。
                for (var index = 0; index < 200; index++)
                {
                    messages.Add(new SessionMessage { Role = "tool", Content = new string('d', 100_000) });
                }
            }

            typeof(SessionView).GetMethod("RenderMessages", PrivateInstance)!.Invoke(view, [messages]);
#if AVALONIA
            PumpDispatcher();
            var items = GetControl<ItemsControl>(view, "MessagesItemsControl");
            var firstContainer = items.ContainerFromIndex(0);
#else
            window.UpdateLayout();
            var items = GetControl<ItemsControl>(view, "MessagesListControl");
            var firstContainer = items.ItemContainerGenerator.ContainerFromIndex(0);
#endif
            var views = items.ItemsSource!.Cast<SessionMessageView>().ToArray();
            Assert(views.Length == messages.Count - 1 && firstContainer is not null &&
                   views[1] is CollapsedMessageView { IsExpanded: true, ImageDataUrls.Count: 1 },
                   "详情应合并工具调用与图片结果，保留其他消息并生成首屏控件。");
            var references = new List<WeakReference>
            {
                new WeakReference(window),
                new WeakReference(view),
                new WeakReference(firstContainer),
                new WeakReference(views[3]),
                new WeakReference(items.ItemsSource),
                new WeakReference(views[^1].Content),
                // 普通弱引用会提前失效，长弱引用还能检测终结阶段暂留的大文本。
                new WeakReference(views[^1].Content, trackResurrection: true)
            };
#if AVALONIA
            var images = (IDictionary)typeof(SessionView).GetField("_messageImages", PrivateInstance)!.GetValue(view)!;
            Assert(images.Count == 1, "图片测试数据必须成功解码。");
            var bitmap = (Avalonia.Media.Imaging.Bitmap)images[PixelImage]!;
#endif
            // 占位提示也经过集合视图；切换后应连同其数据源一起释放。
            typeof(SessionView).GetMethod("ShowMessagePlaceholder", PrivateInstance)!.Invoke(view, ["loading"]);
            references.Add(new WeakReference(items.ItemsSource));
            typeof(SessionView).GetMethod("RenderMessages", PrivateInstance)!.Invoke(view, [messages]);
            references.Add(new WeakReference(items.ItemsSource));
            PumpDispatcher();
#if AVALONIA
            AssertBitmapDisposed(bitmap);
            Assert(images.Count == 1, "切换详情后只应保留当前位图。");
            bitmap = (Avalonia.Media.Imaging.Bitmap)images[PixelImage]!;
#endif
            if (measureMemory)
            {
                ReportMemory("opened-details");
            }

            var debouncer = typeof(SessionView).GetField("_searchDebouncer", PrivateInstance)!.GetValue(view)!;
            debouncer.GetType().GetMethod("Restart")!.Invoke(debouncer, null);
            window.Close();
            Assert(window.Content is null && items.ItemsSource is null, "关闭应立即清空详情数据源。");
#if AVALONIA
            Assert(GetControl<ItemsControl>(view, "SessionGroupsItemsControl").ItemsSource is null, "关闭应清空会话列表。");
            Assert(images.Count == 0, "关闭应清空详情位图。");
            AssertBitmapDisposed(bitmap);
#else
            Assert(GetControl<ListBox>(view, "SessionListBox").ItemsSource is null, "关闭应清空会话列表。");
#endif
            if (measureMemory)
            {
                return references.ToArray();
            }

            // 给构造时发起的扫描和搜索防抖一次完成机会，验证关闭后不会重新填充。
            for (var i = 0; i < 15; i++)
            {
                PumpDispatcher();
                Thread.Sleep(20);
            }

            Assert(items.ItemsSource is null, "后台任务不得重新填充已关闭的详情。");
            typeof(SessionView).GetMethod("ShowMessagePlaceholder", PrivateInstance)!.Invoke(view, ["late result"]);
            Assert(items.ItemsSource is null, "迟到的回调不得重新创建详情占位控件。");
            return references.ToArray();
        }
        finally
        {
            if (window.IsVisible)
            {
                window.Close();
            }
        }
    }

    private static (Window Window, SessionView View) CreateSessionHost(string providerId)
    {
        var view = new SessionView(providerId) { Margin = new Thickness(16) };
        var window = new Window
        {
            Content = view,
            Width = 900,
            Height = 640,
            ShowActivated = false,
            ShowInTaskbar = false,
            Opacity = 0
        };
        // 普通 Window 不负责释放内嵌视图；与主窗口切页一样，先取消任务再断开内容引用。
        window.Closed += static (sender, _) =>
        {
            var host = (Window)sender!;
            ((SessionView)host.Content!).DisposeView();
            host.Content = null;
        };
        return (window, view);
    }

    private static T GetControl<T>(SessionView view, string name) where T : class
    {
#if AVALONIA
        return (T)(object)view.FindControl<Control>(name)!;
#else
        return (T)view.FindName(name);
#endif
    }

    private static void PumpDispatcher()
    {
#if AVALONIA
        Dispatcher.UIThread.RunJobs();
#else
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
#endif
    }

#if AVALONIA
    private static void AssertBitmapDisposed(Avalonia.Media.Imaging.Bitmap bitmap)
    {
        // Avalonia 的 Dispose 会清空原生位图引用，不依赖其 Save 对已释放对象的异常类型。
        var implementation = typeof(Avalonia.Media.Imaging.Bitmap).GetProperty(
            "PlatformImpl", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
        var reference = implementation.GetValue(bitmap)!;
        var item = reference.GetType().GetProperty("Item", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
        Assert(item.GetValue(reference) is null, "详情位图的原生内存尚未释放。");
    }
#endif

    private static void ExpectCanceled(Action action)
    {
        try
        {
            action();
        }
        catch (OperationCanceledException)
        {
            return;
        }

        throw new InvalidOperationException("取消请求没有终止后台读取。");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
