using System.IO;
using APISwitch.Models;
using APISwitch.Services;
using APISwitch.UI.Services;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace APISwitch.UI.Views;

public partial class SettingsPanel : UserControl
{
    private readonly AppSettingsService? _settingsService;
    private readonly Action<AppSettings>? _onSaved;

    public SettingsPanel()
    {
        InitializeComponent();
    }

    public SettingsPanel(AppSettingsService settingsService, Action<AppSettings>? onSaved = null)
    {
        InitializeComponent();
        _settingsService = settingsService;
        _onSaved = onSaved;
        ApplyToInputs(_settingsService.Load());
    }

    private Window? OwnerWindow => TopLevel.GetTopLevel(this) as Window;

    public void DisposeView()
    {
        Content = null;
    }

    private async void SaveButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_settingsService is null)
        {
            return;
        }

        // 输入空白时，AppSettingsService.Save 内部会回退到默认值，这里不强校验。
        var settings = new AppSettings
        {
            CodexTestModel = CodexTestModelTextBox.Text ?? string.Empty,
            CodexEndpointPath = CodexEndpointPathTextBox.Text ?? string.Empty,
            CodexPromptText = CodexPromptTextBox.Text ?? string.Empty,
            CodexVersion = CodexVersionTextBox.Text ?? string.Empty,
            ClaudeTestModel = ClaudeTestModelTextBox.Text ?? string.Empty,
            ClaudeEndpointPath = ClaudeEndpointPathTextBox.Text ?? string.Empty,
            ClaudePromptText = ClaudePromptTextBox.Text ?? string.Empty,
            ClaudeVersion = ClaudeVersionTextBox.Text ?? string.Empty,
            GrokTestModel = GrokTestModelTextBox.Text ?? string.Empty,
            GrokEndpointPath = GrokEndpointPathTextBox.Text ?? string.Empty,
            GrokPromptText = GrokPromptTextBox.Text ?? string.Empty,
            GrokVersion = GrokVersionTextBox.Text ?? string.Empty
        };

        try
        {
            _settingsService.Save(settings);
            var reloaded = _settingsService.Load();
            ApplyToInputs(reloaded);
            _onSaved?.Invoke(reloaded);
            if (OwnerWindow is { } owner)
            {
                await DialogService.ShowInfoAsync(owner, "保存成功", "全局测试配置已保存。");
            }
        }
        catch (Exception ex)
        {
            if (OwnerWindow is { } owner)
            {
                await DialogService.ShowErrorAsync(owner, "错误", $"保存设置失败：{ex.Message}");
            }
        }
    }

    private void RestoreDefaultsButton_Click(object? sender, RoutedEventArgs e)
    {
        // 只覆盖输入框，不写库；用户需点“保存”才生效。
        ApplyToInputs(AppSettings.CreateDefault());
    }

    private void OpenCodexConfigDirectoryButton_Click(object? sender, RoutedEventArgs e) => _ = OpenConfigDirectoryAsync(".codex");
    private void OpenClaudeConfigDirectoryButton_Click(object? sender, RoutedEventArgs e) => _ = OpenConfigDirectoryAsync(".claude");
    private void OpenGrokConfigDirectoryButton_Click(object? sender, RoutedEventArgs e) => _ = OpenConfigDirectoryAsync(".grok");

    private async Task OpenConfigDirectoryAsync(string directoryName)
    {
        try
        {
            var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var targetDirectory = Path.IsPathRooted(directoryName)
                ? directoryName
                : Path.Combine(userProfile, directoryName);
            Directory.CreateDirectory(targetDirectory);

            var result = ShellLauncher.OpenDirectory(targetDirectory);
            if (result.Status == OpenDirectoryStatus.Ok || OwnerWindow is not { } owner)
            {
                return;
            }

            var message = result.Status == OpenDirectoryStatus.NotFound
                ? "目录不存在或无法访问"
                : $"打开目录失败：{result.ErrorMessage}";
            await DialogService.ShowErrorAsync(owner, "错误", message);
        }
        catch (Exception ex)
        {
            if (OwnerWindow is { } owner)
            {
                await DialogService.ShowErrorAsync(owner, "错误", $"打开目录失败：{ex.Message}");
            }
        }
    }

    private void ApplyToInputs(AppSettings settings)
    {
        CodexTestModelTextBox.Text = settings.CodexTestModel;
        CodexEndpointPathTextBox.Text = settings.CodexEndpointPath;
        CodexPromptTextBox.Text = settings.CodexPromptText;
        CodexVersionTextBox.Text = settings.CodexVersion;
        ClaudeTestModelTextBox.Text = settings.ClaudeTestModel;
        ClaudeEndpointPathTextBox.Text = settings.ClaudeEndpointPath;
        ClaudePromptTextBox.Text = settings.ClaudePromptText;
        ClaudeVersionTextBox.Text = settings.ClaudeVersion;
        GrokTestModelTextBox.Text = settings.GrokTestModel;
        GrokEndpointPathTextBox.Text = settings.GrokEndpointPath;
        GrokPromptTextBox.Text = settings.GrokPromptText;
        GrokVersionTextBox.Text = settings.GrokVersion;
    }
}
