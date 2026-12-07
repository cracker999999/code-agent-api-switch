using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace APISwitch.Models;

public class ProviderClipboardData
{
    private const string ProviderClipboardType = "APISwitch.ProviderClipboard";
    private const int ProviderClipboardVersion = 1;

    public string Name { get; set; } = string.Empty;

    public string BaseUrl { get; set; } = string.Empty;

    public bool UseChatCompletions { get; set; }

    public bool UseGeminiNative { get; set; }

    public bool ReplaceGeminiSystemPrompt { get; set; }

    public bool UseGeminiNonStreaming { get; set; }

    public string ApiKey { get; set; } = string.Empty;

    public string TestModel { get; set; } = string.Empty;

    public string Remark { get; set; } = string.Empty;

    public string Serialize() => JsonSerializer.Serialize(new ProviderClipboardPayload
    {
        Type = ProviderClipboardType,
        Version = ProviderClipboardVersion,
        Provider = this
    }, new JsonSerializerOptions { WriteIndented = true });

    public static bool TryDeserialize(string content, [NotNullWhen(true)] out ProviderClipboardData? provider, out string error)
    {
        provider = null;
        ProviderClipboardPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<ProviderClipboardPayload>(content, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });
        }
        catch (JsonException ex)
        {
            error = $"粘贴失败：结构化内容格式错误。{ex.Message}";
            return false;
        }

        // Fail Fast: 只接受本功能生成的结构化数据，避免把未知结构写入表单。
        if (payload is null ||
            payload.Provider is null ||
            !string.Equals(payload.Type, ProviderClipboardType, StringComparison.Ordinal) ||
            payload.Version != ProviderClipboardVersion)
        {
            error = "粘贴失败：剪贴板内容不是有效的供应商结构化数据";
            return false;
        }

        provider = payload.Provider;
        error = string.Empty;
        return true;
    }

    private sealed class ProviderClipboardPayload
    {
        public string Type { get; set; } = string.Empty;
        public int Version { get; set; }
        public ProviderClipboardData? Provider { get; set; }
    }
}
