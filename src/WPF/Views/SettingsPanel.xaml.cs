using System.IO;
using System.Windows;
using APISwitch.Models;
using APISwitch.Services;
using WPF.Services;

namespace WPF.Views;

public partial class SettingsPanel : System.Windows.Controls.UserControl
{
    private readonly AppSettingsService _settingsService;
    private readonly Action<AppSettings>? _onSaved;

    public SettingsPanel(AppSettingsService settingsService, Action<AppSettings>? onSaved = null)
    {
        InitializeComponent();
        _settingsService = settingsService;
        _onSaved = onSaved;
        ApplyToInputs(_settingsService.Load());
    }

    private Window? OwnerWindow => Window.GetWindow(this);

    public void DisposeView()
    {
        Content = null;
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        // 输入空白时，AppSettingsService.Save 内部会回退到默认值，这里不强校验。
        var settings = new AppSettings
        {
            CodexTestModel = CodexTestModelTextBox.Text,
            CodexEndpointPath = CodexEndpointPathTextBox.Text,
            CodexPromptText = CodexPromptTextBox.Text,
            CodexVersion = CodexVersionTextBox.Text,
            ClaudeTestModel = ClaudeTestModelTextBox.Text,
            ClaudeEndpointPath = ClaudeEndpointPathTextBox.Text,
            ClaudePromptText = ClaudePromptTextBox.Text,
            ClaudeVersion = ClaudeVersionTextBox.Text,
            GrokTestModel = GrokTestModelTextBox.Text,
            GrokEndpointPath = GrokEndpointPathTextBox.Text,
            GrokPromptText = GrokPromptTextBox.Text,
            GrokVersion = GrokVersionTextBox.Text
        };

        try
        {
            _settingsService.Save(settings);
            var reloaded = _settingsService.Load();
            ApplyToInputs(reloaded);
            _onSaved?.Invoke(reloaded);
            DialogService.ShowInfo(OwnerWindow, "保存成功", "全局测试配置已保存。");
        }
        catch (Exception ex)
        {
            DialogService.ShowError(OwnerWindow, "错误", $"保存设置失败：{ex.Message}");
        }
    }

    private void RestoreDefaultsButton_Click(object sender, RoutedEventArgs e)
    {
        // 只覆盖输入框，不写库；用户需点“保存”才生效。
        ApplyToInputs(AppSettings.CreateDefault());
    }

    private void OpenCodexConfigDirectoryButton_Click(object sender, RoutedEventArgs e) => OpenConfigDirectory(".codex");
    private void OpenClaudeConfigDirectoryButton_Click(object sender, RoutedEventArgs e) => OpenConfigDirectory(".claude");
    private void OpenGrokConfigDirectoryButton_Click(object sender, RoutedEventArgs e) => OpenConfigDirectory(".grok");

    private void OpenConfigDirectory(string directoryName)
    {
        try
        {
            var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var targetDirectory = Path.IsPathRooted(directoryName)
                ? directoryName
                : Path.Combine(userProfile, directoryName);
            Directory.CreateDirectory(targetDirectory);

            var result = ShellLauncher.OpenDirectory(targetDirectory);
            if (result.Status == OpenDirectoryStatus.Ok)
            {
                return;
            }

            var message = result.Status == OpenDirectoryStatus.NotFound
                ? "目录不存在或无法访问"
                : $"打开目录失败：{result.ErrorMessage}";
            DialogService.ShowError(OwnerWindow, "错误", message);
        }
        catch (Exception ex)
        {
            DialogService.ShowError(OwnerWindow, "错误", $"打开目录失败：{ex.Message}");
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
