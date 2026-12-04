using APISwitch.Models;
using APISwitch.Services;
using APISwitch.UI.Services;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace APISwitch.UI.Views;

public partial class PromptPanel : UserControl
{
    private readonly DatabaseService? _databaseService;

    public PromptPanel()
    {
        InitializeComponent();
    }

    public PromptPanel(DatabaseService databaseService)
    {
        _databaseService = databaseService;
        InitializeComponent();
        LoadPrompts();
    }

    private Window? OwnerWindow => TopLevel.GetTopLevel(this) as Window;

    public void DisposeView()
    {
        PromptItemsControl.ItemsSource = null;
        Content = null;
    }

    private async void AddPromptButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_databaseService is null || OwnerWindow is not { } owner)
        {
            return;
        }

        var dialog = new PromptDialog();
        var content = await dialog.ShowDialog<string?>(owner);
        if (content is null)
        {
            return;
        }

        _databaseService.AddPrompt(new PromptItem { Content = content });
        LoadPrompts();
    }

    private async void EditPromptButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_databaseService is null || sender is not Control { DataContext: PromptItem prompt } || OwnerWindow is not { } owner)
        {
            return;
        }

        var dialog = new PromptDialog(prompt.Content);
        var content = await dialog.ShowDialog<string?>(owner);
        if (content is null)
        {
            return;
        }

        prompt.Content = content;
        _databaseService.UpdatePrompt(prompt);
        LoadPrompts();
    }

    private async void DeletePromptButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_databaseService is null || sender is not Control { DataContext: PromptItem prompt } || OwnerWindow is not { } owner)
        {
            return;
        }

        var confirmed = await DialogService.ConfirmAsync(owner, "删除确认", "确认删除这条 Prompt 吗？");
        if (!confirmed)
        {
            return;
        }

        _databaseService.DeletePrompt(prompt.Id);
        LoadPrompts();
    }

    private async void CopyPromptButton_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: PromptItem prompt } || OwnerWindow is not { } owner)
        {
            return;
        }

        await ClipboardService.CopyTextAsync(owner, prompt.Content);
    }

    private void LoadPrompts()
    {
        if (_databaseService is null)
        {
            return;
        }

        var prompts = _databaseService.GetPrompts();
        PromptItemsControl.ItemsSource = prompts;
        EmptyPromptTextBlock.IsVisible = prompts.Count == 0;
    }
}
