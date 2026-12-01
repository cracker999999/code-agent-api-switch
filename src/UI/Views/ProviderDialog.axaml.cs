using APISwitch.UI.Services;
using APISwitch.Models;
using APISwitch.Services;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using System.Text.Json;

namespace APISwitch.UI.Views;

public partial class ProviderDialog : Window
{
    private const string ProviderClipboardType = "APISwitch.ProviderClipboard";
    private const int ProviderClipboardVersion = 1;

    private readonly ModelDiscoveryService _modelDiscoveryService;
    private readonly ApiTestService _apiTestService;
    private readonly SearchDebouncer _modelSearchDebouncer;
    private List<string> _allModels = new();

    private readonly Provider _provider;

    private bool IsGeminiNativeSelected => _provider.ToolType is 0 or 1 && UseGeminiNativeCheckBox.IsChecked == true;

    private bool ShouldReplaceGeminiSystemPrompt => IsGeminiNativeSelected && ReplaceGeminiSystemPromptCheckBox.IsChecked == true;

    private bool ShouldUseGeminiNonStreaming => IsGeminiNativeSelected && UseGeminiNonStreamingCheckBox.IsChecked == true;

    public ProviderDialog(int toolType, AppSettingsService appSettingsService)
    {
        InitializeComponent();
        _apiTestService = new ApiTestService(appSettingsService);
        _modelDiscoveryService = new ModelDiscoveryService(_apiTestService);
        _modelSearchDebouncer = new SearchDebouncer(ApplyModelFilter);

        _provider = new Provider
        {
            ToolType = toolType,
            IsActive = false
        };
        UseChatCompletionsCheckBox.IsVisible = toolType is 0 or 1;
        UseGeminiNativeCheckBox.IsVisible = toolType is 0 or 1;

        Title = toolType switch
        {
            0 => "新增供应商（Codex）",
            1 => "新增供应商（Claude Code）",
            2 => "新增供应商（Grok）",
            _ => "新增供应商"
        };

        var settings = appSettingsService.Load();
        TestModelTextBox.Watermark = toolType switch
        {
            0 => settings.CodexTestModel,
            1 => settings.ClaudeTestModel,
            2 => settings.GrokTestModel,
            _ => string.Empty
        };
    }

    public ProviderDialog(Provider provider, AppSettingsService appSettingsService)
    {
        InitializeComponent();
        _apiTestService = new ApiTestService(appSettingsService);
        _modelDiscoveryService = new ModelDiscoveryService(_apiTestService);
        _modelSearchDebouncer = new SearchDebouncer(ApplyModelFilter);

        _provider = new Provider
        {
            Id = provider.Id,
            ToolType = provider.ToolType,
            Name = provider.Name,
            BaseUrl = provider.BaseUrl,
            ApiKey = provider.ApiKey,
            IsActive = provider.IsActive,
            SortOrder = provider.SortOrder,
            TestStatus = provider.TestStatus,
            TestModel = provider.TestModel,
            Remark = provider.Remark,
            UseChatCompletions = provider.UseChatCompletions,
            UseGeminiNative = provider.UseGeminiNative,
            ReplaceGeminiSystemPrompt = provider.ReplaceGeminiSystemPrompt,
            UseGeminiNonStreaming = provider.UseGeminiNonStreaming
        };
        UseChatCompletionsCheckBox.IsVisible = _provider.ToolType is 0 or 1;
        UseGeminiNativeCheckBox.IsVisible = _provider.ToolType is 0 or 1;

        Title = "编辑供应商";

        NameTextBox.Text = _provider.Name;
        RemarkTextBox.Text = _provider.Remark;
        BaseUrlTextBox.Text = _provider.BaseUrl;
        ApiKeyTextBox.Text = _provider.ApiKey;
        TestModelTextBox.Text = _provider.TestModel;
        UseChatCompletionsCheckBox.IsChecked = _provider.UseChatCompletions;
        UseGeminiNativeCheckBox.IsChecked = _provider.UseGeminiNative;
        ReplaceGeminiSystemPromptCheckBox.IsChecked = _provider.ReplaceGeminiSystemPrompt;
        UseGeminiNonStreamingCheckBox.IsChecked = _provider.UseGeminiNonStreaming;
        var settings = appSettingsService.Load();
        TestModelTextBox.Watermark = _provider.ToolType switch
        {
            0 => settings.CodexTestModel,
            1 => settings.ClaudeTestModel,
            2 => settings.GrokTestModel,
            _ => string.Empty
        };
    }

    private async void ConfirmButton_Click(object? sender, RoutedEventArgs e)
    {
        var name = NameTextBox.Text?.Trim() ?? string.Empty;
        var remark = RemarkTextBox.Text?.Trim() ?? string.Empty;
        var baseUrl = BaseUrlTextBox.Text?.Trim() ?? string.Empty;
        var apiKey = ApiKeyTextBox.Text?.Trim() ?? string.Empty;
        var testModel = TestModelTextBox.Text?.Trim() ?? string.Empty;

        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(apiKey))
        {
            await DialogService.ShowInfoAsync(this, "提示", "Name、BaseUrl、ApiKey 不能为空");
            return;
        }

        _provider.Name = name;
        _provider.Remark = remark;
        _provider.BaseUrl = baseUrl;
        _provider.ApiKey = apiKey;
        _provider.TestModel = testModel;
        _provider.UseChatCompletions = UseChatCompletionsCheckBox.IsChecked == true;
        _provider.UseGeminiNative = IsGeminiNativeSelected;
        _provider.ReplaceGeminiSystemPrompt = ShouldReplaceGeminiSystemPrompt;
        _provider.UseGeminiNonStreaming = ShouldUseGeminiNonStreaming;

        Close(_provider);
    }

    private void CancelButton_Click(object? sender, RoutedEventArgs e)
    {
        Close(null);
    }

    private async void QuickCopyButton_Click(object? sender, RoutedEventArgs e)
    {
        var payload = new ProviderClipboardPayload
        {
            Type = ProviderClipboardType,
            Version = ProviderClipboardVersion,
            Provider = new ProviderClipboardData
            {
                Name = NameTextBox.Text?.Trim() ?? string.Empty,
                BaseUrl = BaseUrlTextBox.Text?.Trim() ?? string.Empty,
                ApiKey = ApiKeyTextBox.Text?.Trim() ?? string.Empty,
                TestModel = TestModelTextBox.Text?.Trim() ?? string.Empty,
                Remark = RemarkTextBox.Text?.Trim() ?? string.Empty,
                UseChatCompletions = UseChatCompletionsCheckBox.IsChecked == true,
                UseGeminiNative = IsGeminiNativeSelected,
                ReplaceGeminiSystemPrompt = ShouldReplaceGeminiSystemPrompt,
                UseGeminiNonStreaming = ShouldUseGeminiNonStreaming
            }
        };

        var content = JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            WriteIndented = true
        });

        await ClipboardService.CopyTextAsync(this, content);
    }

    private async void QuickPasteButton_Click(object? sender, RoutedEventArgs e)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null)
        {
            await DialogService.ShowErrorAsync(this, "错误", "粘贴失败：无法访问剪贴板");
            return;
        }

        var clipboardContent = await clipboard.GetTextAsync();
        if (string.IsNullOrWhiteSpace(clipboardContent))
        {
            await DialogService.ShowInfoAsync(this, "提示", "剪贴板为空");
            return;
        }

        ProviderClipboardPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<ProviderClipboardPayload>(clipboardContent);
        }
        catch (JsonException ex)
        {
            await DialogService.ShowErrorAsync(this, "错误", $"粘贴失败：结构化内容格式错误。{ex.Message}");
            return;
        }

        // Fail Fast: 只接受本功能写入的结构化数据，避免未知结构污染表单输入。
        if (payload is null ||
            payload.Provider is null ||
            !string.Equals(payload.Type, ProviderClipboardType, StringComparison.Ordinal) ||
            payload.Version != ProviderClipboardVersion)
        {
            await DialogService.ShowErrorAsync(this, "错误", "粘贴失败：剪贴板内容不是有效的供应商结构化数据");
            return;
        }

        NameTextBox.Text = payload.Provider.Name ?? string.Empty;
        BaseUrlTextBox.Text = payload.Provider.BaseUrl ?? string.Empty;
        ApiKeyTextBox.Text = payload.Provider.ApiKey ?? string.Empty;
        TestModelTextBox.Text = payload.Provider.TestModel ?? string.Empty;
        RemarkTextBox.Text = payload.Provider.Remark ?? string.Empty;
        UseChatCompletionsCheckBox.IsChecked = payload.Provider.UseChatCompletions;
        UseGeminiNativeCheckBox.IsChecked = _provider.ToolType is 0 or 1 && payload.Provider.UseGeminiNative;
        ReplaceGeminiSystemPromptCheckBox.IsChecked = IsGeminiNativeSelected && payload.Provider.ReplaceGeminiSystemPrompt;
        UseGeminiNonStreamingCheckBox.IsChecked = IsGeminiNativeSelected && payload.Provider.UseGeminiNonStreaming;
    }

    private void AdapterCheckBox_Checked(object? sender, RoutedEventArgs e)
    {
        // 两种上游协议互斥，切换时沿用当前工具的本地代理。
        if (sender == UseGeminiNativeCheckBox && UseGeminiNativeCheckBox.IsChecked == true)
            UseChatCompletionsCheckBox.IsChecked = false;
        else if (sender == UseChatCompletionsCheckBox && UseChatCompletionsCheckBox.IsChecked == true)
            UseGeminiNativeCheckBox.IsChecked = false;
    }

    private async void FetchModelsButton_Click(object? sender, RoutedEventArgs e)
    {
        var originalContent = FetchModelsButton.Content;
        FetchModelsButton.IsEnabled = false;
        FetchModelsButton.Content = "获取中...";

        try
        {
            var probeProvider = BuildProbeProvider(includeTestModel: false);

            var result = await _modelDiscoveryService.GetModelsAsync(probeProvider);
            if (!result.Success)
            {
                _allModels = new List<string>();
                ModelListBox.ItemsSource = _allModels;
                ModelErrorTextBlock.Text = result.ErrorMessage;
                ModelErrorTextBlock.IsVisible = true;
                return;
            }

            _allModels = result.Models;
            ApplyModelFilter();

            if (_allModels.Count == 0)
            {
                ModelErrorTextBlock.Text = "模型列表为空";
                ModelErrorTextBlock.IsVisible = true;
            }
            else
            {
                ModelErrorTextBlock.Text = string.Empty;
                ModelErrorTextBlock.IsVisible = false;
            }
        }
        finally
        {
            FetchModelsButton.IsEnabled = true;
            FetchModelsButton.Content = originalContent;
        }
    }

    private async void TestModelButton_Click(object? sender, RoutedEventArgs e)
    {
        var originalContent = TestModelButton.Content;
        TestModelButton.IsEnabled = false;
        TestModelButton.Content = "测试中...";

        try
        {
            var probeProvider = BuildProbeProvider(includeTestModel: true);

            var result = await _apiTestService.TestProviderAsync(probeProvider);
            if (result.Success)
            {
                await DialogService.ShowInfoAsync(this, "测试成功", $"供应商：{probeProvider.Name}\n响应时间：{result.ResponseTimeMs ?? 0} ms");
                return;
            }

            await DialogService.ShowErrorAsync(this, "测试失败", $"供应商：{probeProvider.Name}\n{result.Message}");
        }
        catch (Exception ex)
        {
            await DialogService.ShowErrorAsync(this, "测试失败", $"测试过程异常：{ex.Message}");
        }
        finally
        {
            TestModelButton.Content = originalContent;
            TestModelButton.IsEnabled = true;
        }
    }

    private void ModelSearchTextBox_TextChanged(object? sender, TextChangedEventArgs e)
    {
        // 输入停顿后再过滤，避免输入法拼写期逐字重建列表。
        _modelSearchDebouncer.Restart();
    }

    private void ModelListBoxItem_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not Control { DataContext: string model } ||
            string.IsNullOrWhiteSpace(model))
        {
            return;
        }

        TestModelTextBox.Text = model;
    }

    private Provider BuildProbeProvider(bool includeTestModel)
    {
        return new Provider
        {
            ToolType = _provider.ToolType,
            Name = NameTextBox.Text?.Trim() ?? string.Empty,
            BaseUrl = BaseUrlTextBox.Text?.Trim() ?? string.Empty,
            ApiKey = ApiKeyTextBox.Text?.Trim() ?? string.Empty,
            UseChatCompletions = UseChatCompletionsCheckBox.IsChecked == true,
            UseGeminiNative = IsGeminiNativeSelected,
            ReplaceGeminiSystemPrompt = ShouldReplaceGeminiSystemPrompt,
            UseGeminiNonStreaming = ShouldUseGeminiNonStreaming,
            TestModel = includeTestModel ? (TestModelTextBox.Text?.Trim() ?? string.Empty) : string.Empty
        };
    }

    private void ApplyModelFilter()
    {
        // 已同步到最新关键字，取消待触发的防抖过滤，避免重复刷新列表。
        _modelSearchDebouncer.Cancel();

        var keyword = ModelSearchTextBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(keyword))
        {
            ModelListBox.ItemsSource = _allModels;
            return;
        }

        var filtered = _allModels
            .Where(model => model.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            .ToList();
        ModelListBox.ItemsSource = filtered;
    }

    private sealed class ProviderClipboardPayload
    {
        public string Type { get; set; } = string.Empty;

        public int Version { get; set; }

        public ProviderClipboardData? Provider { get; set; }
    }
}
