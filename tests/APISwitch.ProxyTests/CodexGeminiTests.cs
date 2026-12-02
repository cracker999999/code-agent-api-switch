using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using APISwitch.Models;
using APISwitch.Services;

internal static partial class Program
{
    private static JsonObject CodexRequest(bool stream = false) => Json("""
        {"model":"models/gemini-3-flash-preview","instructions":"You are Codex, a coding agent based on GPT-5.",
         "input":[{"role":"user","content":"检查文件"}],
         "tools":[
           {"type":"namespace","name":"functions","tools":[{"type":"function","name":"read_file",
             "parameters":{"type":"object","properties":{"path":{"type":["string","null"]}},"required":["path"],"additionalProperties":false}}]},
           {"type":"custom","name":"apply_patch","format":{"type":"grammar","syntax":"lark","definition":"start: /.+/"}},
           {"type":"tool_search"},{"type":"function","name":"shell_command",
             "parameters":{"type":"object","properties":{"command":{"type":"string"}}}}],
         "tool_choice":"auto","store":false,"include":["reasoning.encrypted_content"]}
        """).WithStream(stream);

    private static JsonObject WithStream(this JsonObject request, bool stream)
    {
        request["stream"] = stream;
        return request;
    }

    private const string CodexToolAnswer = """
        {"responseId":"codex-tools","modelVersion":"gemini-3-flash-preview",
         "candidates":[{"content":{"role":"model","parts":[
           {"thought":true,"text":"内部思考"},
           {"text":"读取文件后修改。"},
           {"functionCall":{"id":"read-id","name":"functions__read_file","args":{"path":"a.txt"}},"thoughtSignature":"read-signature"},
           {"functionCall":{"name":"apply_patch","args":{"input":"*** Begin Patch\n*** Add File: a.txt\n+ok\n*** End Patch"}},"thoughtSignature":"patch-signature"},
           {"functionCall":{"name":"tool_search","args":{"query":"search files"}},"thoughtSignature":"search-signature"},
           {"functionCall":{"name":"shell_command","args":{"command":"dotnet test"}},"thoughtSignature":"shell-signature"}
         ]},"finishReason":"STOP"}],
         "usageMetadata":{"promptTokenCount":20,"cachedContentTokenCount":5,"candidatesTokenCount":3,"thoughtsTokenCount":4,"totalTokenCount":27}}
        """;

    private static void CodexGeminiRequests()
    {
        var body = CodexRequest(true);
        body["input"]!.AsArray().Insert(0, Json("""{"role":"developer","content":[{"type":"input_text","text":"保留项目指令和 ~/.codex 路径。"}]}"""));
        body["input"]![1]!["content"] = JsonNode.Parse("""
            [{"type":"input_text","text":"图片"},
             {"type":"input_image","image_url":"data:image/png;base64,aGVsbG8="},
             {"type":"input_file","file_data":"data:application/pdf;base64,aGVsbG8="}]
            """);
        body["max_output_tokens"] = 1234;
        body["reasoning"] = Json("""{"effort":"xhigh"}""");
        body["text"] = Json("""{"format":{"type":"json_schema","schema":{"type":"object","additionalProperties":false}}}""");
        var before = body.ToJsonString();
        var (request, tools) = CodexGeminiTransform.ToGenerateContent(body);
        Assert(request.Stream && request.Model == "gemini-3-flash-preview", "Codex Gemini 模型或流式字段丢失");
        Assert(request.Body["systemInstruction"]!["parts"]![0]!["text"]!.GetValue<string>().StartsWith("You are Codex,"),
            "Codex Gemini 默认不得替换提示词");
        var replaced = CodexGeminiTransform.ToGenerateContent(body, replaceSystemPrompt: true).Request.Body;
        Assert(replaced["systemInstruction"]!["parts"]![0]!["text"]!.GetValue<string>() ==
            "You are an interactive CLI coding agent.\n\n保留项目指令和 ~/.codex 路径。", "身份替换不能吞掉开发者指令或改写路径");
        var generation = request.Body["generationConfig"]!;
        Assert(generation["maxOutputTokens"]!.GetValue<int>() == 1234 &&
            generation["thinkingConfig"]!["thinkingLevel"]!.GetValue<string>() == "high" &&
            generation["responseMimeType"]!.GetValue<string>() == "application/json" &&
            generation["responseJsonSchema"]!["additionalProperties"]!.GetValue<bool>() == false, "Responses 参数或输出 schema 丢失");
        Assert(request.Body["contents"]![0]!["parts"]![1]!["inlineData"]!["mimeType"]!.GetValue<string>() == "image/png" &&
            request.Body["contents"]![0]!["parts"]![2]!["inlineData"]!["mimeType"]!.GetValue<string>() == "application/pdf",
            "Responses 图片和文件没有转换为 Gemini inlineData");
        Assert(request.Body["tools"]![0]!["functionDeclarations"]!.AsArray().Count == 4 &&
            request.Body["tools"]![0]!["functionDeclarations"]![0]!["parametersJsonSchema"]!["additionalProperties"]!.GetValue<bool>() == false,
            "命名空间、自定义工具、搜索或 schema 丢失");
        Assert(tools.IsCustom("apply_patch") && tools.Lookup("functions__read_file")!.Namespace == "functions", "Codex 工具上下文丢失");
        Assert(before == body.ToJsonString(), "Responses 转换修改了调用方 input 或工具");
        Assert(request.Body["instructions"] is null && request.Body["include"] is null && request.Body["store"] is null,
            "不能把 OpenAI 专有字段发给 Gemini");
        body["tool_choice"] = Json("""{"type":"function","name":"read_file","namespace":"functions"}""");
        Assert(CodexGeminiTransform.ToGenerateContent(body).Request.Body["toolConfig"]!["functionCallingConfig"]!
            ["allowedFunctionNames"]![0]!.GetValue<string>() == "functions__read_file", "指定命名空间工具没有映射");
        foreach (var (effort, expected) in new[] { ("none", "minimal"), ("low", "low"), ("medium", "medium"), ("xhigh", "high") })
        {
            body["reasoning"]!["effort"] = effort;
            Assert(CodexGeminiTransform.ToGenerateContent(body).Request.Body["generationConfig"]!["thinkingConfig"]!
                ["thinkingLevel"]!.GetValue<string>() == expected, "Codex 思考档位转换错误");
        }
        var simple = CodexRequest();
        simple["input"] = "hello";
        Assert(CodexGeminiTransform.ToGenerateContent(simple).Request.Body["contents"]![0]!["parts"]![0]!["text"]!
            .GetValue<string>() == "hello", "Responses 字符串 input 丢失");
        foreach (var invalid in new[]
        {
            """{"previous_response_id":"resp-old"}""",
            """{"input":[{"type":"function_call","name":"x","call_id":"c","arguments":"[]"}]}""",
            """{"input":[{"role":"user","content":[{"type":"input_image","image_url":"data:image/png;base64,invalid!"}]}]}""",
            """{"input":[{"role":"user","content":[{"type":"input_file","file_id":"file-1"}]}]}""",
            """{"input":[{"type":"item_reference","id":"old"}]}""",
            """{"tools":[{"type":"web_search"}]}""",
            """{"tools":[{"type":"function","name":"bad","parameters":{"type":"array"}}]}""",
            """{"parallel_tool_calls":"false"}""",
            """{"tool_choice":{"type":"function","name":"missing"}}"""
        })
        {
            var requestBody = CodexRequest();
            foreach (var field in Json(invalid))
                requestBody[field.Key] = field.Value?.DeepClone();
            ExpectInvalid(() => CodexGeminiTransform.ToGenerateContent(requestBody), $"不支持或损坏的 Responses 输入必须报错：{invalid}");
        }
    }

    private static void CodexGeminiToolsAndStreams()
    {
        var body = CodexRequest();
        var store = new GeminiToolCallStore();
        var (_, context) = CodexGeminiTransform.ToGenerateContent(body);
        var state = new GeminiToCodexStream("gemini-3-flash-preview", context, store, "scope");
        var chunk = Json(CodexToolAnswer);
        var before = chunk.ToJsonString();
        var first = string.Concat(state.Handle(chunk));
        Assert(!first.Contains("function_call_arguments") && !first.Contains("custom_tool_call_input"),
            "收到 finishReason 后仍需读完流，确认没有尾部错误才发布工具");
        var events = Events(first + string.Concat(state.Complete()));
        var response = events[^1]["response"]!;
        Assert(events[^1]["type"]!.GetValue<string>() == "response.completed" && state.IsCompleted, "Codex 流缺少终态");
        Assert(events.Select(e => e["sequence_number"]!.GetValue<int>()).SequenceEqual(Enumerable.Range(0, events.Count)),
            "Responses sequence_number 必须连续");
        Assert(!first.Contains("内部思考") && response["usage"]!["input_tokens"]!.GetValue<int>() == 20 &&
            response["usage"]!["output_tokens"]!.GetValue<int>() == 7 &&
            response["usage"]!["input_tokens_details"]!["cached_tokens"]!.GetValue<int>() == 5 &&
            response["usage"]!["output_tokens_details"]!["reasoning_tokens"]!.GetValue<int>() == 4, "Codex 用量或内部思考处理错误");
        var output = response["output"]!.AsArray();
        var calls = output.OfType<JsonObject>().Where(i => i["call_id"] is not null).ToList();
        Assert(calls.Count == 4 && calls.Select(c => c["call_id"]!.GetValue<string>()).Distinct().Count() == 4, "并行工具 ID 丢失或重复");
        Assert(calls[0]["name"]!.GetValue<string>() == "read_file" && calls[0]["namespace"]!.GetValue<string>() == "functions",
            "命名空间工具没有恢复");
        Assert(calls[1]["type"]!.GetValue<string>() == "custom_tool_call" &&
            calls[1]["input"]!.GetValue<string>().StartsWith("*** Begin Patch\n") &&
            calls[2]["type"]!.GetValue<string>() == "tool_search_call", "补丁或工具搜索没有恢复为 Responses 类型");
        Assert(before == chunk.ToJsonString(), "Gemini 流转换修改了输入对象");

        foreach (var item in output)
            body["input"]!.AsArray().Add(item!.DeepClone());
        foreach (var call in calls)
        {
            var type = call["type"]!.GetValue<string>();
            var result = new JsonObject
            {
                ["type"] = type == "tool_search_call" ? "tool_search_output"
                    : type == "custom_tool_call" ? "custom_tool_call_output" : "function_call_output",
                ["call_id"] = call["call_id"]!.DeepClone(), ["output"] = "执行成功"
            };
            if (type == "tool_search_call")
                result["tools"] = JsonNode.Parse("""
                    [{"type":"namespace","name":"mcp","tools":[{"type":"function","name":"find","parameters":{"type":"object","properties":{}}}]}]
                    """);
            body["input"]!.AsArray().Add(result);
        }
        var replay = CodexGeminiTransform.ToGenerateContent(body, store, "scope").Request.Body;
        var sentCalls = replay["contents"]!.AsArray().SelectMany(c => c!["parts"]!.AsArray())
            .Where(p => p!["functionCall"] is not null).ToArray();
        var originalCalls = chunk["candidates"]![0]!["content"]!["parts"]!.AsArray().Where(p => p!["functionCall"] is not null).ToArray();
        Assert(sentCalls.Length == 4 && sentCalls.Zip(originalCalls).All(p => JsonNode.DeepEquals(p.First, p.Second)),
            "Responses 工具历史必须原样回传参数、ID 和 thoughtSignature");
        var results = replay["contents"]!.AsArray().Last()!["parts"]!.AsArray();
        Assert(results.Count == 4 && results[0]!["functionResponse"]!["id"]!.GetValue<string>() == "read-id" &&
            replay["tools"]![0]!["functionDeclarations"]!.AsArray().Count == 5, "并行结果配对或动态发现工具丢失");
        var followUp = body.DeepClone().AsObject();
        followUp["input"]!.AsArray().Add(Json("""{"role":"user","content":"继续根据工具结果回答"}"""));
        var followUpBefore = followUp.ToJsonString();
        var continued = CodexGeminiTransform.ToGenerateContent(followUp, store, "scope").Request.Body["contents"]!.AsArray();
        Assert(JsonNode.DeepEquals(continued[continued.Count - 2]!["parts"], results) &&
            continued.Last()!["role"]!.GetValue<string>() == "user" &&
            continued.Last()!["parts"]!.AsArray().Count == 1 &&
            continued.Last()!["parts"]![0]!["text"]!.GetValue<string>() == "继续根据工具结果回答" &&
            followUpBefore == followUp.ToJsonString(),
            "Codex 工具结果后的用户文字必须单独发送，保留全部并行结果且不修改原请求");
        var uncached = CodexGeminiTransform.ToGenerateContent(body, new GeminiToolCallStore(), "other").Request.Body;
        Assert(uncached["contents"]!.AsArray().SelectMany(c => c!["parts"]!.AsArray()).Where(p => p!["functionCall"] is not null)
            .All(p => p!["thoughtSignature"]!.GetValue<string>() == "skip_thought_signature_validator"), "重启或切换供应商后的工具历史不兼容");

        foreach (var finish in new[] { "MAX_TOKENS", "SAFETY", "MALFORMED_FUNCTION_CALL", "UNEXPECTED_TOOL_CALL", "OTHER", "" })
        {
            var incomplete = Json(CodexToolAnswer);
            incomplete["candidates"]![0]!["finishReason"] = finish;
            var failed = new GeminiToCodexStream("m", context, new GeminiToolCallStore(), "scope");
            var outputEvents = Events(string.Concat(failed.Handle(incomplete)) + string.Concat(failed.Complete()));
            Assert(!outputEvents.Any(e => e["type"]!.GetValue<string>().Contains("call")), "拒绝、截断或错误不能发布可执行工具");
            Assert(outputEvents[^1]["type"]!.GetValue<string>() == (finish == "MAX_TOKENS" ? "response.incomplete"
                : finish == "SAFETY" ? "response.completed" : "response.failed"), "Codex 终态语义错误");
            if (finish.Length > 0)
            {
                var overridden = new GeminiToCodexStream("m", context, new GeminiToolCallStore(), "scope");
                var all = string.Concat(overridden.Handle(incomplete)) + string.Concat(overridden.Handle(Json(Answer))) +
                    string.Concat(overridden.Complete());
                Assert(!Events(all).Any(e => e["type"]!.GetValue<string>().Contains("call")), "后续 STOP 不能覆盖异常终态并发布工具");
            }
        }
        ExpectInvalid(() => new GeminiToCodexStream("m", context, store, "scope", allowParallelTools: false)
            .FromJson(Json(CodexToolAnswer)), "禁止并行时不能交付多个工具调用");
        var blocked = new GeminiToCodexStream("m", context, store, "scope")
            .FromJson(Json("""{"promptFeedback":{"blockReason":"SAFETY"}}"""));
        Assert(blocked["output"]![0]!["content"]![0]!["type"]!.GetValue<string>() == "refusal", "Gemini 拒绝必须保留 refusal");
        var invalidTool = Json(CodexToolAnswer);
        invalidTool["candidates"]![0]!["content"]!["parts"]![3]!["functionCall"]!["args"] = new JsonObject();
        ExpectInvalid(() => new GeminiToCodexStream("m", context, store, "scope").FromJson(invalidTool),
            "自定义工具不能把缺失 input 的 JSON 交给 apply_patch");
        var invalidEvents = Events(string.Concat(new GeminiToCodexStream("m", context, store, "scope").Handle(invalidTool)));
        Assert(invalidEvents[^1]["type"]!.GetValue<string>() == "response.failed" &&
            invalidEvents.Select(e => e["sequence_number"]!.GetValue<int>()).SequenceEqual(Enumerable.Range(0, invalidEvents.Count)),
            "帧内参数校验失败时必须保留已生成的文本事件和连续序号");
        var textOnly = new GeminiToCodexStream("m", context, store, "scope").FromJson(Json(Answer));
        Assert(textOnly["output"]![0]!["content"]![0]!["text"]!.GetValue<string>() == "你好", "Gemini JSON 响应没有转为 Responses");
    }

    private static async Task CodexGeminiProxyAsync(DatabaseService database)
    {
        var upstreamUrl = FreeUrl();
        using var upstream = new HttpListener();
        upstream.Prefixes.Add(upstreamUrl + "/");
        upstream.Start();
        var proxyUrl = FreeUrl();
        using var proxy = new CodexProxyService(proxyUrl);
        var provider = new Provider
        {
            ToolType = 0, Name = "Codex Gemini", BaseUrl = upstreamUrl + "/gateway", ApiKey = "fake-codex-key",
            UseGeminiNative = true, TestModel = "gemini-2.5-flash"
        };
        provider.Id = database.AddProvider(provider);
        provider = database.GetProviders(0).Single(p => p.Id == provider.Id);
        Assert(provider.UsesProxy && provider.AdapterDisplay == "Gemini 适配" && !provider.ReplaceGeminiSystemPrompt,
            "Codex Gemini 供应商保存、标记或缺省值错误");
        proxy.Start(provider);
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        async Task<HttpResponseMessage> Exchange(JsonObject body, string reply, string mime = "application/json",
            int status = 200, Action<HttpListenerRequest, JsonObject>? check = null)
        {
            var serve = Serve(upstream, reply, mime, status, check);
            var send = client.PostAsync(proxyUrl + "/responses",
                new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"));
            await Task.WhenAll(serve, send);
            return await send;
        }
        var apiTest = new ApiTestService(new AppSettingsService(database));
        foreach (var (replace, nonStreaming) in new[] { (false, false), (true, false), (false, true), (true, true), (false, false) })
        {
            provider.ReplaceGeminiSystemPrompt = replace;
            provider.UseGeminiNonStreaming = nonStreaming;
            proxy.Start(provider);
            foreach (var (stream, reply, mime) in new[]
            {
                (false, Answer, "application/json"), (true, Answer, "application/json"),
                (true, "data: " + Answer.ReplaceLineEndings("") + "\n\n", "text/event-stream")
            })
            {
                using var response = await Exchange(CodexRequest(stream), reply, mime, check: (request, sent) =>
                {
                    var upstreamStream = stream && !nonStreaming;
                    Assert(request.Url!.AbsolutePath == "/gateway/v1beta/models/gemini-3-flash-preview:" +
                        (upstreamStream ? "streamGenerateContent" : "generateContent") &&
                        request.Url.Query == (upstreamStream ? "?alt=sse" : string.Empty) &&
                        request.Headers["Accept"] == (upstreamStream ? "text/event-stream" : "application/json"),
                        "Codex 必须按供应商选项切换上游端点和响应格式");
                    Assert(request.Headers["x-goog-api-key"] == provider.ApiKey && request.Headers["Authorization"] is null,
                        "Codex Gemini 不能发送 OpenAI 鉴权头");
                    Assert(sent["systemInstruction"]!["parts"]![0]!["text"]!.GetValue<string>().StartsWith(
                        replace ? "You are an interactive CLI coding agent." : "You are Codex,"), "代理未遵循独立替换开关");
                });
                var text = await response.Content.ReadAsStringAsync();
                var result = stream ? Events(text)[^1]["response"]! : Json(text);
                Assert(response.IsSuccessStatusCode && result["status"]!.GetValue<string>() == "completed" &&
                    result["output"]![0]!["content"]![0]!["text"]!.GetValue<string>() == "你好", "Codex HTTP Responses 转换失败");
            }
            if (nonStreaming)
                foreach (var status in new[] { 404, 405, 501, 429 })
                {
                    using var response = await Exchange(CodexRequest(true), """{"error":{"message":"generate failed"}}""", status: status);
                    Assert((int)response.StatusCode == status && (await response.Content.ReadAsStringAsync()).Contains("generate failed"),
                        "Codex 强制非流式请求失败必须直接透传，不能再次回退到相同端点");
                }
            var serve = Serve(upstream, Answer, check: (request, sent) =>
            {
                Assert(request.Url!.AbsolutePath.EndsWith("/gemini-2.5-flash:generateContent") &&
                    request.Headers["x-goog-api-key"] == provider.ApiKey, "Codex 连通测试没有使用 Gemini 原生协议");
                Assert(sent["systemInstruction"]!["parts"]![0]!["text"]!.GetValue<string>().StartsWith(
                    replace ? "You are an interactive CLI coding agent." : "You are Codex,"), "测试按钮没有使用相同替换规则");
            });
            var probe = apiTest.TestProviderAsync(provider);
            await Task.WhenAll(serve, probe);
            Assert(probe.Result.Success, "Codex Gemini 连通测试失败");
        }
        var discoveryServe = Serve(upstream, """{"models":[{"name":"models/gemini-2.5-flash"}]}""", check: (request, _) =>
            Assert(request.Url!.AbsolutePath == "/gateway/v1beta/models" && request.Headers["x-goog-api-key"] == provider.ApiKey,
                "Codex 模型发现未使用 Gemini 接口和鉴权"));
        var discovery = new ModelDiscoveryService(apiTest).GetModelsAsync(provider);
        await Task.WhenAll(discoveryServe, discovery);
        Assert(discovery.Result.Success && discovery.Result.Models.Single() == provider.TestModel, "Codex Gemini 模型列表失败");
        foreach (var unavailable in new[] { 404, 405, 501 })
        {
            async Task GenerateOnly()
            {
                await Serve(upstream, """{"error":{"message":"stream endpoint unavailable"}}""", status: unavailable,
                    check: (request, _) => Assert(request.Url!.AbsolutePath.EndsWith(":streamGenerateContent"), "应先尝试原生流式端点"));
                await Serve(upstream, Answer, check: (request, _) =>
                    Assert(request.Url!.AbsolutePath.EndsWith(":generateContent") && request.Url.Query.Length == 0,
                        "仅支持 generateContent 的供应商必须可用"));
            }
            var serve = GenerateOnly();
            var send = client.PostAsync(proxyUrl + "/responses", new StringContent(CodexRequest(true).ToJsonString(), Encoding.UTF8, "application/json"));
            await Task.WhenAll(serve, send);
            using var response = await send;
            var events = Events(await response.Content.ReadAsStringAsync());
            Assert(events[^1]["response"]!["output"]![0]!["content"]![0]!["text"]!.GetValue<string>() == "你好",
                "generateContent 回退响应必须转换为 Responses SSE");
        }

        // 模拟客户端逐轮读取、补丁、测试；每轮把实际代理返回的调用和结果送回，验证签名缓存链路。
        var conversation = CodexRequest(true);
        var expectedCalls = Json(CodexToolAnswer)["candidates"]![0]!["content"]!["parts"]!.AsArray()
            .Where(p => p?["functionCall"] is not null && p["functionCall"]!["name"]!.GetValue<string>() != "tool_search").ToArray();
        for (var turn = 0; turn <= expectedCalls.Length; turn++)
        {
            var reply = Json(Answer);
            if (turn < expectedCalls.Length)
                reply["candidates"]![0]!["content"]!["parts"] = new JsonArray(expectedCalls[turn]!.DeepClone());
            using var response = await Exchange(conversation, "data: " + reply.ToJsonString() + "\n\n", "text/event-stream",
                check: (_, sent) =>
                {
                    var parts = sent["contents"]!.AsArray().SelectMany(c => c!["parts"]!.AsArray()).ToArray();
                    var historyCalls = parts.Where(p => p?["functionCall"] is not null).ToArray();
                    Assert(historyCalls.Length == turn && historyCalls.Zip(expectedCalls.Take(turn))
                        .All(pair => JsonNode.DeepEquals(pair.First, pair.Second)), "HTTP 多轮工具历史签名或参数丢失");
                    Assert(parts.Count(p => p?["functionResponse"] is not null) == turn, "HTTP 多轮工具结果丢失");
                });
            var output = Events(await response.Content.ReadAsStringAsync())[^1]["response"]!["output"]!.AsArray();
            foreach (var item in output)
                conversation["input"]!.AsArray().Add(item!.DeepClone());
            if (turn < expectedCalls.Length)
            {
                var call = output.Single()!;
                conversation["input"]!.AsArray().Add(new JsonObject
                {
                    ["type"] = call["type"]!.GetValue<string>() == "custom_tool_call" ? "custom_tool_call_output" : "function_call_output",
                    ["call_id"] = call["call_id"]!.DeepClone(), ["output"] = new[] { "文件内容", "补丁已应用", "PASS" }[turn]
                });
            }
            else
                Assert(output[0]!["content"]![0]!["text"]!.GetValue<string>() == "你好", "多轮工具结束后缺少最终回答");
        }
        using (var response = await Exchange(CodexRequest(), """{"error":{"code":429,"message":"rate limited"}}""", status: 429))
            Assert((int)response.StatusCode == 429 && (await response.Content.ReadAsStringAsync()).Contains("rate limited"),
                "Codex Gemini 429 必须透传");
        foreach (var reply in new[]
        {
            "data: invalid-json\n\n",
            "data: {\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"partial\"}]}}]}\n\n",
            "data: " + CodexToolAnswer.ReplaceLineEndings("") + "\n\ndata: {\"error\":{\"message\":\"late-error\"}}\n\n"
        })
        {
            using var response = await Exchange(CodexRequest(true), reply, "text/event-stream");
            var events = Events(await response.Content.ReadAsStringAsync());
            Assert(events[^1]["type"]!.GetValue<string>() == "response.failed" &&
                !events.Any(e => e["type"]!.GetValue<string>() is "response.completed" or "response.function_call_arguments.done"
                    or "response.custom_tool_call_input.done"), "损坏、截断或尾部错误不能伪装完成或执行工具");
        }
        var invalid = CodexRequest();
        invalid["previous_response_id"] = "old";
        using (var response = await client.PostAsync(proxyUrl + "/responses", new StringContent(invalid.ToJsonString(), Encoding.UTF8, "application/json")))
            Assert(response.StatusCode == HttpStatusCode.BadRequest, "不支持的请求应在发送上游前返回 400");
        provider.UseGeminiNative = false;
        provider.UseChatCompletions = true;
        proxy.Start(provider);
        using var chat = await Exchange(CodexRequest(), """{"id":"c","choices":[{"message":{"role":"assistant","content":"chat"},"finish_reason":"stop"}]}""",
            check: (request, sent) => Assert(request.Url!.AbsolutePath == "/gateway/chat/completions" &&
                sent["messages"]![0]!["content"]!.GetValue<string>().StartsWith("You are Codex,"), "原 Codex Chat 适配回归"));
        Assert(Json(await chat.Content.ReadAsStringAsync())["output"]![0]!["content"]![0]!["text"]!.GetValue<string>() == "chat",
            "原 Codex Chat 响应转换回归");
    }
}
