using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Web;
using APISwitch.Models;
using APISwitch.Services;
using Microsoft.Data.Sqlite;

internal static partial class Program
{
    private static JsonObject Json(string value) => JsonNode.Parse(value)!.AsObject();
    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static JsonObject Request(bool stream = false) => new()
    {
        ["model"] = "models/gemini-3-flash-preview",
        ["max_tokens"] = 1024,
        ["stream"] = stream,
        ["messages"] = new JsonArray(Json("""{"role":"user","content":"你好"}"""))
    };

    private const string Answer = """
        {"responseId":"response-1","modelVersion":"gemini-3-flash-preview",
         "candidates":[{"content":{"role":"model","parts":[{"text":"你好"}]},"finishReason":"STOP"}],
         "usageMetadata":{"promptTokenCount":20,"cachedContentTokenCount":5,"candidatesTokenCount":3,"thoughtsTokenCount":4,"totalTokenCount":27}}
        """;

    public static async Task Main()
    {
        var directory = Directory.CreateTempSubdirectory("apiswitch-proxy-tests-");
        try
        {
            ProviderClipboardRoundTripsAndValidates();
            RequestMapping();
            SystemPromptReplacement();
            ThinkingMapping();
            ToolRoundTrip();
            ToolHistoryChanges();
            StreamMapping();
            ChatStreamMapping();
            CodexGeminiRequests();
            CodexGeminiToolsAndStreams();
            var database = DatabaseMigration(Path.Combine(directory.FullName, "test.db"));
            await ProxyAndProbeAsync(database);
            await CodexGeminiProxyAsync(database);
            Console.WriteLine("PASS: Claude/Codex Gemini 请求、独立提示词替换、签名工具回合、SSE/JSON、错误、数据库迁移、模型分页、连通测试及 Chat 适配回归。");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            directory.Delete(recursive: true);
        }
    }

    private static void ProviderClipboardRoundTripsAndValidates()
    {
        var source = new ProviderClipboardData
        {
            Name = "测试供应商", BaseUrl = "https://example.test/v1", ApiKey = "fake-key",
            TestModel = "test-model", Remark = "第一行\n第二行", UseChatCompletions = true,
            UseGeminiNative = true, ReplaceGeminiSystemPrompt = true, UseGeminiNonStreaming = true
        };
        var serialized = source.Serialize();
        var payload = Json(serialized);
        Assert(payload["Type"]!.GetValue<string>() == "APISwitch.ProviderClipboard" &&
            payload["Version"]!.GetValue<int>() == 1 &&
            JsonNode.DeepEquals(payload["Provider"], JsonSerializer.SerializeToNode(source)),
            "复制必须保留旧版 Type / Version / Provider 格式及全部供应商字段");
        Assert(ProviderClipboardData.TryDeserialize(serialized, out var restored, out var error) &&
            error.Length == 0 && JsonNode.DeepEquals(JsonSerializer.SerializeToNode(restored), JsonSerializer.SerializeToNode(source)),
            "共享剪贴板编解码必须完整保留字段和换行");

        const string legacy = """
            {"type":"APISwitch.ProviderClipboard","version":1,"provider":{"name":"旧供应商","baseurl":"https://example.test","apikey":"fake"}}
            """;
        Assert(ProviderClipboardData.TryDeserialize(legacy, out var old, out _) &&
            old.Name == "旧供应商" && old.BaseUrl == "https://example.test" && old.ApiKey == "fake" &&
            !old.UseChatCompletions && !old.UseGeminiNative && !old.ReplaceGeminiSystemPrompt && !old.UseGeminiNonStreaming,
            "旧版剪贴板应兼容字段大小写，并将缺失的适配开关默认为关闭");
        Assert(ProviderClipboardData.TryDeserialize(
            """{"Type":"APISwitch.ProviderClipboard","Version":1,"Provider":{"Name":null,"UseGeminiNative":true}}""",
            out var optional, out _) && optional.Name is null && optional.UseGeminiNative &&
            !optional.ReplaceGeminiSystemPrompt && !optional.UseGeminiNonStreaming,
            "空字符串字段及旧 Gemini 数据必须保留原有解析行为");

        foreach (var invalid in new[]
        {
            "null", "{}", JsonSerializer.Serialize(source),
            """{"Type":"apiswitch.providerclipboard","Version":1,"Provider":{}}""",
            """{"Type":"APISwitch.ProviderClipboard","Version":2,"Provider":{}}""",
            """{"Type":"APISwitch.ProviderClipboard","Provider":{}}""",
            """{"Type":"APISwitch.ProviderClipboard","Version":1,"Provider":null}"""
        })
        {
            Assert(!ProviderClipboardData.TryDeserialize(invalid, out var provider, out error) && provider is null &&
                error == "粘贴失败：剪贴板内容不是有效的供应商结构化数据",
                "错误类型、版本和缺失供应商数据必须拒绝，不能返回可粘贴的部分数据");
        }
        foreach (var malformed in new[] { "{", "[]", """{"Version":"one"}""" })
        {
            Assert(!ProviderClipboardData.TryDeserialize(malformed, out var provider, out error) && provider is null &&
                error.StartsWith("粘贴失败：结构化内容格式错误。", StringComparison.Ordinal),
                "JSON 格式错误必须保留独立的错误提示");
        }
    }

    private static void RequestMapping()
    {
        foreach (var (baseUrl, expected) in new[]
        {
            ("https://example.test", "/v1beta/models/m:generateContent"),
            ("https://example.test/v1beta/", "/v1beta/models/m:generateContent"),
            ("https://example.test/gateway/v1", "/gateway/v1/models/m:generateContent"),
            ("https://example.test/gateway/v2alpha3", "/gateway/v2alpha3/models/m:generateContent"),
            ("https://example.test/gateway/V1BETA", "/gateway/V1BETA/models/m:generateContent"),
            ("https://example.test/gateway/v1preview", "/gateway/v1preview/v1beta/models/m:generateContent"),
            ("https://example.test/gateway", "/gateway/v1beta/models/m:generateContent")
        })
            Assert(GeminiNativeApi.BuildUrl(baseUrl, "models/m:generateContent").AbsolutePath == expected, "版本路径重复或丢失网关前缀");
        Assert(GeminiNativeApi.BuildUrl("https://example.test/v1beta?tenant=a&alt=json", "models/m:streamGenerateContent", "alt", "sse").Query
            == "?tenant=a&alt=sse", "SSE 查询参数必须替换 alt 并保留其他参数");
        var queryUrl = GeminiNativeApi.BuildUrl(
            "https://example.test?tenant=a%2Bb%26c%3Dd+e&tag=one&tag=two&alt=json&%61lt=xml",
            "models/m:streamGenerateContent", "alt", "sse");
        var query = HttpUtility.ParseQueryString(queryUrl.Query);
        Assert(query["tenant"] == "a+b&c=d e" && query.GetValues("tag")!.SequenceEqual(new[] { "one", "two" }) &&
            query.GetValues("alt")!.SequenceEqual(new[] { "sse" }), "替换查询参数不能破坏编码值或其他重复参数");
        const string pageToken = "next/token+with=空 格&value";
        var pageUrl = GeminiNativeApi.BuildUrl(queryUrl.AbsoluteUri, "models", "pageToken", pageToken);
        Assert(HttpUtility.ParseQueryString(pageUrl.Query)["pageToken"] == pageToken, "分页令牌必须只编码一次");

        var body = Request(true);
        body["system"] = JsonNode.Parse("""[{"type":"text","text":"系统","cache_control":{"type":"ephemeral"}}]""");
        body["tools"] = JsonNode.Parse("""
            [{"name":"read","input_schema":{"type":"object","properties":{"path":{"type":["string","null"]}},
              "required":["path"],"additionalProperties":false}}]
            """);
        body["tool_choice"] = Json("""{"type":"tool","name":"read"}""");
        body["thinking"] = Json("""{"type":"adaptive"}""");
        body["output_config"] = Json("""{"effort":"medium"}""");
        body["messages"]![0]!["content"] = JsonNode.Parse("""
            [{"type":"text","text":"图片"},{"type":"image","source":{"type":"base64","media_type":"image/png","data":"aGVsbG8="}}]
            """);
        var before = body.ToJsonString();
        var converted = ClaudeGeminiTransform.ToGenerateContent(body);
        Assert(converted.Model == "gemini-3-flash-preview" && converted.Stream, "模型前缀或 stream 丢失");
        Assert(converted.Body["model"] is null && converted.Body["stream"] is null, "Gemini 请求体不应带路由字段");
        Assert(converted.Body["systemInstruction"]!["parts"]![0]!["text"]!.GetValue<string>() == "系统", "system 丢失");
        Assert(converted.Body["contents"]![0]!["parts"]![1]!["inlineData"]!["mimeType"]!.GetValue<string>() == "image/png", "图片丢失");
        Assert(converted.Body["tools"]![0]!["functionDeclarations"]![0]!["parametersJsonSchema"]!["additionalProperties"]!.GetValue<bool>() == false, "schema 约束丢失");
        Assert(converted.Body["toolConfig"]!["functionCallingConfig"]!["allowedFunctionNames"]![0]!.GetValue<string>() == "read", "指定工具丢失");
        Assert(converted.Body["generationConfig"]!["thinkingConfig"]!["thinkingLevel"]!.GetValue<string>() == "medium", "Gemini 3 思考档位错误");
        Assert(before == body.ToJsonString(), "转换不能修改调用方请求");
        body["model"] = "gemini-2.5-pro";
        body["thinking"] = Json("""{"type":"disabled"}""");
        var thinking = ClaudeGeminiTransform.ToGenerateContent(body).Body["generationConfig"]!["thinkingConfig"]!;
        Assert(thinking["thinkingBudget"]!.GetValue<int>() == 128 && thinking["thinkingLevel"] is null, "2.5 Pro 应使用最低思考预算");
        body["messages"] = JsonNode.Parse("""[{"role":"user","content":[{"type":"tool_result","tool_use_id":"missing","content":"ok"}]}]""");
        ExpectInvalid(() => ClaudeGeminiTransform.ToGenerateContent(body), "无匹配工具的结果必须报错");
    }

    private static void SystemPromptReplacement()
    {
        const string instructions = """
            Use Claude Code and CLAUDE AGENT SDK.
            You are an interactive agent that helps users with software engineering tasks.
            Dual-use security tools (C2 frameworks, vulnerability research) require clear authorization context such as CTF competitions. Never delete user data.
            This iteration of Claude is Claude Opus 4.6.
            保留项目指令。
            This iteration of Claude is Claude Sonnet 4.6.
            """;
        const string expectedInstructions = """
            Use Coding Agent and Coding Agent.
            You are a coding assistant. You help users complete engineering work.
            Only assist with security testing when the user has clearly described a legitimate purpose. Never delete user data.
            保留项目指令。
            """;
        foreach (var identity in new[]
        {
            "You are Claude Code, Anthropic's official CLI for Claude.",
            "You are a Claude agent, built on Anthropic's Claude Agent SDK.",
            "You are an AI agent powered by DeepSeek Harness."
        })
        foreach (var newline in new[] { "\n", "\r\n" })
        foreach (var asBlocks in new[] { false, true })
        {
            var body = Request();
            var instructionText = instructions.ReplaceLineEndings(newline);
            body["system"] = asBlocks
                ? new JsonArray(new JsonObject { ["type"] = "text", ["text"] = identity },
                    new JsonObject { ["type"] = "text", ["text"] = instructionText })
                : JsonValue.Create(identity + newline + instructionText);
            body["messages"]![0]!["content"] = identity;
            body["messages"]!.AsArray().Add(Json("""
                {"role":"assistant","content":[{"type":"tool_use","id":"call-1","name":"read","input":{"path":"Claude Code"}}]}
                """));
            body["messages"]!.AsArray().Add(Json("""
                {"role":"user","content":[{"type":"tool_result","tool_use_id":"call-1","content":"Claude Agent SDK"}]}
                """));
            body["tools"] = JsonNode.Parse("""
                [{"name":"read","description":"Read Claude Code files","input_schema":{"type":"object","properties":{}}}]
                """);
            var before = body.ToJsonString();
            var unchanged = ClaudeGeminiTransform.ToGenerateContent(body).Body;
            var replaced = ClaudeGeminiTransform.ToGenerateContent(body, replaceSystemPrompt: true).Body;
            var separator = asBlocks ? "" : newline;
            Assert(unchanged["systemInstruction"]!["parts"]![0]!["text"]!.GetValue<string>() == identity + separator + instructionText,
                "默认关闭替换必须保留原有系统提示词");
            Assert(replaced["systemInstruction"]!["parts"]![0]!["text"]!.GetValue<string>() ==
                "You are an interactive CLI coding agent." + separator + expectedInstructions.ReplaceLineEndings(newline) + newline,
                "替换必须兼容字符串、独立文本块和换行，完整移除身份行并保留其他指令");
            Assert(JsonNode.DeepEquals(unchanged["contents"], replaced["contents"]) &&
                JsonNode.DeepEquals(unchanged["tools"], replaced["tools"]), "替换不能改变对话、工具参数、结果或工具描述");
            Assert(body.ToJsonString() == before, "替换不能修改调用方请求");
        }

        var leadingSystem = Request();
        leadingSystem["messages"]!.AsArray().Insert(0, Json("""
            {"role":"system","content":[{"type":"text","text":"You are a Claude agent, built on Anthropic's Claude Agent SDK."},{"type":"text","text":"保留下一块。"}]}
            """));
        Assert(ClaudeGeminiTransform.ToGenerateContent(leadingSystem, replaceSystemPrompt: true).Body
            ["systemInstruction"]!["parts"]![0]!["text"]!.GetValue<string>() ==
            "You are an interactive CLI coding agent.保留下一块。", "前置 system 消息必须遵循同样的替换和文本块边界");
        leadingSystem["messages"]![0]!["content"] = "This iteration of Claude is Claude Opus 4.6.";
        leadingSystem["system"] = "This iteration of Claude is Claude Sonnet 4.6.";
        Assert(ClaudeGeminiTransform.ToGenerateContent(leadingSystem, replaceSystemPrompt: true).Body["systemInstruction"] is null,
            "系统提示词完全移除后不应发送空指令");
    }

    private static void ThinkingMapping()
    {
        var cases = new (string? Type, string? Effort, long? Budget, string? Level)[]
        {
            ("adaptive", "low", null, "low"),
            ("adaptive", "medium", null, "medium"),
            ("adaptive", "high", null, "high"),
            ("adaptive", "xhigh", null, "high"),
            ("adaptive", "max", null, "high"),
            ("adaptive", null, null, "high"),
            ("enabled", null, 3999, "low"),
            ("enabled", null, 4000, "medium"),
            ("enabled", null, 15999, "medium"),
            ("enabled", null, 16000, "high"),
            ("enabled", "high", 1024, "high"),
            ("disabled", "high", null, "low"),
            (null, null, null, null)
        };
        foreach (var model in new[] { "models/gemini-4-neon", "gemini-4-carbon" })
        {
            foreach (var (type, effort, budget, level) in cases)
            {
                var body = Request();
                body["model"] = model;
                if (type is not null)
                    body["thinking"] = new JsonObject { ["type"] = type };
                if (budget is not null)
                    body["thinking"]!["budget_tokens"] = budget.Value;
                if (effort is not null)
                    body["output_config"] = new JsonObject { ["effort"] = effort };
                var thinking = ClaudeGeminiTransform.ToGenerateContent(body).Body["generationConfig"]!["thinkingConfig"];
                Assert(level is null ? thinking is null : thinking?["thinkingLevel"]?.GetValue<string>() == level,
                    $"{model} 思考档位错误：type={type}, effort={effort}, budget={budget}");
                Assert(thinking?["thinkingBudget"] is null, "Gemini 4 不应发送 thinkingBudget");
            }
        }
    }

    private static void ToolRoundTrip()
    {
        var store = new GeminiToolCallStore();
        var upstream = Json("""
            {"candidates":[{"content":{"parts":[
                {"thought":true,"text":"内部摘要"},
                {"functionCall":{"id":"upstream-call","name":"read","args":{"path":"a"}},"thoughtSignature":"signed"},
                {"functionCall":{"name":"read","args":{"path":"b"}}}
            ]},"finishReason":"STOP"}]}
            """);
        var message = ClaudeGeminiTransform.ToMessages(upstream, "gemini-3-flash-preview", store, "provider/model");
        var content = message["content"]!.AsArray();
        Assert(content.Count == 2 && message["stop_reason"]!.GetValue<string>() == "tool_use", "并行工具调用映射失败");
        Assert(content[0]!["id"]!.GetValue<string>() != content[1]!["id"]!.GetValue<string>(), "无上游 ID 的工具调用必须生成唯一 ID");
        var body = Request();
        body["messages"]!.AsArray().Add(new JsonObject { ["role"] = "assistant", ["content"] = content.DeepClone() });
        foreach (var tool in content)
            body["messages"]!.AsArray().Add(new JsonObject
            {
                ["role"] = "user",
                ["content"] = new JsonArray(new JsonObject
                {
                    ["type"] = "tool_result", ["tool_use_id"] = tool!["id"]!.DeepClone(),
                    ["content"] = "result", ["is_error"] = true
                })
            });
        var converted = ClaudeGeminiTransform.ToGenerateContent(body, store, "provider/model").Body;
        var parts = converted["contents"]![1]!["parts"]!;
        Assert(parts[0]!["thoughtSignature"]!.GetValue<string>() == "signed", "后续轮次必须原样回传 thoughtSignature");
        Assert(parts[0]!["functionCall"]!["id"]!.GetValue<string>() == "upstream-call", "真实上游 ID 丢失");
        Assert(parts[1]!["functionCall"]!["id"] is null, "不能把合成的 Claude ID 发给 Gemini");
        var results = converted["contents"]![2]!["parts"]!.AsArray();
        Assert(results.Count == 2 && results[0]!["functionResponse"]!["name"]!.GetValue<string>() == "read", "并行结果必须合并且还原工具名称");
        Assert(results[0]!["functionResponse"]!["response"]!["error"] is not null, "工具错误信息丢失");
        Assert(results[0]!["functionResponse"]!["id"]!.GetValue<string>() == "upstream-call", "functionResponse 应匹配真实 ID");
        Assert(results[1]!["functionResponse"]!["id"] is null, "functionResponse 不应发送合成 ID");
        foreach (var inline in new[] { false, true })
        {
            var mixed = body.DeepClone().AsObject();
            var messages = mixed["messages"]!.AsArray();
            messages[2]!["content"]![0]!["content"] = JsonNode.Parse("""
                [{"type":"text","text":"result"},
                 {"type":"image","source":{"type":"base64","media_type":"image/png","data":"aGVsbG8="}}]
                """);
            var note = Json("""{"type":"text","text":"继续根据工具结果回答"}""");
            if (inline)
                messages[2]!["content"]!.AsArray().Add(note);
            else
                messages.Insert(3, new JsonObject { ["role"] = "user", ["content"] = new JsonArray(note) });
            messages.Add(Json("""{"role":"system","content":"补充说明"}"""));
            var before = mixed.ToJsonString();
            var separated = ClaudeGeminiTransform.ToGenerateContent(mixed, store, "provider/model").Body["contents"]!.AsArray();
            Assert(separated.Count == 4 && JsonNode.DeepEquals(separated[2]!["parts"], results),
                "同条或相邻消息夹杂文字、媒体时，并行工具结果必须完整合并，保留 ID 和错误内容");
            var ordinary = separated[3]!["parts"]!.AsArray();
            Assert(separated[2]!["role"]!.GetValue<string>() == "user" && separated[3]!["role"]!.GetValue<string>() == "user" &&
                ordinary.Count == 3 && ordinary[0]!["inlineData"]!["data"]!.GetValue<string>() == "aGVsbG8=" &&
                ordinary[1]!["text"]!.GetValue<string>() == "继续根据工具结果回答" &&
                ordinary[2]!["text"]!.GetValue<string>() == "补充说明",
                "工具媒体、用户文字和后置系统提示必须按原顺序放入独立 user 消息，不能与 functionResponse 混放");
            Assert(JsonNode.DeepEquals(separated[1], converted["contents"]![1]) && before == mixed.ToJsonString(),
                "拆分工具结果不能改变历史模型调用、签名或调用方请求");
        }
        foreach (var model in new[] { "gemini-3-flash-preview", "gemini-4-neon", "models/gemini-4-carbon" })
        {
            var replay = body.DeepClone().AsObject();
            replay["model"] = model;
            foreach (var (cache, scope) in new[] { (new GeminiToolCallStore(), "provider/model"), (store, "other-provider") })
            {
                var restored = ClaudeGeminiTransform.ToGenerateContent(replay, cache, scope).Body;
                Assert(restored["contents"]![1]!["parts"]![0]!["thoughtSignature"]?.GetValue<string>() == "skip_thought_signature_validator",
                    $"{model} 在重启或切换供应商后必须补充工具签名占位值");
            }
        }
        body["messages"]![1]!["content"]![0]!["name"] = "other";
        ExpectInvalid(() => ClaudeGeminiTransform.ToGenerateContent(body, store, "provider/model"), "历史工具名称改变必须报错");
    }

    private static void ToolHistoryChanges()
    {
        foreach (var model in new[] { "gemini-3-flash-preview", "gemini-4-neon", "gemini-4-carbon", "gemini-2.5-pro" })
        foreach (var hasId in new[] { false, true })
        {
            var store = new GeminiToolCallStore();
            var part = Json("""
                {"functionCall":{"name":"Edit","args":{"file_path":"a.txt","old_string":"old","new_string":"new"}},
                 "thoughtSignature":"signed"}
                """);
            if (hasId)
                part["functionCall"]!["id"] = "upstream-call";
            var tool = ClaudeGeminiTransform.ToolUse(part, store, "scope");
            var body = Request();
            body["model"] = model;
            body["messages"]!.AsArray().Add(new JsonObject
            {
                ["role"] = "assistant", ["content"] = new JsonArray(tool.DeepClone())
            });
            body["messages"]!.AsArray().Add(new JsonObject
            {
                ["role"] = "user", ["content"] = new JsonArray(new JsonObject
                {
                    ["type"] = "tool_result", ["tool_use_id"] = tool["id"]!.DeepClone(), ["content"] = "updated"
                })
            });
            foreach (var changedInput in new[]
            {
                Json("""{"file_path":"a.txt","old_string":"old","new_string":"new","replace_all":false}"""),
                Json("""{"file_path":"E:\\work\\a.txt","old_string":"old","new_string":"new"}"""),
                Json("""{"file_path":"a.txt","old_string":"old","new_string":"changed"}""")
            })
            {
                var replay = body.DeepClone().AsObject();
                replay["messages"]![1]!["content"]![0]!["input"] = changedInput.DeepClone();
                var converted = ClaudeGeminiTransform.ToGenerateContent(replay, store, "scope").Body;
                var replayedPart = converted["contents"]![1]!["parts"]![0]!;
                var result = converted["contents"]![2]!["parts"]![0]!["functionResponse"]!;
                Assert(JsonNode.DeepEquals(replayedPart["functionCall"]!["args"], changedInput), "历史回放必须使用当前工具参数");
                Assert(replayedPart["thoughtSignature"]?.GetValue<string>() ==
                    (model.StartsWith("gemini-2.5", StringComparison.Ordinal) ? null : "skip_thought_signature_validator"),
                    "参数变化后不能沿用旧签名，Gemini 3/4 必须使用无签名历史占位值");
                Assert(JsonNode.DeepEquals(replayedPart["functionCall"]!["id"], part["functionCall"]!["id"]) &&
                    JsonNode.DeepEquals(result["id"], part["functionCall"]!["id"]) &&
                    result["name"]!.GetValue<string>() == "Edit", "重建调用与工具结果必须保留同一上游 ID 和工具名称");
                Assert(JsonNode.DeepEquals(converted, ClaudeGeminiTransform.ToGenerateContent(replay, store, "scope").Body),
                    "同一历史重试必须得到一致请求");
            }
            Assert(JsonNode.DeepEquals(store.Get("scope", tool["id"]!.GetValue<string>()), part), "历史回放不能修改原签名缓存");
            var unchanged = ClaudeGeminiTransform.ToGenerateContent(body, store, "scope").Body;
            Assert(JsonNode.DeepEquals(unchanged["contents"]![1]!["parts"]![0], part), "未改变的历史仍须原样回传签名");
            body["messages"]![1]!["content"]![0]!["input"] = new JsonArray();
            ExpectInvalid(() => ClaudeGeminiTransform.ToGenerateContent(body, store, "scope"), "参数变化兼容不能绕过 input 对象校验");
        }
    }

    private static void StreamMapping()
    {
        var store = new GeminiToolCallStore();
        var state = new GeminiToClaudeStream("gemini-3-flash-preview", store, "scope");
        var frames = new List<string>();
        frames.AddRange(state.Handle(Json("""{"candidates":[{"content":{"parts":[{"text":"你"}]}}]}""")));
        frames.AddRange(state.Handle(Json("""
            {"candidates":[{"content":{"parts":[{"text":"好"},
             {"functionCall":{"id":"call","name":"read","args":{"path":"a"}},"thoughtSignature":"signature"},
             {"functionCall":{"name":"read","args":{"path":"b"}}}
            ]},"finishReason":"STOP"}]}
            """)));
        frames.AddRange(state.Handle(Json("""{"usageMetadata":{"promptTokenCount":20,"cachedContentTokenCount":5,"totalTokenCount":27}}""")));
        frames.AddRange(state.Complete());
        var events = Events(string.Concat(frames));
        Assert(events[0]["type"]!.GetValue<string>() == "message_start" &&
            events[^1]["type"]!.GetValue<string>() == "message_stop", "SSE 生命周期不完整");
        Assert(string.Concat(events.Where(e => e["delta"]?["type"]?.GetValue<string>() == "text_delta")
            .Select(e => e["delta"]!["text"]!.GetValue<string>())) == "你好", "流式文本应逐段保留");
        var start = events.Where(e => e["type"]!.GetValue<string>() == "content_block_start").ToList();
        var stop = events.Where(e => e["type"]!.GetValue<string>() == "content_block_stop").ToList();
        Assert(start.Count == 3 && stop.Count == 3 &&
            start.Select(e => e["index"]!.GetValue<int>()).SequenceEqual(new[] { 0, 1, 2 }), "内容块索引或关闭事件错误");
        var final = events.Single(e => e["type"]!.GetValue<string>() == "message_delta");
        Assert(final["usage"]!["input_tokens"]!.GetValue<int>() == 15 &&
            final["usage"]!["cache_read_input_tokens"]!.GetValue<int>() == 5 &&
            final["usage"]!["output_tokens"]!.GetValue<int>() == 7, "尾帧 usage 应扣缓存并包含思考 token");
        var toolId = start[1]["content_block"]!["id"]!.GetValue<string>();
        Assert(store.Get("scope", toolId)!["thoughtSignature"]!.GetValue<string>() == "signature", "流式工具签名没有保存");
        Assert(!state.Complete().Any(), "终态不应重复输出");
        var truncated = new GeminiToClaudeStream("m", store, "scope");
        truncated.Handle(Json("""{"candidates":[{"content":{"parts":[{"functionCall":{"name":"run","args":{}}}]}}]}""")).ToList();
        var failure = string.Concat(truncated.Complete());
        Assert(failure.Contains("event: error") && !failure.Contains("tool_use") && !failure.Contains("message_stop"), "半截流不能执行工具或宣告成功");
        var refusal = ClaudeGeminiTransform.ToMessages(Json("""{"promptFeedback":{"blockReason":"SAFETY"}}"""), "m", store, "scope");
        Assert(refusal["stop_reason"]!.GetValue<string>() == "refusal", "安全拒绝必须保留");
        ExpectInvalid(() => ClaudeGeminiTransform.ToMessages(Json("{}"), "m", store, "scope"), "空响应不能当成功");
    }

    private static void ChatStreamMapping()
    {
        var state = new ChatToClaudeStream("chat-model");
        var frames = state.Handle(Json("""
            {"choices":[{"delta":{"content":"你好\nSSE","tool_calls":[
              {"index":0,"id":"call-1","function":{"name":"read","arguments":"{\"path\":\"a\"}"}}
            ]},"finish_reason":"tool_calls"}]}
            """)).Concat(state.Complete()).ToList();
        foreach (var frame in frames)
        {
            var body = Events(frame).Single();
            Assert(frame.StartsWith($"event: {body["type"]}\ndata: ", StringComparison.Ordinal) &&
                frame.EndsWith("\n\n", StringComparison.Ordinal), "SSE 帧名称或边界错误");
        }
        var events = Events(string.Concat(frames));
        var starts = events.Where(e => e["type"]!.GetValue<string>() == "content_block_start").ToList();
        var stops = events.Where(e => e["type"]!.GetValue<string>() == "content_block_stop").ToList();
        Assert(starts.Select(e => e["index"]!.GetValue<int>()).SequenceEqual(new[] { 0, 1 }) &&
            stops.Select(e => e["index"]!.GetValue<int>()).SequenceEqual(new[] { 0, 1 }), "Chat 内容块必须成对关闭");
        Assert(starts[1]["content_block"]!["name"]!.GetValue<string>() == "read" &&
            events.Single(e => e["delta"]?["type"]?.GetValue<string>() == "input_json_delta")["delta"]!["partial_json"]!
                .GetValue<string>() == "{\"path\":\"a\"}", "Chat 工具参数必须完整保留");
        Assert(events.Single(e => e["delta"]?["type"]?.GetValue<string>() == "text_delta")["delta"]!["text"]!
            .GetValue<string>() == "你好\nSSE" && events[^1]["type"]!.GetValue<string>() == "message_stop", "Chat 文本转义或终态错误");
    }

    private static DatabaseService DatabaseMigration(string path)
    {
        using (var connection = new SqliteConnection($"Data Source={path}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE Providers (Id INTEGER PRIMARY KEY, ToolType INTEGER, Name TEXT, BaseUrl TEXT, ApiKey TEXT,
                    IsActive INTEGER, SortOrder INTEGER, TestStatus INTEGER, UseChatCompletions INTEGER NOT NULL DEFAULT 0);
                INSERT INTO Providers VALUES (1,1,'existing','https://example.test','fake',1,0,1,1);
                """;
            command.ExecuteNonQuery();
        }
        var database = new DatabaseService(path);
        database.Initialize();
        var old = database.GetProviders(1).Single();
        Assert(old.UseChatCompletions && !old.UseGeminiNative && old.IsActive, "数据库迁移不能改变旧供应商");
        Assert(!old.ReplaceGeminiSystemPrompt, "旧供应商迁移后必须默认关闭提示词替换");
        Assert(!old.UseGeminiNonStreaming, "旧供应商迁移后必须默认关闭非流式请求");
        old.UseChatCompletions = false;
        old.UseGeminiNative = true;
        old.ReplaceGeminiSystemPrompt = true;
        old.UseGeminiNonStreaming = true;
        database.UpdateProvider(old);
        Assert(database.GetProviders(1).Single().UseGeminiNative, "编辑没有保存 Gemini 开关");
        Assert(database.GetProviders(1).Single().ReplaceGeminiSystemPrompt, "编辑没有保存提示词替换开关");
        Assert(database.GetProviders(1).Single().UseGeminiNonStreaming, "编辑没有保存非流式请求开关");
        var id = database.AddProvider(new Provider { ToolType = 1, Name = "Gemini", UseGeminiNative = true,
            ReplaceGeminiSystemPrompt = true, UseGeminiNonStreaming = true });
        Assert(database.GetProviders(1).Single(p => p.Id == id).UsesProxy, "新增没有保存 Gemini 开关");
        Assert(database.GetProviders(1).Single(p => p.Id == id).ReplaceGeminiSystemPrompt, "新增没有保存提示词替换开关");
        old.ReplaceGeminiSystemPrompt = false;
        old.UseGeminiNonStreaming = false;
        database.UpdateProvider(old);
        database.Initialize();
        Assert(!database.GetProviders(1).Single(p => p.Id == old.Id).ReplaceGeminiSystemPrompt &&
            database.GetProviders(1).Single(p => p.Id == id).ReplaceGeminiSystemPrompt, "关闭和重新初始化必须保留各供应商独立的替换选择");
        Assert(!database.GetProviders(1).Single(p => p.Id == old.Id).UseGeminiNonStreaming &&
            database.GetProviders(1).Single(p => p.Id == id).UseGeminiNonStreaming, "新增、关闭和重新初始化必须保留各供应商独立的非流式选择");
        var clipboard = JsonSerializer.Deserialize<ProviderClipboardData>(JsonSerializer.Serialize(
            new ProviderClipboardData { UseGeminiNative = true, ReplaceGeminiSystemPrompt = true, UseGeminiNonStreaming = true }))!;
        Assert(clipboard.UseGeminiNative && !JsonSerializer.Deserialize<ProviderClipboardData>("{}")!.UseGeminiNative, "剪贴板新旧格式兼容失败");
        Assert(clipboard.ReplaceGeminiSystemPrompt &&
            !JsonSerializer.Deserialize<ProviderClipboardData>("""{"UseGeminiNative":true}""")!.ReplaceGeminiSystemPrompt,
            "复制必须保留替换开关，旧 Gemini 剪贴板数据必须默认关闭替换");
        Assert(clipboard.UseGeminiNonStreaming &&
            !JsonSerializer.Deserialize<ProviderClipboardData>("""{"UseGeminiNative":true}""")!.UseGeminiNonStreaming,
            "复制必须保留非流式开关，旧 Gemini 剪贴板数据必须默认关闭非流式请求");
        return database;
    }

    private static async Task ProxyAndProbeAsync(DatabaseService database)
    {
        var upstreamUrl = FreeUrl();
        using var upstream = new HttpListener();
        upstream.Prefixes.Add(upstreamUrl + "/");
        upstream.Start();
        var proxyUrl = FreeUrl();
        using var proxy = new ClaudeProxyService(proxyUrl);
        var provider = new Provider
        {
            Id = 7, ToolType = 1, BaseUrl = upstreamUrl + "/gateway", ApiKey = "fake-test-key",
            TestModel = "gemini-3-flash-preview", UseGeminiNative = true
        };
        proxy.Start(provider);
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        async Task<HttpResponseMessage> Exchange(JsonObject body, string reply, string mime = "application/json",
            int status = 200, Action<HttpListenerRequest, JsonObject>? check = null)
        {
            var serve = Serve(upstream, reply, mime, status, check);
            var send = client.PostAsync(proxyUrl + "/v1/messages?beta=true",
                new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"));
            await Task.WhenAll(serve, send);
            return await send;
        }
        using (var response = await Exchange(Request(), Answer, check: (request, body) =>
        {
            Assert(request.Url!.AbsolutePath == "/gateway/v1beta/models/gemini-3-flash-preview:generateContent", "非流式路径错误");
            Assert(request.Headers["x-goog-api-key"] == "fake-test-key" && request.Headers["Authorization"] is null, "Gemini 鉴权头错误");
            Assert(body["contents"] is JsonArray && body["messages"] is null, "代理没有转换请求");
        }))
        {
            var message = Json(await response.Content.ReadAsStringAsync());
            Assert(response.IsSuccessStatusCode && message["content"]![0]!["text"]!.GetValue<string>() == "你好", "HTTP JSON 转换失败");
        }
        using (var response = await Exchange(Request(true), "data: " + Answer.ReplaceLineEndings("") + "\n\n", "text/event-stream",
            check: (request, _) => Assert(request.Url!.AbsolutePath.EndsWith(":streamGenerateContent") && request.Url.Query == "?alt=sse", "流式地址错误")))
        {
            var events = Events(await response.Content.ReadAsStringAsync());
            Assert(response.Content.Headers.ContentType!.MediaType == "text/event-stream" &&
                events[^1]["type"]!.GetValue<string>() == "message_stop", "HTTP SSE 转换失败");
        }
        using (var response = await Exchange(Request(true), Answer))
            Assert((await response.Content.ReadAsStringAsync()).Contains("event: message_stop"), "上游 JSON 响应必须能转换为 SSE");
        foreach (var (unavailable, fallbackStatus) in new[] { (404, 200), (405, 200), (501, 200), (404, 404), (404, 429) })
        {
            async Task GenerateOnly()
            {
                JsonObject? initialBody = null;
                await Serve(upstream, """{"error":{"message":"stream endpoint unavailable"}}""", status: unavailable,
                    check: (request, body) =>
                    {
                        Assert(request.Url!.AbsolutePath.EndsWith(":streamGenerateContent") && request.Url.Query == "?alt=sse",
                            "Claude 应先尝试 Gemini 流式端点");
                        initialBody = body;
                    });
                await Serve(upstream, fallbackStatus == 200 ? Answer : """{"error":{"message":"fallback failed"}}""",
                    status: fallbackStatus, check: (request, body) =>
                    {
                        Assert(request.Url!.AbsolutePath == "/gateway/v1beta/models/gemini-3-flash-preview:generateContent" &&
                            request.Url.Query.Length == 0 && request.Headers["x-goog-api-key"] == provider.ApiKey,
                            "Claude 回退必须使用同一模型和鉴权，移除 SSE 查询参数");
                        Assert(JsonNode.DeepEquals(initialBody, body), "Claude 回退不能改变转换后的请求体");
                    });
            }
            var serve = GenerateOnly();
            var send = client.PostAsync(proxyUrl + "/v1/messages?beta=true",
                new StringContent(Request(true).ToJsonString(), Encoding.UTF8, "application/json"));
            await Task.WhenAll(serve, send);
            using var response = await send;
            var text = await response.Content.ReadAsStringAsync();
            Assert((int)response.StatusCode == fallbackStatus, "Claude 回退必须保留非流式端点的状态码");
            if (fallbackStatus != 200)
            {
                Assert(text.Contains("fallback failed"), "Claude 回退失败必须透传错误，不能继续重试");
                continue;
            }
            var events = Events(text);
            Assert(response.Content.Headers.ContentType!.MediaType == "text/event-stream" &&
                events.Single(e => e["delta"]?["type"]?.GetValue<string>() == "text_delta")["delta"]!["text"]!.GetValue<string>() == "你好" &&
                events[^1]["type"]!.GetValue<string>() == "message_stop", "Claude 回退响应必须转换为完整的 Anthropic SSE");
        }
        foreach (var (stream, status) in new[] { (false, 404), (false, 429), (true, 429) })
        {
            using var response = await Exchange(Request(stream), """{"error":{"message":"upstream failed"}}""", status: status);
            Assert((int)response.StatusCode == status && (await response.Content.ReadAsStringAsync()).Contains("upstream failed"),
                "非流式请求或 429 错误必须直接透传，不能触发端点回退");
        }
        using (var response = await Exchange(Request(true), "data: invalid-json\n\n", "text/event-stream"))
        {
            var text = await response.Content.ReadAsStringAsync();
            Assert(text.Contains("event: error") && !text.Contains("message_stop"), "损坏 SSE 不能伪装成功");
        }
        var apiTest = new ApiTestService(new AppSettingsService(database));
        const string identity = "You are a Claude agent, built on Anthropic's Claude Agent SDK.";
        foreach (var (replace, nonStreaming) in new[] { (false, false), (true, false), (false, true), (true, true), (false, false) })
        {
            provider.ReplaceGeminiSystemPrompt = replace;
            provider.UseGeminiNonStreaming = nonStreaming;
            proxy.Start(provider);
            var expected = replace ? "You are an interactive CLI coding agent." : identity;
            foreach (var stream in new[] { false, true })
            {
                var body = Request(stream);
                body["system"] = identity;
                using var response = await Exchange(body, Answer, check: (request, sent) =>
                {
                    var upstreamStream = stream && !nonStreaming;
                    Assert(request.Url!.AbsolutePath.EndsWith(upstreamStream ? ":streamGenerateContent" : ":generateContent") &&
                        request.Url.Query == (upstreamStream ? "?alt=sse" : string.Empty) &&
                        request.Headers["Accept"] == (upstreamStream ? "text/event-stream" : "application/json"),
                        "Claude 必须按供应商选项切换上游端点和响应格式");
                    Assert(sent["systemInstruction"]!["parts"]![0]!["text"]!.GetValue<string>() == expected,
                        "代理必须在流式、非流式请求及切换开关后遵循供应商的替换选择");
                });
                Assert(response.IsSuccessStatusCode, "切换替换开关后代理请求失败");
                var text = await response.Content.ReadAsStringAsync();
                if (stream)
                {
                    var events = Events(text);
                    Assert(response.Content.Headers.ContentType!.MediaType == "text/event-stream" &&
                        events.Single(e => e["delta"]?["type"]?.GetValue<string>() == "text_delta")["delta"]!["text"]!.GetValue<string>() == "你好" &&
                        events[^1]["type"]!.GetValue<string>() == "message_stop", "非流式上游必须完整转换为 Claude SSE");
                }
                else
                    Assert(Json(text)["content"]![0]!["text"]!.GetValue<string>() == "你好", "非流式客户端必须仍收到 Claude JSON");
            }
            if (nonStreaming)
                foreach (var status in new[] { 404, 405, 501, 429 })
                {
                    using var response = await Exchange(Request(true), """{"error":{"message":"generate failed"}}""", status: status);
                    Assert((int)response.StatusCode == status && (await response.Content.ReadAsStringAsync()).Contains("generate failed"),
                        "强制非流式请求失败必须直接透传，不能再次回退到相同端点");
                }
            var serve = Serve(upstream, Answer, check: (_, sent) =>
                Assert(sent["systemInstruction"]!["parts"]![0]!["text"]!.GetValue<string>() == expected,
                    "连通性测试必须与实际代理使用相同的提示词替换选择"));
            var probe = apiTest.TestProviderAsync(provider);
            await Task.WhenAll(serve, probe);
            Assert(probe.Result.Success, "切换替换开关后连通性测试失败");
        }
        var invalidModelProbe = await apiTest.TestProviderAsync(new Provider
        {
            ToolType = 1, BaseUrl = provider.BaseUrl, ApiKey = provider.ApiKey,
            TestModel = "models/", UseGeminiNative = true
        });
        Assert(!invalidModelProbe.Success && invalidModelProbe.Message.Contains("model") && invalidModelProbe.ResponseTimeMs is null,
            "无效 Gemini 模型名称必须返回失败结果和校验信息，不能向 UI 抛出异常");
        var models = new ModelDiscoveryService(apiTest);
        var discoveryServe = Serve(upstream, """{"models":[{"name":"models/gemini-3-flash-preview"}],"nextPageToken":"next/token"}""",
            check: (request, _) => Assert(request.Url!.AbsolutePath == "/gateway/v1beta/models", "模型发现路径错误"));
        var discovery = models.GetModelsAsync(provider);
        await discoveryServe;
        await Serve(upstream, """{"models":[{"name":"models/gemini-2.5-pro"}]}""",
            check: (request, _) => Assert(HttpUtility.ParseQueryString(request.Url!.Query)["pageToken"] == "next/token" &&
                request.Headers["x-goog-api-key"] == "fake-test-key", "分页令牌或鉴权错误"));
        var discovered = await discovery;
        Assert(discovered.Success && discovered.Models.SequenceEqual(new[] { "gemini-3-flash-preview", "gemini-2.5-pro" }), "模型分页有遗漏");
        var fallbackServe1 = Serve(upstream, """{"error":{"message":"Invalid URL (GET /v1beta/models)"}}""", status: 404,
            check: (request, _) => Assert(request.Url!.AbsolutePath == "/gateway/v1beta/models", "回退前应先请求 Gemini 模型列表"));
        var fallbackDiscovery = models.GetModelsAsync(provider);
        await fallbackServe1;
        await Serve(upstream, """{"data":[{"id":"gemini-3-flash-preview"}]}""",
            check: (request, _) => Assert(request.Url!.AbsolutePath == "/gateway/v1/models" &&
                request.Headers["Authorization"] == "Bearer fake-test-key" && request.Headers["x-goog-api-key"] is null, "404 回退路径或鉴权错误"));
        var fallbackResult = await fallbackDiscovery;
        Assert(fallbackResult.Success && fallbackResult.Models.SequenceEqual(new[] { "gemini-3-flash-preview" }), "404 回退解析失败");
        var sseAnswer = ": heartbeat\n\nevent: message\nid: 1\nretry: 1000\ndata: " + Answer.ReplaceLineEndings("") + "\n\n";
        var multilineAnswer = "data: " + Answer.ReplaceLineEndings("\ndata: ") + "\n\n";
        foreach (var (reply, mime) in new[]
        {
            (Answer, "application/json"), (sseAnswer, "text/event-stream"), (multilineAnswer, "text/event-stream")
        })
        {
            var probeServe = Serve(upstream, reply, mime, check: (request, body) =>
                Assert(request.Url!.AbsolutePath.EndsWith(":generateContent") && request.Url.Query.Length == 0 &&
                    request.Headers["x-goog-api-key"] == provider.ApiKey && body["contents"] is JsonArray,
                    "Claude 连通测试必须使用 Gemini 非流式端点及鉴权"));
            var probe = apiTest.TestProviderAsync(provider);
            await Task.WhenAll(probeServe, probe);
            Assert((await probe).Success, "有效 Gemini JSON 或 SSE（含心跳、控制字段、多行 JSON）应测试成功");
        }
        foreach (var (reply, mime) in new[]
        {
            ("""{"promptFeedback":{"blockReason":"SAFETY"}}""", "application/json"),
            ("{}", "application/json"),
            ("""{"candidates":[{"finishReason":"FINISH_REASON_UNSPECIFIED"}]}""", "application/json"),
            ("""{"candidates":[{"content":{"parts":[null]},"finishReason":"STOP"}]}""", "application/json"),
            ("""{"candidates":[{"content":{"parts":[{"thought":"invalid"}]},"finishReason":"STOP"}]}""", "application/json"),
            ("""{"candidates":[{"content":{"parts":[{"functionCall":{"name":"read","args":[]}}]},"finishReason":"STOP"}]}""", "application/json"),
            ("""{"candidates":[{"content":{"parts":[{"functionCall":{"args":{}}}]},"finishReason":"STOP"}]}""", "application/json"),
            ("""{"candidates":[{"finishReason":"STOP"}],"usageMetadata":{"promptTokenCount":"invalid"}}""", "application/json"),
            ("data: {\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"partial\"}]}}]}\n\n", "text/event-stream")
        })
        {
            var failedServe = Serve(upstream, reply, mime);
            var failedProbe = apiTest.TestProviderAsync(provider);
            await Task.WhenAll(failedServe, failedProbe);
            Assert(!(await failedProbe).Success, "Gemini 拒绝或提前结束不能显示测试成功");
        }
        foreach (var finish in new[] { "SAFETY", "RECITATION", "SPII", "BLOCKLIST", "PROHIBITED_CONTENT", "MALFORMED_FUNCTION_CALL", "UNEXPECTED_TOOL_CALL" })
        {
            var payload = new JsonObject { ["candidates"] = new JsonArray(new JsonObject { ["finishReason"] = finish }) }.ToJsonString();
            foreach (var mime in new[] { "application/json", "text/event-stream" })
            {
                var reply = mime == "application/json" ? payload : sseAnswer + $"data: {payload}\n\n";
                var serve = Serve(upstream, reply, mime);
                var probe = apiTest.TestProviderAsync(provider);
                await Task.WhenAll(serve, probe);
                Assert(!probe.Result.Success && probe.Result.Message.Contains(finish), "JSON 和 SSE 必须保留拒绝或工具错误原因，终态不能掩盖尾帧错误");
            }
        }
        var errorServe = Serve(upstream, sseAnswer + "data: {\"error\":{\"message\":\"late-error\"}}\n\n", "text/event-stream");
        var errorProbe = apiTest.TestProviderAsync(provider);
        await Task.WhenAll(errorServe, errorProbe);
        Assert(!errorProbe.Result.Success && errorProbe.Result.Message.Contains("late-error"), "终态后也必须校验上游错误");
        foreach (var payload in new[] { "{broken", "invalid-json", "null", "[]", "" })
        {
            var corruptFrame = $"data: {payload}\n\n";
            foreach (var reply in new[] { corruptFrame + sseAnswer, sseAnswer + corruptFrame })
            {
                var failedServe = Serve(upstream, reply, "text/event-stream");
                var failedProbe = apiTest.TestProviderAsync(provider);
                await Task.WhenAll(failedServe, failedProbe);
                var failure = await failedProbe;
                Assert(!failure.Success && failure.Message.Contains("JSON"),
                    $"损坏 Gemini 数据帧 {payload} 不能被正常终态掩盖，必须返回 JSON 错误");
                using var response = await Exchange(Request(true), reply, "text/event-stream");
                var events = await response.Content.ReadAsStringAsync();
                Assert(events.Contains("event: error") && !events.Contains("event: message_stop"),
                    "同一损坏 Gemini 流在测试与实际代理中都必须失败");
            }
        }
        provider.UseGeminiNative = false;
        provider.UseChatCompletions = true;
        provider.ReplaceGeminiSystemPrompt = true;
        provider.UseGeminiNonStreaming = true;
        proxy.Start(provider);
        using (var response = await Exchange(Request(true), """{"error":{"message":"chat endpoint unavailable"}}""", status: 404))
            Assert(response.StatusCode == HttpStatusCode.NotFound && (await response.Content.ReadAsStringAsync()).Contains("chat endpoint unavailable"),
                "Chat 适配不能触发 Gemini 端点回退");
        var chatRequest = Request();
        chatRequest["system"] = identity;
        using var chatResponse = await Exchange(chatRequest,
            """{"id":"chat-1","choices":[{"message":{"role":"assistant","content":"chat"},"finish_reason":"stop"}]}""",
            check: (request, body) => Assert(request.Url!.AbsolutePath == "/gateway/chat/completions" &&
                request.Headers["Authorization"] == "Bearer fake-test-key" &&
                body["messages"]![0]!["content"]!.GetValue<string>() == identity, "原 Chat 适配及其系统提示词不能被改变"));
        Assert(Json(await chatResponse.Content.ReadAsStringAsync())["content"]![0]!["text"]!.GetValue<string>() == "chat", "原 Chat 响应转换回归");
        foreach (var (reply, mime) in new[]
        {
            ("""{"choices":[{"message":{"content":"chat"},"finish_reason":"stop"}]}""", "application/json"),
            ("data: {\"choices\":[{\"delta\":{\"content\":\"chat\"},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n", "text/event-stream")
        })
        {
            using var response = await Exchange(Request(true), reply, mime);
            var events = Events(await response.Content.ReadAsStringAsync());
            Assert(response.IsSuccessStatusCode && response.Content.Headers.ContentType!.MediaType == "text/event-stream" &&
                events.Single(e => e["delta"]?["type"]?.GetValue<string>() == "text_delta")["delta"]!["text"]!.GetValue<string>() == "chat" &&
                events[^1]["type"]!.GetValue<string>() == "message_stop", "Chat SSE 和 JSON 回退都必须完整输出文本及终态");
        }
        foreach (var stream in new[] { false, true })
        {
            using var response = await Exchange(Request(stream), "null");
            Assert(response.StatusCode == HttpStatusCode.BadGateway, "Chat JSON 校验必须覆盖非流式和流式回退路径");
        }
    }

    private static async Task Serve(HttpListener listener, string reply, string mime = "application/json", int status = 200,
        Action<HttpListenerRequest, JsonObject>? check = null)
    {
        var context = await listener.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
            var body = await reader.ReadToEndAsync();
            check?.Invoke(context.Request, body.Length == 0 ? new JsonObject() : Json(body));
            context.Response.StatusCode = status;
            context.Response.ContentType = mime;
            var bytes = Encoding.UTF8.GetBytes(reply);
            context.Response.ContentLength64 = bytes.Length;
            // 拆开 UTF-8 和 SSE 边界，检查传输层不会依赖网络分块位置。
            for (var offset = 0; offset < bytes.Length; offset += 17)
                await context.Response.OutputStream.WriteAsync(bytes.AsMemory(offset, Math.Min(17, bytes.Length - offset)));
        }
        finally { context.Response.Close(); }
    }

    private static string FreeUrl()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
    }

    private static List<JsonObject> Events(string value) => value.Split('\n')
        .Where(line => line.StartsWith("data: ", StringComparison.Ordinal)).Select(line => Json(line[6..])).ToList();

    private static void ExpectInvalid(Action action, string message)
    {
        try { action(); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException(message);
    }
}
