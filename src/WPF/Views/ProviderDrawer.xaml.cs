using System.Text.Json;
using System.Windows;
using APISwitch.Models;
using APISwitch.Services;
using WPF.Services;

namespace WPF.Views;

public partial class ProviderDrawer : System.Windows.Controls.UserControl
{
    private const string ProviderClipboardType = "APISwitch.ProviderClipboard";
    private const int ProviderClipboardVersion = 1;

    private readonly ModelDiscoveryService _modelDiscoveryService;
    private readonly ApiTestService _apiTestService;
    private readonly SearchDebouncer _modelSearchDebouncer;
    private readonly Action<Provider> _onSave;
    private readonly Action _onCancel;
    private List<string> _allModels = [];

    public Provider Provider { get; }

    private Window? OwnerWindow => Window.GetWindow(this);
    private bool IsGeminiNativeSelected => Provider.ToolType is 0 or 1 && UseGeminiNativeCheckBox.IsChecked == true;
    private bool ShouldReplaceGeminiSystemPrompt => IsGeminiNativeSelected && ReplaceGeminiSystemPromptCheckBox.IsChecked == true;
    private bool ShouldUseGeminiNonStreaming => IsGeminiNativeSelected && UseGeminiNonStreamingCheckBox.IsChecked == true;

    public ProviderDrawer(
        int toolType,
        AppSettingsService appSettingsService,
        Action<Provider> onSave,
        Action onCancel)
    {
        InitializeComponent();
        _onSave = onSave;
        _onCancel = onCancel;
        _apiTestService = new ApiTestService(appSettingsService);
        _modelDiscoveryService = new ModelDiscoveryService(_apiTestService);
        _modelSearchDebouncer = new SearchDebouncer(ApplyModelFilter);
        Provider = new Provider
        {
            ToolType = toolType,
            IsActive = false
        };

        UseChatCompletionsCheckBox.Visibility = toolType is 0 or 1 ? Visibility.Visible : Visibility.Collapsed;
        UseGeminiNativeCheckBox.Visibility = toolType is 0 or 1 ? Visibility.Visible : Visibility.Collapsed;
        DrawerTitleTextBlock.Text = toolType switch
        {
            0 => "新增供应商（Codex）",
            1 => "新增供应商（Claude Code）",
            2 => "新增供应商（Grok）",
            _ => "新增供应商"
        };

        ApplyDefaultModelPlaceholder(toolType, appSettingsService.Load());
        Loaded += (_, _) => NameTextBox.Focus();
    }

    public ProviderDrawer(
        Provider provider,
        AppSettingsService appSettingsService,
        Action<Provider> onSave,
        Action onCancel)
    {
        InitializeComponent();
        _onSave = onSave;
        _onCancel = onCancel;
        _apiTestService = new ApiTestService(appSettingsService);
        _modelDiscoveryService = new ModelDiscoveryService(_apiTestService);
        _modelSearchDebouncer = new SearchDebouncer(ApplyModelFilter);
        Provider = new Provider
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

        UseChatCompletionsCheckBox.Visibility = Provider.ToolType is 0 or 1 ? Visibility.Visible : Visibility.Collapsed;
        UseGeminiNativeCheckBox.Visibility = Provider.ToolType is 0 or 1 ? Visibility.Visible : Visibility.Collapsed;
        DrawerTitleTextBlock.Text = "编辑供应商";

        NameTextBox.Text = Provider.Name;
        RemarkTextBox.Text = Provider.Remark;
        BaseUrlTextBox.Text = Provider.BaseUrl;
        ApiKeyTextBox.Text = Provider.ApiKey;
        TestModelTextBox.Text = Provider.TestModel;
        UseChatCompletionsCheckBox.IsChecked = Provider.UseChatCompletions;
        UseGeminiNativeCheckBox.IsChecked = Provider.UseGeminiNative;
        ReplaceGeminiSystemPromptCheckBox.IsChecked = Provider.ReplaceGeminiSystemPrompt;
        UseGeminiNonStreamingCheckBox.IsChecked = Provider.UseGeminiNonStreaming;
        ApplyDefaultModelPlaceholder(Provider.ToolType, appSettingsService.Load());
    }

    public void DisposeView()
    {
        _modelSearchDebouncer.Cancel();
        _allModels = [];
        ModelListBox.ItemsSource = null;
        Content = null;
    }

    private void ApplyDefaultModelPlaceholder(int toolType, AppSettings settings)
    {
        TestModelTextBox.Tag = toolType switch
        {
            0 => settings.CodexTestModel,
            1 => settings.ClaudeTestModel,
            2 => settings.GrokTestModel,
            _ => string.Empty
        };
    }

    private void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        var name = NameTextBox.Text.Trim();
        var remark = RemarkTextBox.Text.Trim();
        var baseUrl = BaseUrlTextBox.Text.Trim();
        var apiKey = ApiKeyTextBox.Text.Trim();
        var testModel = TestModelTextBox.Text.Trim();

        if (string.IsNullOrWhiteSpace(name) ||
            string.IsNullOrWhiteSpace(baseUrl) ||
            string.IsNullOrWhiteSpace(apiKey))
        {
            DialogService.ShowInfo(OwnerWindow, "提示", "Name、BaseUrl、ApiKey 不能为空");
            return;
        }

        Provider.Name = name;
        Provider.Remark = remark;
        Provider.BaseUrl = baseUrl;
        Provider.ApiKey = apiKey;
        Provider.TestModel = testModel;
        Provider.UseChatCompletions = UseChatCompletionsCheckBox.IsChecked == true;
        Provider.UseGeminiNative = IsGeminiNativeSelected;
        Provider.ReplaceGeminiSystemPrompt = ShouldReplaceGeminiSystemPrompt;
        Provider.UseGeminiNonStreaming = ShouldUseGeminiNonStreaming;

        _onSave(Provider);
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        _onCancel();
    }

    private void QuickCopyButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var payload = new ProviderClipboardPayload
            {
                Type = ProviderClipboardType,
                Version = ProviderClipboardVersion,
                Provider = new ProviderClipboardData
                {
                    Name = NameTextBox.Text.Trim(),
                    BaseUrl = BaseUrlTextBox.Text.Trim(),
                    ApiKey = ApiKeyTextBox.Text.Trim(),
                    TestModel = TestModelTextBox.Text.Trim(),
                    Remark = RemarkTextBox.Text.Trim(),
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
            System.Windows.Clipboard.SetText(content);
        }
        catch (Exception ex)
        {
            DialogService.ShowError(OwnerWindow, "错误", $"复制失败：{ex.Message}");
        }
    }

    private void QuickPasteButton_Click(object sender, RoutedEventArgs e)
    {
        var clipboardContent = System.Windows.Clipboard.GetText();
        if (string.IsNullOrWhiteSpace(clipboardContent))
        {
            DialogService.ShowInfo(OwnerWindow, "提示", "剪贴板为空");
            return;
        }

        ProviderClipboardPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<ProviderClipboardPayload>(clipboardContent, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });
        }
        catch (JsonException ex)
        {
            DialogService.ShowError(OwnerWindow, "错误", $"粘贴失败：结构化内容格式错误。{ex.Message}");
            return;
        }

        // Fail Fast: 只接受本功能生成的结构化数据，避免把未知结构写入表单。
        if (payload is null ||
            payload.Provider is null ||
            !string.Equals(payload.Type, ProviderClipboardType, StringComparison.Ordinal) ||
            payload.Version != ProviderClipboardVersion)
        {
            DialogService.ShowError(OwnerWindow, "错误", "粘贴失败：剪贴板内容不是有效的供应商结构化数据");
            return;
        }

        NameTextBox.Text = payload.Provider.Name ?? string.Empty;
        BaseUrlTextBox.Text = payload.Provider.BaseUrl ?? string.Empty;
        ApiKeyTextBox.Text = payload.Provider.ApiKey ?? string.Empty;
        TestModelTextBox.Text = payload.Provider.TestModel ?? string.Empty;
        RemarkTextBox.Text = payload.Provider.Remark ?? string.Empty;
        UseChatCompletionsCheckBox.IsChecked = payload.Provider.UseChatCompletions;
        UseGeminiNativeCheckBox.IsChecked = Provider.ToolType is 0 or 1 && payload.Provider.UseGeminiNative;
        ReplaceGeminiSystemPromptCheckBox.IsChecked = IsGeminiNativeSelected && payload.Provider.ReplaceGeminiSystemPrompt;
        UseGeminiNonStreamingCheckBox.IsChecked = IsGeminiNativeSelected && payload.Provider.UseGeminiNonStreaming;
    }

    private void AdapterCheckBox_Checked(object sender, RoutedEventArgs e)
    {
        // 两种上游协议互斥，切换时沿用当前工具的本地代理。
        if (sender == UseGeminiNativeCheckBox && UseGeminiNativeCheckBox.IsChecked == true)
            UseChatCompletionsCheckBox.IsChecked = false;
        else if (sender == UseChatCompletionsCheckBox && UseChatCompletionsCheckBox.IsChecked == true)
            UseGeminiNativeCheckBox.IsChecked = false;
    }

    private async void FetchModelsButton_Click(object sender, RoutedEventArgs e)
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
                _allModels = [];
                ModelListBox.ItemsSource = _allModels;
                ModelErrorTextBlock.Text = result.ErrorMessage;
                ModelErrorTextBlock.Visibility = Visibility.Visible;
                return;
            }

            _allModels = result.Models;
            ApplyModelFilter();

            if (_allModels.Count == 0)
            {
                ModelErrorTextBlock.Text = "模型列表为空";
                ModelErrorTextBlock.Visibility = Visibility.Visible;
            }
            else
            {
                ModelErrorTextBlock.Text = string.Empty;
                ModelErrorTextBlock.Visibility = Visibility.Collapsed;
            }
        }
        finally
        {
            FetchModelsButton.IsEnabled = true;
            FetchModelsButton.Content = originalContent;
        }
    }

    private async void TestModelButton_Click(object sender, RoutedEventArgs e)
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
                DialogService.ShowInfo(OwnerWindow, "测试成功", $"供应商：{probeProvider.Name}\n响应时间：{result.ResponseTimeMs ?? 0} ms");
                return;
            }

            DialogService.ShowError(OwnerWindow, "测试失败", $"供应商：{probeProvider.Name}\n{result.Message}");
        }
        catch (Exception ex)
        {
            DialogService.ShowError(OwnerWindow, "测试失败", $"测试过程异常：{ex.Message}");
        }
        finally
        {
            TestModelButton.Content = originalContent;
            TestModelButton.IsEnabled = true;
        }
    }

    private void ModelSearchTextBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        // 输入停顿后再过滤，避免输入法拼写期逐字重建列表。
        _modelSearchDebouncer.Restart();
    }

    private void ModelListBoxItem_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is not System.Windows.Controls.ListBoxItem { DataContext: string model } ||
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
            ToolType = Provider.ToolType,
            Name = NameTextBox.Text.Trim(),
            BaseUrl = BaseUrlTextBox.Text.Trim(),
            ApiKey = ApiKeyTextBox.Text.Trim(),
            UseChatCompletions = UseChatCompletionsCheckBox.IsChecked == true,
            UseGeminiNative = IsGeminiNativeSelected,
            ReplaceGeminiSystemPrompt = ShouldReplaceGeminiSystemPrompt,
            UseGeminiNonStreaming = ShouldUseGeminiNonStreaming,
            TestModel = includeTestModel ? TestModelTextBox.Text.Trim() : string.Empty
        };
    }

    private void ApplyModelFilter()
    {
        _modelSearchDebouncer.Cancel();

        var keyword = ModelSearchTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(keyword))
        {
            ModelListBox.ItemsSource = _allModels;
            return;
        }

        ModelListBox.ItemsSource = _allModels
            .Where(model => model.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    private sealed class ProviderClipboardPayload
    {
        public string Type { get; set; } = string.Empty;
        public int Version { get; set; }
        public ProviderClipboardData? Provider { get; set; }
    }
}
