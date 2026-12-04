using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace APISwitch.UI.Services;

internal static class DialogService
{
    public static async Task ShowInfoAsync(Window owner, string title, string message)
    {
        var dialog = CreateMessageDialog(title, message, showCancel: false);
        await dialog.ShowDialog<bool>(owner);
    }

    public static Task ShowErrorAsync(Window owner, string title, string message)
    {
        return ShowInfoAsync(owner, title, message);
    }

    public static async Task<bool> ConfirmAsync(Window owner, string title, string message)
    {
        var dialog = CreateMessageDialog(title, message, showCancel: true);
        var result = await dialog.ShowDialog<bool>(owner);
        return result;
    }

    private static Window CreateMessageDialog(string title, string message, bool showCancel)
    {
        var okButton = new Button
        {
            Content = "确认",
            MinWidth = 78,
            Height = 32,
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(Color.Parse("#457FE4")),
            BorderBrush = new SolidColorBrush(Color.Parse("#457FE4")),
            Foreground = Brushes.White,
            FontWeight = FontWeight.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Right,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };

        var cancelButton = new Button
        {
            Content = "取消",
            MinWidth = 78,
            Height = 32,
            CornerRadius = new CornerRadius(7),
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.Parse("#E6EDF5")),
            BorderThickness = new Thickness(1),
            Foreground = new SolidColorBrush(Color.Parse("#5A677A")),
            IsVisible = showCancel,
            Margin = new Thickness(8, 0, 0, 0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children =
            {
                okButton,
                cancelButton
            }
        };

        var panel = new StackPanel
        {
            Spacing = 16,
            Margin = new Thickness(22, 20),
            Children =
            {
                new SelectableTextBlock
                {
                    Text = message,
                    FontSize = 13,
                    Foreground = new SolidColorBrush(Color.Parse("#1A2332")),
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 440
                },
                buttons
            }
        };

        var dialog = new Window
        {
            Title = title,
            Width = 500,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            Background = new SolidColorBrush(Color.Parse("#F5F7FB")),
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = panel
        };

        okButton.Click += (_, _) => dialog.Close(true);
        cancelButton.Click += (_, _) => dialog.Close(false);

        return dialog;
    }
}
