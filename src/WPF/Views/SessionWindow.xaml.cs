using System.Windows;
using APISwitch.Models;
using WPF.Services;

namespace WPF.Views;

public partial class SessionWindow : Window
{
    private SessionView? _view;
    // 保留私有字段与转发方法，兼容内存回收测试通过反射验证防抖与详情渲染清理。
    private SearchDebouncer? _searchDebouncer;

    public SessionWindow(string? initialProviderId = null)
    {
        InitializeComponent();
        _view = new SessionView(initialProviderId)
        {
            Margin = new Thickness(16)
        };
        _searchDebouncer = _view.SearchDebouncer;
        Content = _view;

        RegisterName("SessionCountTextBlock", _view.SessionCountTextBlock);
        RegisterName("SessionListBox", _view.SessionListBox);
        RegisterName("MessagesListControl", _view.MessagesListControl);
    }

    public Task SelectProviderAsync(string providerId)
    {
        return _view?.SelectProviderAsync(providerId) ?? Task.CompletedTask;
    }

    private void ShowMessagePlaceholder(string text)
    {
        _view?.ShowMessagePlaceholder(text);
    }

    private void RenderMessages(IReadOnlyList<SessionMessage> messages)
    {
        _view?.RenderMessages(messages);
    }

    protected override void OnClosed(EventArgs e)
    {
        _view?.DisposeView();
        _view = null;
        _searchDebouncer = null;
        Content = null;
        base.OnClosed(e);
    }
}
