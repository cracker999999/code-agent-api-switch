using APISwitch.Models;
using APISwitch.UI.Services;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;

namespace APISwitch.UI.Views;

public partial class SessionWindow : Window
{
    private SessionView? _view;
    // 保留私有字段与转发方法，兼容内存回收测试通过反射验证防抖、位图释放与详情渲染清理。
    private Dictionary<string, Bitmap>? _messageImages;
    private SearchDebouncer? _searchDebouncer;

    public SessionWindow() : this(null)
    {
    }

    public SessionWindow(string? initialProviderId)
    {
        InitializeComponent();
        _view = new SessionView(initialProviderId)
        {
            Margin = new Thickness(16)
        };
        _messageImages = _view.MessageImages;
        _searchDebouncer = _view.SearchDebouncer;
        Content = _view;

        // Avalonia 在 InitializeComponent 后已封口原 NameScope，重建一个以暴露内嵌控件给 FindControl。
        var scope = new NameScope();
        scope.Register("SessionCountTextBlock", _view.SessionCountTextBlock);
        scope.Register("SessionGroupsItemsControl", _view.SessionGroupsItemsControl);
        scope.Register("MessagesItemsControl", _view.MessagesItemsControl);
        scope.Complete();
        NameScope.SetNameScope(this, scope);
    }

    public void ShowAndActivate()
    {
        if (!IsVisible)
        {
            Show();
        }

        WindowState = WindowState.Normal;
        Activate();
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
