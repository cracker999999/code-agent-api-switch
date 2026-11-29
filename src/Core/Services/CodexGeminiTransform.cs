using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static APISwitch.Services.ChatProxyTransport;
using static APISwitch.Services.ClaudeChatTransform;

namespace APISwitch.Services;

internal static class CodexGeminiTransform
{
    internal static (ClaudeChatRequest Request, CodexToolContext Context) ToGenerateContent(
        JsonObject body, GeminiToolCallStore? toolCalls = null, string scope = "", bool replaceSystemPrompt = false)
    {
        if (body["previous_response_id"] is not null || body["conversation"] is not null)
            throw new InvalidOperationException("Gemini 适配需要完整 input 历史，不支持 previous_response_id 或 conversation");

        var context = new CodexToolContext();
        if (body["tools"] is JsonArray tools)
        {
            foreach (var tool in tools)
                AddTool(context, tool);
        }
        else if (body["tools"] is not null)
            throw new InvalidOperationException("Responses tools 必须是数组");

        var system = new JsonArray();
        var messages = new JsonArray();
        void AddSystem(JsonNode content)
        {
            foreach (var part in Content(content))
            {
                if (GetString(part!.AsObject(), "type") != "text")
                    throw new InvalidOperationException("Gemini 系统指令只支持文本");
                var text = GetString(part.AsObject(), "text");
                // 只改写身份声明，保留项目路径、工具名称和用户指令里的 Codex 字样。
                if (replaceSystemPrompt)
                    text = Regex.Replace(text, @"(?m)^You are Codex\b[^\r\n]*",
                        "You are an interactive CLI coding agent.",
                        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
                // 独立的 Responses 指令之间保留段落边界，避免复用转换时直接粘连。
                system.Add(new JsonObject { ["type"] = "text", ["text"] = system.Count == 0 ? text : "\n\n" + text });
            }
        }
        if (body["instructions"] is { } instructions)
            AddSystem(instructions);

        if (body["input"] is JsonValue inputValue && inputValue.TryGetValue<string>(out var inputText))
            messages.Add(new JsonObject { ["role"] = "user", ["content"] = inputText });
        else if (body["input"] is JsonArray input)
        {
            foreach (var node in input)
            {
                var item = node as JsonObject ?? throw new InvalidOperationException("Responses input 项必须是对象");
                var type = GetString(item, "type");
                switch (type)
                {
                    case "reasoning":
                        // OpenAI 的加密推理不能发给 Gemini；工具签名由本地缓存单独恢复。
                        break;
                    case "":
                    case "message":
                        var role = RequireString(item, "role", "Responses message 缺少 role");
                        var content = item["content"] ?? throw new InvalidOperationException("Responses message 缺少 content");
                        if (role is "system" or "developer")
                            AddSystem(content);
                        else if (role is "user" or "assistant")
                            messages.Add(new JsonObject { ["role"] = role, ["content"] = Content(content) });
                        else
                            throw new InvalidOperationException($"不支持 Responses 消息角色：{role}");
                        break;
                    case "function_call":
                    case "custom_tool_call":
                    case "tool_search_call":
                        var name = type == "tool_search_call" ? "tool_search"
                            : context.ChatNameForResponseFunction(
                                RequireString(item, "name", "工具调用缺少 name"), GetString(item, "namespace"));
                        var args = type == "custom_tool_call"
                            ? new JsonObject { ["input"] = ReadString(item["input"], "custom_tool_call.input") }
                            : Arguments(item["arguments"]);
                        messages.Add(new JsonObject
                        {
                            ["role"] = "assistant",
                            ["content"] = new JsonArray(new JsonObject
                            {
                                ["type"] = "tool_use",
                                ["id"] = RequireString(item, "call_id", "工具调用缺少 call_id"),
                                ["name"] = name, ["input"] = args
                            })
                        });
                        break;
                    case "function_call_output":
                    case "custom_tool_call_output":
                    case "tool_search_output":
                        if (type == "tool_search_output" && item["tools"] is JsonArray discovered)
                        {
                            foreach (var tool in discovered)
                                AddTool(context, tool);
                        }
                        var output = item["output"] ?? (type == "tool_search_output" ? item["tools"] : null)
                            ?? throw new InvalidOperationException("工具结果缺少 output");
                        // 搜索结果是工具定义；普通工具输出数组才按多模态内容块转换。
                        var result = type == "tool_search_output" ? JsonValue.Create(output.ToJsonString())
                            : output is JsonArray ? Content(output) : output.DeepClone();
                        messages.Add(new JsonObject
                        {
                            ["role"] = "user",
                            ["content"] = new JsonArray(new JsonObject
                            {
                                ["type"] = "tool_result",
                                ["tool_use_id"] = RequireString(item, "call_id", "工具结果缺少 call_id"),
                                ["content"] = result
                            })
                        });
                        break;
                    default:
                        throw new InvalidOperationException($"Gemini 适配不支持 Responses input 类型：{type}");
                }
            }
        }
        else
            throw new InvalidOperationException("Responses input 必须是字符串或数组");

        // 复用已有的消息→Gemini 映射，保留媒体、参数校验和工具签名回传；上游只调用原生接口。
        var mapped = new JsonObject
        {
            ["model"] = body["model"]?.DeepClone(), ["stream"] = body["stream"]?.DeepClone(),
            ["system"] = system, ["messages"] = messages
        };
        foreach (var field in new[] { "temperature", "top_p", "max_tokens" })
            if (body[field] is { } value)
                mapped[field] = value.DeepClone();
        if (body["max_output_tokens"] is { } maxTokens)
            mapped["max_tokens"] = maxTokens.DeepClone();
        if (body["reasoning"]?["effort"] is { } effortNode)
        {
            var effort = ReadString(effortNode, "reasoning.effort");
            if (effort is not ("none" or "minimal" or "low" or "medium" or "high" or "xhigh" or "max"))
                throw new InvalidOperationException($"不支持 reasoning.effort：{effort}");
            mapped["thinking"] = new JsonObject { ["type"] = effort is "none" or "minimal" ? "disabled" : "adaptive" };
            mapped["output_config"] = new JsonObject { ["effort"] = effort };
        }
        var declarations = new JsonArray();
        foreach (var tool in context.ChatTools)
        {
            var function = tool["function"]!.AsObject();
            declarations.Add(new JsonObject
            {
                ["name"] = function["name"]!.DeepClone(),
                ["description"] = function["description"]?.DeepClone(),
                ["input_schema"] = function["parameters"]!.DeepClone()
            });
        }
        mapped["tools"] = declarations;
        if (body["tool_choice"] is { } choice)
        {
            if (choice is JsonValue choiceValue && choiceValue.TryGetValue<string>(out var mode))
                mapped["tool_choice"] = new JsonObject
                {
                    ["type"] = mode switch
                    {
                        "auto" => "auto", "none" => "none", "required" => "any",
                        _ => throw new InvalidOperationException($"不支持 tool_choice：{mode}")
                    }
                };
            else if (choice is JsonObject selected && GetString(selected, "type") is "function" or "custom" or "tool_search")
            {
                var name = GetString(selected, "type") == "tool_search" ? "tool_search"
                    : context.ChatNameForResponseFunction(
                        RequireString(selected, "name", "tool_choice 缺少 name"), GetString(selected, "namespace"));
                if (context.Lookup(name) is null)
                    throw new InvalidOperationException($"tool_choice 指定了未声明的工具：{name}");
                mapped["tool_choice"] = new JsonObject { ["type"] = "tool", ["name"] = name };
            }
            else
                throw new InvalidOperationException("不支持此 Responses tool_choice");
        }
        var request = ClaudeGeminiTransform.ToGenerateContent(mapped, toolCalls, scope, replaceSystemPrompt);
        if (body["parallel_tool_calls"] is { } parallel &&
            (parallel is not JsonValue parallelValue || !parallelValue.TryGetValue<bool>(out _)))
            throw new InvalidOperationException("parallel_tool_calls 必须是布尔值");
        if (body["text"]?["format"] is JsonObject format)
        {
            var type = GetString(format, "type");
            if (type is "json_object" or "json_schema")
            {
                request.Body["generationConfig"] ??= new JsonObject();
                request.Body["generationConfig"]!["responseMimeType"] = "application/json";
                if (type == "json_schema")
                    request.Body["generationConfig"]!["responseJsonSchema"] = format["schema"] is JsonObject schema
                        ? schema.DeepClone() : throw new InvalidOperationException("text.format 缺少 JSON schema");
            }
            else if (type != "text")
                throw new InvalidOperationException($"不支持 text.format：{type}");
        }
        return (request, context);
    }

    private static void AddTool(CodexToolContext context, JsonNode? node)
    {
        var tool = node as JsonObject ?? throw new InvalidOperationException("Responses 工具定义必须是对象");
        var type = GetString(tool, "type");
        if (type == "namespace")
        {
            RequireString(tool, "name", "工具命名空间缺少 name");
            var children = (tool["tools"] ?? tool["children"]) as JsonArray
                ?? throw new InvalidOperationException("工具命名空间缺少 tools");
            foreach (var child in children)
            {
                if (child is not JsonObject function || GetString(function, "type") != "function")
                    throw new InvalidOperationException("Gemini 工具命名空间仅支持 function");
                ValidateFunction(function);
            }
        }
        else if (type == "function")
            ValidateFunction(tool);
        else if (type == "custom")
            RequireString(tool, "name", "自定义工具缺少 name");
        else if (type != "tool_search")
            throw new InvalidOperationException($"Gemini 适配不支持工具类型：{type}");
        context.AddResponseTool(tool);
    }

    private static void ValidateFunction(JsonObject tool)
    {
        RequireString(tool, "name", "function 工具缺少 name");
        if (tool["parameters"] is not null &&
            (tool["parameters"] is not JsonObject schema || GetString(schema, "type") is not ("" or "object")))
            throw new InvalidOperationException("function.parameters 必须是 object schema");
    }

    private static JsonObject Arguments(JsonNode? node)
    {
        if (node is JsonObject obj)
            return obj.DeepClone().AsObject();
        if (node is null)
            return new JsonObject();
        try
        {
            return JsonNode.Parse(ReadString(node, "工具 arguments")) as JsonObject
                ?? throw new InvalidOperationException("工具 arguments 必须是 JSON 对象");
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException("工具 arguments 不是有效 JSON", ex);
        }
    }

    private static JsonArray Content(JsonNode content)
    {
        if (content is JsonValue value && value.TryGetValue<string>(out var text))
            return new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text });
        if (content is not JsonArray blocks)
            throw new InvalidOperationException("Responses content 必须是字符串或数组");
        var result = new JsonArray();
        foreach (var node in blocks)
        {
            if (node is JsonValue itemValue && itemValue.TryGetValue<string>(out var itemText))
            {
                result.Add(new JsonObject { ["type"] = "text", ["text"] = itemText });
                continue;
            }
            var block = node as JsonObject ?? throw new InvalidOperationException("Responses 内容块必须是对象");
            var type = GetString(block, "type");
            switch (type)
            {
                case "text":
                case "input_text":
                case "output_text":
                    result.Add(new JsonObject { ["type"] = "text", ["text"] = ReadString(block["text"], "text") });
                    break;
                case "refusal":
                    result.Add(new JsonObject { ["type"] = "text", ["text"] = ReadString(block["refusal"], "refusal") });
                    break;
                case "input_image":
                    result.Add(Media("image", RequireString(block, "image_url", "input_image 缺少 image_url")));
                    break;
                case "input_file":
                    var source = GetString(block, "file_data");
                    if (source.Length == 0)
                        source = RequireString(block, "file_url", "input_file 需要 file_data 或 file_url，不支持 OpenAI file_id");
                    result.Add(Media("document", source));
                    break;
                default:
                    throw new InvalidOperationException($"Gemini 适配不支持 Responses 内容块：{type}");
            }
        }
        return result;
    }

    private static JsonObject Media(string type, string source)
    {
        JsonObject data;
        if (source.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            var comma = source.IndexOf(',');
            if (comma < 0 || !source[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase) ||
                !ImageDataUrlDecoder.TryDecode(source, out _, out _))
                throw new InvalidOperationException("媒体 data URL 必须包含有效 base64 数据");
            var mime = source[5..(comma - 7)];
            if (!mime.Contains('/'))
                throw new InvalidOperationException("媒体 data URL 缺少 MIME 类型");
            data = new JsonObject { ["type"] = "base64", ["media_type"] = mime, ["data"] = source[(comma + 1)..] };
        }
        else
        {
            if (!Uri.TryCreate(source, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https" or "gs"))
                throw new InvalidOperationException("媒体地址必须是 HTTP(S)、gs 或 base64 data URL");
            data = new JsonObject { ["type"] = "url", ["url"] = source };
        }
        return new JsonObject { ["type"] = type, ["source"] = data };
    }

    private static string ReadString(JsonNode? node, string field) =>
        node is JsonValue value && value.TryGetValue<string>(out var text)
            ? text : throw new InvalidOperationException($"{field} 必须是字符串");
}
