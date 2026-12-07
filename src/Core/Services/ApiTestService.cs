using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using APISwitch.Extensions;
using APISwitch.Models;

namespace APISwitch.Services;

public class ApiTestService
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static readonly string FallbackGrokAgentId = Guid.NewGuid().ToString();

    private static ApiTestResult Fail(string message) => new()
    {
        Success = false,
        Message = message
    };

    private readonly AppSettingsService _settingsService;

    public ApiTestService(AppSettingsService settingsService)
    {
        _settingsService = settingsService;
    }

    public async Task<ApiTestResult> TestProviderAsync(Provider provider)
    {
        if (provider is null)
        {
            return Fail("供应商信息为空");
        }

        if (string.IsNullOrWhiteSpace(provider.BaseUrl) || string.IsNullOrWhiteSpace(provider.ApiKey))
        {
            return Fail("BaseUrl 或 ApiKey 为空");
        }

        return provider.ToolType switch
        {
            0 => await TestCodexAsync(provider),
            1 => await TestClaudeAsync(provider),
            2 => await TestGrokAsync(provider),
            _ => Fail("未知的工具类型")
        };
    }

    internal void AddRequestHeaders(HttpRequestMessage request, Provider provider, bool? useGeminiNative = null)
    {
        if (useGeminiNative ?? (provider.ToolType is 0 or 1 && provider.UseGeminiNative))
        {
            GeminiNativeApi.AddHeaders(request, provider);
            return;
        }
        var settings = _settingsService.Load();
        var sessionId = Guid.NewGuid().ToString();

        switch (provider.ToolType)
        {
            case 0:
                AddCodexRequestHeaders(request, provider, settings, sessionId, Guid.NewGuid().ToString());
                break;
            case 1:
                AddClaudeRequestHeaders(request, provider, settings, sessionId);
                break;
            case 2:
                AddGrokRequestHeaders(request, provider, settings, sessionId, Guid.NewGuid().ToString());
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(provider.ToolType), "未知的工具类型");
        }
    }

    private async Task<ApiTestResult> TestCodexAsync(Provider provider)
    {
        var settings = _settingsService.Load();
        var model = provider.GetEffectiveTestModel(settings);

        // 每次请求生成新的会话标识,避免硬编码值被服务端识别为"重放/伪造"
        var sessionId = Guid.NewGuid().ToString();
        var turnId = Guid.NewGuid().ToString();
        var body = BuildCodexRequestBody(model, sessionId, settings.CodexPromptText);

        if (provider.UseGeminiNative)
        {
            try
            {
                var (transformed, _) = CodexGeminiTransform.ToGenerateContent(JsonNode.Parse(body)!.AsObject(),
                    replaceSystemPrompt: provider.ReplaceGeminiSystemPrompt);
                // 连通测试直接使用 generateContent，兼容没有流式端点的供应商。
                using var geminiRequest = GeminiNativeApi.CreateRequest(provider, transformed with { Stream = false });
                return await SendAndReadFirstChunkAsync(geminiRequest, allowJsonResponse: true, waitForGeminiTerminalEvent: true);
            }
            catch (InvalidOperationException ex)
            {
                // 请求构造失败也返回测试结果，与 Claude Gemini 测试保持一致。
                return Fail(ex.Message);
            }
        }

        if (provider.UseChatCompletions)
        {
            var transformed = CodexChatTransform.ToChatCompletions(JsonNode.Parse(body)!.AsObject());
            var chatUrl = $"{provider.BaseUrl.TrimEnd('/')}/chat/completions";
            using var chatRequest = new HttpRequestMessage(HttpMethod.Post, chatUrl)
            {
                Content = new StringContent(transformed.Body.ToJsonString(), Encoding.UTF8, "application/json")
            };

            AddCodexRequestHeaders(chatRequest, provider, settings, sessionId, turnId);
            return await SendAndReadFirstChunkAsync(chatRequest, allowJsonResponse: true);
        }

        var url = $"{provider.BaseUrl.TrimEnd('/')}{settings.CodexEndpointPath}";

        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };

        AddCodexRequestHeaders(request, provider, settings, sessionId, turnId);

        return await SendAndReadFirstChunkAsync(request);
    }

    private async Task<ApiTestResult> TestClaudeAsync(Provider provider)
    {
        var settings = _settingsService.Load();
        var model = provider.GetEffectiveTestModel(settings);
        var sessionId = Guid.NewGuid().ToString();
        var body = BuildClaudeRequestBody(model, sessionId, settings.ClaudePromptText);

        if (provider.UseGeminiNative)
        {
            try
            {
                var transformed = ClaudeGeminiTransform.ToGenerateContent(JsonNode.Parse(body)!.AsObject(),
                    replaceSystemPrompt: provider.ReplaceGeminiSystemPrompt);
                // 连通测试直接使用 generateContent，兼容没有流式端点的供应商。
                using var geminiRequest = GeminiNativeApi.CreateRequest(provider, transformed with { Stream = false });
                return await SendAndReadFirstChunkAsync(geminiRequest, allowJsonResponse: true, waitForGeminiTerminalEvent: true);
            }
            catch (InvalidOperationException ex)
            {
                // 模型和地址校验先于发送，失败也要返回测试结果，避免 UI 收到未处理异常。
                return Fail(ex.Message);
            }
        }

        if (provider.UseChatCompletions)
        {
            var transformed = ClaudeChatTransform.ToChatCompletions(JsonNode.Parse(body)!.AsObject());
            var chatUrl = $"{provider.BaseUrl.TrimEnd('/')}/chat/completions";
            using var chatRequest = new HttpRequestMessage(HttpMethod.Post, chatUrl)
            {
                Content = new StringContent(transformed.Body.ToJsonString(), Encoding.UTF8, "application/json")
            };

            AddClaudeRequestHeaders(chatRequest, provider, settings, sessionId);
            return await SendAndReadFirstChunkAsync(chatRequest, allowJsonResponse: true);
        }

        // 真实 Claude Code 调用的是 /v1/messages?beta=true,部分中转站会校验该查询参数
        var url = $"{provider.BaseUrl.TrimEnd('/')}{settings.ClaudeEndpointPath}";
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };

        AddClaudeRequestHeaders(request, provider, settings, sessionId);

        return await SendAndReadFirstChunkAsync(request);
    }

    private async Task<ApiTestResult> TestGrokAsync(Provider provider)
    {
        var settings = _settingsService.Load();
        var url = $"{provider.BaseUrl.TrimEnd('/')}{settings.GrokEndpointPath}";
        var model = provider.GetEffectiveTestModel(settings);
        // 与真实 grok-shell 一致: conv/session 使用同一 UUID,req 每次生成,agent 使用本机持久 ID
        var sessionId = Guid.NewGuid().ToString();
        var reqId = Guid.NewGuid().ToString();
        var body = BuildGrokRequestBody(model, settings.GrokPromptText);

        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };

        AddGrokRequestHeaders(request, provider, settings, sessionId, reqId);

        // Grok Responses 流必须读到终态。只读取头部后主动断开会让中转站将请求记为 client_gone。
        return await SendAndReadFirstChunkAsync(request, waitForTerminalEvent: true);
    }

    private static void AddCodexRequestHeaders(
        HttpRequestMessage request,
        Provider provider,
        AppSettings settings,
        string sessionId,
        string turnId)
    {
        var turnMetadata = $@"{{""session_id"":""{sessionId}"",""turn_id"":""{turnId}"",""sandbox"":""none""}}";
        request.Headers.TryAddWithoutValidation("x-codex-turn-metadata", turnMetadata);
        request.Headers.TryAddWithoutValidation("x-codex-window-id", $"{sessionId}:0");
        request.Headers.TryAddWithoutValidation("x-client-request-id", sessionId);
        // 使用官方会话头名称，避免触发供应商的客户端校验。
        request.Headers.TryAddWithoutValidation("session-id", sessionId);
        request.Headers.TryAddWithoutValidation("authorization", $"Bearer {provider.ApiKey}");
        request.Headers.TryAddWithoutValidation("accept", "text/event-stream");
        request.Headers.TryAddWithoutValidation("user-agent", $"codex-tui/{settings.CodexVersion} (Windows 10.0.19045; x86_64) WindowsTerminal (codex-tui; {settings.CodexVersion})");
        request.Headers.TryAddWithoutValidation("originator", "codex-tui");
    }

    private static void AddClaudeRequestHeaders(
        HttpRequestMessage request,
        Provider provider,
        AppSettings settings,
        string sessionId)
    {
        request.Headers.TryAddWithoutValidation("authorization", $"Bearer {provider.ApiKey}");
        request.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");
        // 与真实 Claude Code 2.1.145 完全一致的 beta 列表(顺序也保持一致)
        request.Headers.TryAddWithoutValidation("anthropic-beta", "claude-code-20250219,interleaved-thinking-2025-05-14,context-1m-2025-08-07,effort-2025-11-24");
        request.Headers.TryAddWithoutValidation("anthropic-dangerous-direct-browser-access", "true");
        request.Headers.TryAddWithoutValidation("accept", "application/json");
        request.Headers.TryAddWithoutValidation("user-agent", $"claude-cli/{settings.ClaudeVersion} (external, cli)");
        request.Headers.TryAddWithoutValidation("x-app", "cli");
        request.Headers.TryAddWithoutValidation("x-claude-code-session-id", sessionId);
        // Stainless SDK 系列指纹 header(Claude Code 走官方 @anthropic-ai/sdk 时自动注入)
        request.Headers.TryAddWithoutValidation("x-stainless-lang", "js");
        request.Headers.TryAddWithoutValidation("x-stainless-package-version", "0.94.0");
        request.Headers.TryAddWithoutValidation("x-stainless-os", "Windows");
        request.Headers.TryAddWithoutValidation("x-stainless-arch", "x64");
        request.Headers.TryAddWithoutValidation("x-stainless-runtime", "node");
        request.Headers.TryAddWithoutValidation("x-stainless-runtime-version", "v24.3.0");
        request.Headers.TryAddWithoutValidation("x-stainless-retry-count", "0");
        request.Headers.TryAddWithoutValidation("x-stainless-timeout", "60");
    }

    private static void AddGrokRequestHeaders(
        HttpRequestMessage request,
        Provider provider,
        AppSettings settings,
        string sessionId,
        string reqId)
    {
        var model = provider.GetEffectiveTestModel(settings);

        // 请求头对齐 grok-shell/0.2.111 真实抓包
        request.Headers.TryAddWithoutValidation("authorization", $"Bearer {provider.ApiKey}");
        request.Headers.TryAddWithoutValidation("accept", "text/event-stream");
        request.Headers.TryAddWithoutValidation("user-agent", $"grok-shell/{settings.GrokVersion} (windows; x86_64)");
        request.Headers.TryAddWithoutValidation("x-xai-token-auth", "xai-grok-cli");
        request.Headers.TryAddWithoutValidation("x-authenticateresponse", "authenticate-response");
        request.Headers.TryAddWithoutValidation("x-grok-client-mode", "headless");
        request.Headers.TryAddWithoutValidation("x-grok-client-version", settings.GrokVersion);
        request.Headers.TryAddWithoutValidation("x-grok-client-identifier", "grok-shell");
        request.Headers.TryAddWithoutValidation("x-grok-conv-id", sessionId);
        request.Headers.TryAddWithoutValidation("x-grok-req-id", reqId);
        request.Headers.TryAddWithoutValidation("x-grok-model-override", model);
        request.Headers.TryAddWithoutValidation("x-grok-session-id", sessionId);
        request.Headers.TryAddWithoutValidation("x-grok-agent-id", GetGrokAgentId());
        request.Headers.TryAddWithoutValidation("x-grok-turn-idx", "1");
    }

    private static string GetGrokAgentId()
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var agentIdPath = Path.Combine(userProfile, ".grok", "agent_id");
        if (!File.Exists(agentIdPath))
        {
            return FallbackGrokAgentId;
        }

        var value = File.ReadAllText(agentIdPath, Encoding.UTF8).Trim();
        return Guid.TryParse(value, out var agentId)
            ? agentId.ToString()
            : FallbackGrokAgentId;
    }

    private static async Task<ApiTestResult> SendAndReadFirstChunkAsync(
        HttpRequestMessage request,
        bool waitForTerminalEvent = false,
        bool allowJsonResponse = false,
        bool waitForGeminiTerminalEvent = false)
    {
        using var client = new HttpClient
        {
            Timeout = Timeout
        };
        // ResponseHeadersRead 返回后 HttpClient.Timeout 不再约束流读取,Grok 需要额外限制完整测试时长。
        using var streamTimeout = waitForTerminalEvent || waitForGeminiTerminalEvent
            ? new CancellationTokenSource(Timeout)
            : null;
        var cancellationToken = streamTimeout?.Token ?? CancellationToken.None;

        var stopwatch = Stopwatch.StartNew();

        try
        {
            using var response = await client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                var errorContent = await response.Content.ReadAsStringAsync(cancellationToken);
                var errorMessage = string.IsNullOrWhiteSpace(errorContent)
                    ? response.ReasonPhrase ?? "请求失败"
                    : errorContent;

                return Fail($"HTTP {(int)response.StatusCode}: {errorMessage}");
            }

            // 成功的流式响应应当是 text/event-stream;有的中转站会返回 200 + application/json
            // 但 body 实际是错误对象(例如 {"error":{"message":"Unsafe upstream URL"}}),
            // 此时不能算成功,需要解析 JSON 把错误信息透出来。
            var contentType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
            if (!contentType.Contains("event-stream", StringComparison.OrdinalIgnoreCase))
            {
                var jsonBody = await response.Content.ReadAsStringAsync(cancellationToken);
                var extracted = TryExtractErrorMessage(jsonBody);

                if (allowJsonResponse && extracted is null)
                {
                    try
                    {
                        if (JsonNode.Parse(jsonBody) is { } node)
                        {
                            if (waitForGeminiTerminalEvent)
                                ValidateGeminiChunk(node.AsObject(), requireComplete: true);
                            stopwatch.Stop();
                            return new ApiTestResult
                            {
                                Success = true,
                                Message = string.Empty,
                                ResponseTimeMs = stopwatch.ElapsedMilliseconds
                            };
                        }
                    }
                    catch (JsonException)
                    {
                        // fall through to the normal invalid-response error
                    }
                }

                return Fail(extracted ?? (string.IsNullOrWhiteSpace(jsonBody) ? "未收到有效流式数据" : jsonBody));
            }

            using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            return waitForGeminiTerminalEvent
                ? await InspectGeminiSseAsync(stream, stopwatch, cancellationToken)
                : await InspectSseAsync(stream, stopwatch, waitForTerminalEvent, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return Fail("请求超时（60 秒）");
        }
        catch (HttpRequestException ex)
        {
            return Fail($"连接失败：{ex.Message}");
        }
        catch (Exception ex)
        {
            return Fail(ex.Message);
        }
    }

    private static async Task<ApiTestResult> InspectGeminiSseAsync(
        Stream stream, Stopwatch stopwatch, CancellationToken cancellationToken)
    {
        var terminalEventReceived = false;
        long? firstPayloadResponseTimeMs = null;
        // 与代理复用完整 SSE 帧：损坏或空数据帧必须失败，多行 JSON 仍可正常解析。
        await foreach (var payload in ChatProxyTransport.ReadSsePayloadsAsync(stream, cancellationToken))
        {
            if (payload == "[DONE]")
                break;
            var node = ChatProxyTransport.ParseJsonObject(payload);
            if (node is null)
                return Fail("上游 SSE 数据不是有效 JSON 对象");
            firstPayloadResponseTimeMs ??= stopwatch.ElapsedMilliseconds;

            // 收到终态后仍逐帧校验，避免漏掉尾部错误或损坏数据。
            terminalEventReceived |= ValidateGeminiChunk(node);
        }

        if (!terminalEventReceived)
            return Fail("Gemini 流提前结束，未收到 finishReason");
        stopwatch.Stop();
        return new ApiTestResult
        {
            Success = true,
            Message = string.Empty,
            ResponseTimeMs = firstPayloadResponseTimeMs
        };
    }

    private static bool ValidateGeminiChunk(JsonObject node, bool requireComplete = false)
    {
        var errorMessage = TryExtractSseErrorMessage(node);
        if (errorMessage is not null)
            throw new InvalidOperationException(errorMessage);
        var (candidate, blocked, finish) = ClaudeGeminiTransform.ReadResponse(node, requireComplete);
        if (blocked.Length > 0)
            throw new InvalidOperationException($"Gemini 拒绝请求：{blocked}");
        var terminal = finish.Length > 0 && finish != "FINISH_REASON_UNSPECIFIED";
        if (requireComplete)
        {
            // 完整 JSON 保留原有内容和用量校验，但不生成 Claude 消息或缓存工具调用。
            foreach (var part in ClaudeGeminiTransform.ReadParts(candidate))
            {
                if (part["functionCall"] is not null)
                    ClaudeGeminiTransform.ReadToolCall(part);
            }
            ClaudeGeminiTransform.Usage(node["usageMetadata"] as JsonObject);
        }
        if (terminal && ClaudeGeminiTransform.FinishReason(finish, false) == "refusal")
            throw new InvalidOperationException($"Gemini 拒绝请求：{finish}");
        return terminal;
    }

    // Codex/Claude 读取 SSE 流头部若干行,Grok 则持续读取到 Responses API 终态。
    // 有的中转站会返回 200 + text/event-stream,但实际内容是:
    //   {"id":"chatcmpl-dummy",...,"choices":[{"delta":{"content":""}}]}  ← 占位空 chunk
    //   {"type":"error","error":{...},"status_code":429,...}              ← 真正的错误
    // 仅凭"读到第一个字节"判成功会被这种伪流欺骗,因此需要解析前 N 行 JSON,
    // 命中 error 才能返回失败。
    private static async Task<ApiTestResult> InspectSseAsync(
        Stream stream,
        Stopwatch stopwatch,
        bool waitForTerminalEvent,
        CancellationToken cancellationToken)
    {
        const int MaxBytes = 16 * 1024;
        const int MaxLines = 50;

        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);

        var totalBytes = 0;
        var linesRead = 0;
        var hasAnyPayload = false;
        var terminalEventReceived = false;
        long? firstPayloadResponseTimeMs = null;

        while (waitForTerminalEvent || (linesRead < MaxLines && totalBytes < MaxBytes))
        {
            var line = await reader.ReadLineAsync(cancellationToken);
            if (line is null)
            {
                // 流提前结束
                break;
            }

            linesRead++;
            totalBytes += line.Length + 1;

            var trimmed = line.Trim();
            if (trimmed.Length == 0) continue;
            // SSE 注释行
            if (trimmed.StartsWith(':')) continue;
            // event: / id: / retry: 这些字段行不携带 JSON 负载
            if (trimmed.StartsWith("event:", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("id:", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("retry:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // 兼容标准 SSE 的 "data: {...}" 和裸 JSON 行两种情况
            var payload = trimmed.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                ? trimmed.Substring(5).TrimStart()
                : trimmed;

            if (payload.Length == 0) continue;
            if (payload == "[DONE]")
            {
                if (waitForTerminalEvent)
                {
                    terminalEventReceived = hasAnyPayload;
                    break;
                }

                continue;
            }
            if (payload[0] != '{' && payload[0] != '[') continue;

            JsonNode? node;
            try
            {
                node = JsonNode.Parse(payload);
            }
            catch (JsonException)
            {
                continue;
            }
            if (node is null) continue;

            hasAnyPayload = true;
            firstPayloadResponseTimeMs ??= stopwatch.ElapsedMilliseconds;

            var errorMessage = TryExtractSseErrorMessage(node);
            if (errorMessage is not null)
            {
                return Fail(errorMessage);
            }

            if (waitForTerminalEvent)
            {
                var eventType = node["type"]?.GetValue<string>();
                if (string.Equals(eventType, "response.completed", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(eventType, "response.incomplete", StringComparison.OrdinalIgnoreCase))
                {
                    terminalEventReceived = true;
                    // 终态后继续读到 [DONE] 或 EOF,确保服务端正常结束响应,避免主动断流。
                    continue;
                }
            }
        }

        if (waitForTerminalEvent && hasAnyPayload && !terminalEventReceived)
        {
            return Fail("Grok 流提前结束，未收到 response.completed 或 response.incomplete");
        }

        if (hasAnyPayload)
        {
            stopwatch.Stop();
            return new ApiTestResult
            {
                Success = true,
                Message = string.Empty,
                ResponseTimeMs = waitForTerminalEvent
                    ? firstPayloadResponseTimeMs
                    : stopwatch.ElapsedMilliseconds
            };
        }

        return Fail("未收到有效流式数据");
    }

    // 识别 SSE 中的错误事件。命中规则:
    // 1) 顶层 type == "error" 或 "response.failed"
    // 2) 顶层或 response 内存在 error 对象,且含 message / type 字段
    // 3) 顶层存在 status_code 且为非 2xx
    private static string? TryExtractSseErrorMessage(JsonNode node)
    {
        var typeValue = node["type"]?.GetValue<string>();
        var isErrorType = string.Equals(typeValue, "error", StringComparison.OrdinalIgnoreCase);
        var isFailedResponse = string.Equals(typeValue, "response.failed", StringComparison.OrdinalIgnoreCase);

        var errorNode = node["error"] ?? node["response"]?["error"];
        var hasErrorObject = errorNode is JsonObject;

        int? statusCode = null;
        var statusNode = node["status_code"];
        if (statusNode is not null)
        {
            try { statusCode = statusNode.GetValue<int>(); }
            catch { /* 容错:status_code 可能是字符串或缺失 */ }
        }
        var hasBadStatus = statusCode.HasValue && (statusCode.Value < 200 || statusCode.Value >= 300);

        if (!isErrorType && !isFailedResponse && !hasErrorObject && !hasBadStatus) return null;

        // 优先取 error.message
        var message = errorNode?["message"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(message))
        {
            message = node["message"]?.GetValue<string>();
        }

        var errorSubType = errorNode?["type"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(message) && !string.IsNullOrWhiteSpace(errorSubType))
        {
            message = errorSubType;
        }

        if (string.IsNullOrWhiteSpace(message))
        {
            // 兜底返回原始 JSON 片段,避免吞掉服务端信息
            message = node.ToJsonString();
        }

        if (statusCode.HasValue)
        {
            message = $"HTTP {statusCode.Value}: {message}";
        }
        else if (!string.IsNullOrWhiteSpace(errorSubType) &&
                 message!.IndexOf(errorSubType, StringComparison.OrdinalIgnoreCase) < 0)
        {
            message = $"{errorSubType}: {message}";
        }

        return message;
    }

    private static string BuildCodexRequestBody(string model, string sessionId, string promptText)
    {
        // 模拟真实 codex 请求体的关键顶层字段。中转站常以"是否包含 instructions / tools / reasoning 等
        // codex 特有字段"作为指纹判定客户端,缺一就被拒。这里给出最小够用的形态:
        // - instructions / tools / input 内容尽量短,够通过校验即可
        // - 其余顶层字段(reasoning/text/include/store/tool_choice/parallel_tool_calls)都补齐
        var payload = new JsonObject
        {
            ["model"] = model,
            ["instructions"] = "You are Codex, a coding agent based on GPT-5.",
            ["input"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "message",
                    ["role"] = "user",
                    ["content"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["type"] = "input_text",
                            ["text"] = promptText
                        }
                    }
                }
            },
            ["tools"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "function",
                    ["name"] = "shell_command",
                    ["description"] = "Execute a shell command.",
                    ["strict"] = false,
                    ["parameters"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["command"] = new JsonObject
                            {
                                ["type"] = "array",
                                ["items"] = new JsonObject { ["type"] = "string" }
                            }
                        },
                        ["required"] = new JsonArray { "command" },
                        ["additionalProperties"] = false
                    }
                }
            },
            ["tool_choice"] = "auto",
            ["parallel_tool_calls"] = true,
            ["reasoning"] = new JsonObject { ["effort"] = "xhigh" },
            ["store"] = false,
            ["stream"] = true,
            ["include"] = new JsonArray { "reasoning.encrypted_content" },
            ["prompt_cache_key"] = sessionId,
            ["text"] = new JsonObject { ["verbosity"] = "low" },
            ["client_metadata"] = new JsonObject
            {
                ["x-codex-installation-id"] = "017b29c7-8457-4137-803e-bc6df3830f11"
            }
        };

        return payload.ToJsonString();
    }

    private static string BuildClaudeRequestBody(string model, string sessionId, string promptText)
    {
        // 中转站普遍以 system[0].text 中是否含 Claude Code 客户端特征字符串作为指纹判定。
        // 以下精确字符串与真实 Claude Code 2.1.145 发出的内容一致,改动会触发"only allows Claude Code clients"。
        const string ClaudeCodeIdentitySystem = "You are a Claude agent, built on Anthropic's Claude Agent SDK.";
        // metadata.user_id 是 Claude Code 的设备/会话标识,值是 JSON 字符串而非裸 ID
        var userIdJson = new JsonObject
        {
            ["device_id"] = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"),
            ["account_uuid"] = string.Empty,
            ["session_id"] = sessionId
        }.ToJsonString();

        var payload = new JsonObject
        {
            ["model"] = model,
            ["max_tokens"] = 1000,
            ["stream"] = true,
            ["system"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = ClaudeCodeIdentitySystem,
                    ["cache_control"] = new JsonObject { ["type"] = "ephemeral" }
                }
            },
            ["messages"] = new JsonArray
            {
                new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["type"] = "text",
                            ["text"] = promptText
                        }
                    }
                }
            },
            ["metadata"] = new JsonObject
            {
                ["user_id"] = userIdJson
            }
        };

        return payload.ToJsonString();
    }

    private static string BuildGrokRequestBody(string model, string promptText)
    {
        // 对齐真实 grok-shell 主对话 POST /v1/responses 请求体
        // 不含 metadata(中转站会 400)、不含 tools(连通性测试不需要)
        var payload = new JsonObject
        {
            ["model"] = model,
            ["stream"] = true,
            ["store"] = false,
            ["include"] = new JsonArray { "reasoning.encrypted_content" },
            ["reasoning"] = new JsonObject
            {
                ["effort"] = "high",
                ["summary"] = "concise"
            },
            ["input"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "message",
                    ["role"] = "user",
                    ["content"] = promptText
                }
            }
        };

        return payload.ToJsonString();
    }

    // 从中转站常见的错误 JSON 中提取人类可读的 message。
    // 兼容 {"error":{"message":"..."}} 和 {"message":"..."} 两种结构。
    private static string? TryExtractErrorMessage(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var node = JsonNode.Parse(json);
            if (node is null) return null;

            var errorMessage = node["error"]?["message"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(errorMessage)) return errorMessage;

            var topMessage = node["message"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(topMessage)) return topMessage;
        }
        catch (JsonException)
        {
            // 不是合法 JSON,交给上层用原文兜底
        }
        return null;
    }
}
