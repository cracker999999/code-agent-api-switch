using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using static APISwitch.Services.ChatProxyTransport;

namespace APISwitch.Services;

internal sealed class GeminiToCodexStream : IChatProxyStreamState
{
    private readonly CodexToolContext _context;
    private readonly GeminiToolCallStore _store;
    private readonly string _scope;
    private readonly bool _allowParallelTools;
    private readonly List<JsonObject> _tools = new();
    private readonly StringBuilder _text = new();
    private readonly long _created = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    private string _responseId = $"resp_{Guid.NewGuid():N}";
    private string _model;
    private string _finish = "";
    private string _blocked = "";
    private JsonObject _usage = Usage(null);
    private bool _started;
    private bool _textStarted;
    private int _sequence;

    internal GeminiToCodexStream(string model, CodexToolContext context, GeminiToolCallStore store, string scope,
        bool allowParallelTools = true)
    {
        _model = model;
        _context = context;
        _store = store;
        _scope = scope;
        _allowParallelTools = allowParallelTools;
    }

    public bool IsCompleted { get; private set; }
    internal JsonObject? Response { get; private set; }

    public IEnumerable<string> Handle(JsonObject chunk)
    {
        if (IsCompleted)
            return [];
        var events = new List<string>();
        try
        {
            var (candidate, blocked, finish) = ClaudeGeminiTransform.ReadResponse(chunk);
            // 响应开始后固定 ID，避免尾帧元数据改变已经发出的 item_id。
            if (!_started && GetString(chunk, "responseId") is { Length: > 0 } id)
                _responseId = CodexChatTransform.ResponseId(id);
            if (GetString(chunk, "modelVersion") is { Length: > 0 } model)
                _model = model;
            if (chunk["usageMetadata"] is { } metadata)
                _usage = Usage(metadata.AsObject());
            if (blocked.Length > 0)
                _blocked = blocked;
            if (finish is not ("" or "FINISH_REASON_UNSPECIFIED"))
            {
                // 异常终态不能被后续 STOP 覆盖，未知终态也不能被当作成功执行工具。
                if (finish != "STOP" && ClaudeGeminiTransform.FinishReason(finish, false) == "end_turn")
                    return Fail($"Gemini 未正常完成：{finish}");
                if (_finish is "" or "STOP")
                    _finish = finish;
            }
            if (candidate is null && _blocked.Length == 0 && chunk["usageMetadata"] is null)
                return Fail("Gemini 响应缺少 candidates");

            EnsureStarted(events);
            foreach (var part in ClaudeGeminiTransform.ReadParts(candidate))
            {
                if (part["functionCall"] is not null)
                {
                    var (name, args) = ClaudeGeminiTransform.ReadToolCall(part);
                    var spec = _context.Lookup(name)
                        ?? throw new InvalidOperationException($"Gemini 返回了未声明的工具：{name}");
                    if (spec.Kind == CodexToolContext.ToolKind.Custom &&
                        (args["input"] is not JsonValue input || !input.TryGetValue<string>(out _)))
                        throw new InvalidOperationException("Gemini 自定义工具参数缺少字符串 input");
                    var copy = part.DeepClone().AsObject();
                    copy["functionCall"]!["args"] ??= args.DeepClone();
                    var callId = GetString(copy["functionCall"]!.AsObject(), "id");
                    var previous = callId.Length == 0 ? null : _tools.FirstOrDefault(p =>
                        GetString(p["functionCall"]!.AsObject(), "id") == callId);
                    if (previous is null)
                        _tools.Add(copy);
                    else
                    {
                        // 累计参数快照覆盖旧值，但不丢弃早先返回的 thoughtSignature。
                        foreach (var field in copy)
                            if (field.Value is not null)
                                previous[field.Key] = field.Value.DeepClone();
                    }
                }
                else if (part["text"] is JsonValue value && value.TryGetValue<string>(out var text))
                    AddText(events, text);
                else
                    throw new InvalidOperationException("Gemini 响应包含不支持的内容块");
            }
            return events;
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException)
        {
            events.AddRange(Fail(ex.Message));
            return events;
        }
    }

    public IEnumerable<string> Complete()
    {
        if (IsCompleted)
            return [];
        if (_blocked.Length == 0 && _finish.Length == 0)
            return Fail("Gemini 流提前结束，未收到 finishReason");
        var events = new List<string>();
        var sequence = _sequence;
        try
        {
            var stop = _blocked.Length > 0 ? "refusal" : ClaudeGeminiTransform.FinishReason(_finish, _tools.Count > 0);
            // Gemini 没有禁止并行调用的请求参数，校验返回数量以遵守客户端约束。
            if (!_allowParallelTools && _tools.Count > 1 && stop is "end_turn" or "tool_use")
                return Fail("Gemini 返回了多个工具调用，但请求的 parallel_tool_calls 为 false");
            EnsureStarted(events);
            var output = new JsonArray();
            if (_textStarted)
            {
                var message = Message(_responseId + "_msg", "output_text", _text.ToString());
                if (stop == "max_tokens")
                    message["status"] = "incomplete";
                events.Add(Event("response.output_text.done", ContentFields(message, 0, "text", _text.ToString())));
                FinishMessage(events, output, message);
            }
            if (stop == "refusal")
            {
                var reason = _blocked.Length > 0 ? _blocked : _finish;
                var message = Message(_responseId + "_refusal", "refusal", $"Gemini 拒绝请求：{reason}");
                StartMessage(events, message, output.Count);
                events.Add(Event("response.refusal.delta",
                    ContentFields(message, output.Count, "delta", message["content"]![0]!["refusal"]!.DeepClone())));
                events.Add(Event("response.refusal.done",
                    ContentFields(message, output.Count, "refusal", message["content"]![0]!["refusal"]!.DeepClone())));
                FinishMessage(events, output, message);
            }
            // 仅正常结束才发布工具，截断或拒绝时绝不把未完成参数交给客户端执行。
            if (stop is "end_turn" or "tool_use")
            {
                foreach (var part in _tools)
                {
                    var callId = _store.Add(_scope, part);
                    var call = new JsonObject
                    {
                        ["id"] = callId,
                        ["function"] = new JsonObject
                        {
                            ["name"] = part["functionCall"]!["name"]!.DeepClone(),
                            ["arguments"] = part["functionCall"]!["args"]!.ToJsonString()
                        }
                    };
                    var item = CodexChatTransform.ToolCallToResponse(call, output.Count, null, _context)!;
                    item["id"] ??= $"tsc_{callId}";
                    var custom = GetString(item, "type") == "custom_tool_call";
                    var field = custom ? "input" : "arguments";
                    var value = custom ? item["input"]!.GetValue<string>() : part["functionCall"]!["args"]!.ToJsonString();
                    var start = item.DeepClone().AsObject();
                    start["status"] = "in_progress";
                    start[field] = GetString(item, "type") == "tool_search_call" ? new JsonObject() : JsonValue.Create("");
                    events.Add(Event("response.output_item.added", new JsonObject { ["output_index"] = output.Count, ["item"] = start }));
                    var prefix = custom ? "response.custom_tool_call_input" : "response.function_call_arguments";
                    events.Add(Event(prefix + ".delta", new JsonObject
                    {
                        ["item_id"] = item["id"]!.DeepClone(), ["output_index"] = output.Count, ["delta"] = value
                    }));
                    events.Add(Event(prefix + ".done", new JsonObject
                    {
                        ["item_id"] = item["id"]!.DeepClone(), ["output_index"] = output.Count, [field] = value
                    }));
                    events.Add(Event("response.output_item.done", new JsonObject
                    {
                        ["output_index"] = output.Count, ["item"] = item.DeepClone()
                    }));
                    output.Add(item);
                }
            }
            Response = BaseResponse(stop == "max_tokens" ? "incomplete" : "completed", output);
            if (stop == "max_tokens")
                Response["incomplete_details"] = new JsonObject { ["reason"] = "max_output_tokens" };
            events.Add(Event(stop == "max_tokens" ? "response.incomplete" : "response.completed",
                new JsonObject { ["response"] = Response.DeepClone() }));
            IsCompleted = true;
            return events;
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException)
        {
            // 整批工具必须一起转换成功，失败时撤销尚未发出的事件序号和工具事件。
            _sequence = sequence;
            return Fail(ex.Message);
        }
    }

    public IEnumerable<string> Fail(string message)
    {
        if (IsCompleted)
            return [];
        Response = BaseResponse("failed", new JsonArray());
        Response["error"] = new JsonObject { ["code"] = "upstream_error", ["message"] = message };
        IsCompleted = true;
        return [Event("response.failed", new JsonObject { ["response"] = Response.DeepClone() })];
    }

    internal JsonObject FromJson(JsonObject body)
    {
        Handle(body);
        Complete();
        if (Response!["error"] is JsonObject error)
            throw new InvalidOperationException(GetString(error, "message"));
        return Response;
    }

    private void EnsureStarted(List<string> events)
    {
        if (_started)
            return;
        _started = true;
        events.Add(Event("response.created", new JsonObject { ["response"] = BaseResponse("in_progress", new JsonArray()) }));
        events.Add(Event("response.in_progress", new JsonObject { ["response"] = BaseResponse("in_progress", new JsonArray()) }));
    }

    private void AddText(List<string> events, string text)
    {
        if (text.Length == 0)
            return;
        var message = Message(_responseId + "_msg", "output_text", "");
        if (!_textStarted)
        {
            _textStarted = true;
            StartMessage(events, message, 0);
        }
        _text.Append(text);
        events.Add(Event("response.output_text.delta", ContentFields(message, 0, "delta", text)));
    }

    private void StartMessage(List<string> events, JsonObject message, int index)
    {
        var start = message.DeepClone().AsObject();
        start["status"] = "in_progress";
        start["content"] = new JsonArray();
        events.Add(Event("response.output_item.added", new JsonObject { ["output_index"] = index, ["item"] = start }));
        var part = message["content"]![0]!.DeepClone().AsObject();
        part[GetString(part, "type") == "refusal" ? "refusal" : "text"] = "";
        events.Add(Event("response.content_part.added", ContentFields(message, index, "part", part)));
    }

    private void FinishMessage(List<string> events, JsonArray output, JsonObject message)
    {
        events.Add(Event("response.content_part.done", ContentFields(message, output.Count, "part", message["content"]![0]!.DeepClone())));
        events.Add(Event("response.output_item.done", new JsonObject { ["output_index"] = output.Count, ["item"] = message.DeepClone() }));
        output.Add(message);
    }

    private static JsonObject Message(string id, string type, string text)
    {
        var part = new JsonObject { ["type"] = type, [type == "refusal" ? "refusal" : "text"] = text };
        if (type == "output_text")
            part["annotations"] = new JsonArray();
        return new JsonObject
        {
            ["id"] = id, ["type"] = "message", ["status"] = "completed",
            ["role"] = "assistant", ["content"] = new JsonArray(part)
        };
    }

    private static JsonObject ContentFields(JsonObject message, int index, string field, JsonNode value) => new()
    {
        ["item_id"] = message["id"]!.DeepClone(), ["output_index"] = index, ["content_index"] = 0, [field] = value
    };

    private JsonObject BaseResponse(string status, JsonArray output) => new()
    {
        ["id"] = _responseId, ["object"] = "response", ["created_at"] = _created,
        ["model"] = _model, ["status"] = status, ["output"] = output, ["usage"] = _usage.DeepClone()
    };

    private static JsonObject Usage(JsonObject? metadata)
    {
        var input = metadata?["promptTokenCount"]?.GetValue<long>() ?? 0;
        var reasoning = metadata?["thoughtsTokenCount"]?.GetValue<long>() ?? 0;
        var output = metadata?["totalTokenCount"] is { } total ? total.GetValue<long>() - input
            : (metadata?["candidatesTokenCount"]?.GetValue<long>() ?? 0) + reasoning;
        // Responses 的 input_tokens 包含缓存，output_tokens 包含思考，均与明细并列而非扣除。
        return new JsonObject
        {
            ["input_tokens"] = input, ["output_tokens"] = Math.Max(0, output), ["total_tokens"] = input + Math.Max(0, output),
            ["input_tokens_details"] = new JsonObject { ["cached_tokens"] = metadata?["cachedContentTokenCount"]?.GetValue<long>() ?? 0 },
            ["output_tokens_details"] = new JsonObject { ["reasoning_tokens"] = reasoning }
        };
    }

    private string Event(string type, JsonObject fields)
    {
        fields["type"] = type;
        fields["sequence_number"] = _sequence++;
        return $"event: {type}\ndata: {fields.ToJsonString()}\n\n";
    }
}
