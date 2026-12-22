using System.IO;
using APISwitch.UI.Services;
using APISwitch.Models;
using APISwitch.Services;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Styling;

namespace APISwitch.UI.Views;

public partial class SessionView : UserControl
{
    private readonly SessionService _sessionService = new();
    private readonly CancellationTokenSource _viewCancellation = new();
    private readonly Dictionary<string, Bitmap> _messageImages = new(StringComparer.Ordinal);

    private string _currentProviderId = SessionService.ProviderCodex;
    private SessionMeta? _selectedSession;
    private int _reloadSessionsVersion;
    private int _loadMessagesVersion;
    private ListBox? _selectedGroupListBox;
    private bool _isSwitchingSelection;
    private List<SessionListItem> _allSessionItems = [];
    private int _allSubagentCount;
    private string _searchKeyword = string.Empty;
    private readonly SearchDebouncer _searchDebouncer;
    private readonly Geometry _collapsedChevronGeometry;
    private readonly Geometry _expandedChevronGeometry;
    private bool _isDisposed;

    public SessionView() : this(null)
    {
    }

    public SessionView(string? initialProviderId)
    {
        _currentProviderId = SessionService.NormalizeProviderId(initialProviderId);
        InitializeComponent();
        // 将 GithubLike 置于 UserControl.Styles 最前面作为底盘，确保 axaml 中的晴空冰川覆盖样式生效，
        // 避免挂在 MarkdownScrollViewer 自身时以子级高优先级压死外层自定义样式。
        Styles.Insert(0, Markdown.Avalonia.MarkdownStyle.GithubLike);
        _collapsedChevronGeometry = (Geometry)Resources["ChevronRightGeometry"]!;
        _expandedChevronGeometry = (Geometry)Resources["ChevronDownGeometry"]!;
        // 使用 FuncDataTemplate 在虚拟化面板 Measure 阶段同步生成真实控件，避免 0 高触发全量实例化。
        MessagesItemsControl.ItemTemplate = new FuncDataTemplate<object>((item, _) => CreateMessageItemControl(item));

        // 关键字变化后当前选中项可能已被过滤掉，先清空详情面板再刷新列表。
        _searchDebouncer = new SearchDebouncer(() =>
        {
            ClearSelectedSessionForSearch();
            ApplySearchFilter();
        });

        UpdateTabButtons();
        _ = ReloadSessionsAsync();
    }

    private Window? OwnerWindow => TopLevel.GetTopLevel(this) as Window;

    public void DisposeView()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        // 先让异步结果失效，再断开控件和数据引用，避免关闭或切页后重新构建详情。
        _loadMessagesVersion++;
        _reloadSessionsVersion++;
        _viewCancellation.Cancel();
        _searchDebouncer.Cancel();
        SessionGroupsItemsControl.ItemsSource = null;
        _selectedGroupListBox = null;
        _selectedSession = null;
        _allSessionItems = [];
        ClearMessages();
        MessagesItemsControl.ItemTemplate = null;
        Content = null;
        _viewCancellation.Dispose();
    }

    public async Task SelectProviderAsync(string providerId)
    {
        if (_viewCancellation.IsCancellationRequested)
        {
            return;
        }

        var targetProviderId = SessionService.NormalizeProviderId(providerId);
        if (string.Equals(_currentProviderId, targetProviderId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _currentProviderId = targetProviderId;
        UpdateTabButtons();
        await ReloadSessionsAsync();
    }

    private async void CodexTabButton_Click(object? sender, RoutedEventArgs e)
    {
        if (SessionService.IsCodex(_currentProviderId))
        {
            return;
        }

        _currentProviderId = SessionService.ProviderCodex;
        UpdateTabButtons();
        await ReloadSessionsAsync();
    }

    private async void ClaudeTabButton_Click(object? sender, RoutedEventArgs e)
    {
        if (SessionService.IsClaude(_currentProviderId))
        {
            return;
        }

        _currentProviderId = SessionService.ProviderClaude;
        UpdateTabButtons();
        await ReloadSessionsAsync();
    }

    private async void GrokTabButton_Click(object? sender, RoutedEventArgs e)
    {
        if (SessionService.IsGrok(_currentProviderId))
        {
            return;
        }

        _currentProviderId = SessionService.ProviderGrok;
        UpdateTabButtons();
        await ReloadSessionsAsync();
    }

    private async void SessionGroupListBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_viewCancellation.IsCancellationRequested || sender is not ListBox listBox)
        {
            return;
        }

        if (listBox.SelectedItem is not SessionListItem item)
        {
            if (_isSwitchingSelection)
            {
                return;
            }

            if (_selectedGroupListBox is not null && !ReferenceEquals(_selectedGroupListBox, listBox))
            {
                return;
            }

            _selectedGroupListBox = null;
            _selectedSession = null;
            _loadMessagesVersion++;
            ResetDetailPanel();
            return;
        }

        if (_selectedGroupListBox is not null && !ReferenceEquals(_selectedGroupListBox, listBox))
        {
            _isSwitchingSelection = true;
            _selectedGroupListBox.SelectedItem = null;
            _isSwitchingSelection = false;
        }

        _selectedGroupListBox = listBox;

        _selectedSession = item.Session;
        SessionTitleTextBlock.Text = item.Title;
        UpdateSessionIdDisplay(_selectedSession.SessionId);
        SessionProjectPathButton.Content = _selectedSession.ProjectDir;
        SessionProjectPathButton.IsVisible = !string.IsNullOrWhiteSpace(_selectedSession.ProjectDir);
        SessionActionPanel.IsVisible = true;
        CleanSessionButton.IsVisible = SessionService.IsCodex(_selectedSession.ProviderId);
        ShowMessagePlaceholder("加载中...");

        var currentVersion = ++_loadMessagesVersion;
        var selectedSession = item.Session;
        var cancellationToken = _viewCancellation.Token;
        List<SessionMessage> messages;

        try
        {
            messages = await Task.Run(() => _sessionService.LoadMessages(
                selectedSession.ProviderId, selectedSession.SourcePath, cancellationToken), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            if (currentVersion != _loadMessagesVersion)
            {
                return;
            }

            if (OwnerWindow is { } owner)
            {
                await DialogService.ShowErrorAsync(owner, "错误", $"加载会话失败：{ex.Message}");
            }

            ShowMessagePlaceholder("加载失败");
            return;
        }

        if (currentVersion != _loadMessagesVersion)
        {
            return;
        }

        RenderMessages(messages);
    }

    private void SubagentToggleButton_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton toggleButton || toggleButton.DataContext is not SessionListItem item)
        {
            return;
        }

        var isExpanded = toggleButton.IsChecked == true;
        item.SetExpanded(isExpanded);
        if (!isExpanded &&
            _selectedGroupListBox?.SelectedItem is SessionListItem selectedItem &&
            item.ContainsDescendant(selectedItem))
        {
            _selectedGroupListBox.SelectedItem = item;
        }

        e.Handled = true;
    }

    private async void CleanSessionButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_selectedSession is not { } selectedSession || !SessionService.IsCodex(selectedSession.ProviderId) || OwnerWindow is not { } owner)
        {
            return;
        }

        SessionActionPanel.IsEnabled = false;
        try
        {
            var (removedRecords, backupPath) = await Task.Run(() =>
                _sessionService.CleanSession(selectedSession.ProviderId, selectedSession.SourcePath));
            var message = removedRecords == 0
                ? "该会话没有需要清洗的加密记录。"
                : $"已清洗 {removedRecords} 条加密记录。\n原文件备份：{backupPath}";
            await DialogService.ShowInfoAsync(owner, "清洗会话", message);
        }
        catch (Exception ex)
        {
            await DialogService.ShowErrorAsync(owner, "错误", $"清洗会话失败：{ex.Message}");
        }
        finally
        {
            SessionActionPanel.IsEnabled = true;
        }
    }

    private async void DeleteSessionButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_selectedSession is null || OwnerWindow is not { } owner)
        {
            return;
        }

        var selectedSession = _selectedSession;
        var trashName = OperatingSystem.IsMacOS() ? "废纸篓" : "回收站";
        var confirmationMessage = SessionService.IsCodex(selectedSession.ProviderId)
            ? $"确认将会话“{selectedSession.Title}”及其所有子代理、清洗备份移入{trashName}吗？"
            : $"确认将会话“{selectedSession.Title}”移入{trashName}吗？";
        var confirmed = await DialogService.ConfirmAsync(owner, "删除确认", confirmationMessage);
        if (!confirmed)
        {
            return;
        }

        try
        {
            await Task.Run(() => _sessionService.DeleteSession(
                selectedSession.ProviderId,
                selectedSession.SessionId,
                selectedSession.SourcePath));
        }
        catch (Exception ex)
        {
            await DialogService.ShowErrorAsync(owner, "错误", $"删除会话失败：{ex.Message}");
            return;
        }

        _selectedSession = null;
        _loadMessagesVersion++;
        await ReloadSessionsAsync(preserveExpandedGroups: true);
        ResetDetailPanel();
    }

    private async void ResumeSessionButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_selectedSession is null || OwnerWindow is not { } owner)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_selectedSession.SessionId))
        {
            await DialogService.ShowErrorAsync(owner, "错误", "当前会话没有可用的 Session ID，无法恢复。");
            return;
        }

        // 交互式 CLI 必须在独立终端里运行，否则用户看不到输入输出。
        var (command, workingDirectory) = SessionService.BuildResumeCommand(_selectedSession);
        var tabColor = SessionService.IsClaude(_selectedSession.ProviderId)
            ? "#D97757"
            : SessionService.IsCodex(_selectedSession.ProviderId) ? "#7A9DFF" : null;
        var result = ShellLauncher.OpenTerminalCommand(command, workingDirectory, tabColor);
        if (result.Status == OpenTerminalStatus.Ok)
        {
            return;
        }

        await DialogService.ShowErrorAsync(owner, "错误", $"恢复会话失败：{result.ErrorMessage}");
    }

    private async void SessionProjectPathButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_selectedSession is null || string.IsNullOrWhiteSpace(_selectedSession.ProjectDir))
        {
            return;
        }

        await OpenDirectoryWithDialogAsync(_selectedSession.ProjectDir.Trim(), "目录不存在或无法访问", "打开目录失败");
    }

    private async void SessionIdTextBlock_Tapped(object? sender, TappedEventArgs e)
    {
        if (_selectedSession is null || string.IsNullOrWhiteSpace(_selectedSession.SourcePath))
        {
            return;
        }

        // 会话文件可能被删除或移动，只要父目录仍存在，就打开文件所在文件夹。
        var sessionFileDirectory = Path.GetDirectoryName(_selectedSession.SourcePath.Trim());
        await OpenDirectoryWithDialogAsync(sessionFileDirectory, "会话文件目录不存在或无法访问", "打开会话文件目录失败",
            selectFilePath: _selectedSession.SourcePath.Trim());
    }

    private async Task OpenDirectoryWithDialogAsync(string? directory, string notFoundMessage, string failurePrefix, string? selectFilePath = null)
    {
        var result = ShellLauncher.OpenDirectory(directory, selectFilePath);
        if (OwnerWindow is not { } owner)
        {
            return;
        }

        switch (result.Status)
        {
            case OpenDirectoryStatus.NotFound:
                await DialogService.ShowInfoAsync(owner, "提示", notFoundMessage);
                break;
            case OpenDirectoryStatus.Failed:
                await DialogService.ShowErrorAsync(owner, "错误", $"{failurePrefix}：{result.ErrorMessage}");
                break;
        }
    }

    private async Task ReloadSessionsAsync(bool preserveExpandedGroups = false)
    {
        if (_viewCancellation.IsCancellationRequested)
        {
            return;
        }

        // 删除会话后重载时，先记下当前已展开的项目分组，避免列表重建后全部收起。
        HashSet<string>? expandedGroups = preserveExpandedGroups &&
            SessionGroupsItemsControl.ItemsSource is IEnumerable<SessionGroupItem> currentGroups
                ? currentGroups
                    .Where(group => group.IsExpanded)
                    .Select(group => group.GroupName)
                    .ToHashSet(StringComparer.Ordinal)
                : null;

        var reloadVersion = ++_reloadSessionsVersion;
        var cancellationToken = _viewCancellation.Token;
        var targetProviderId = _currentProviderId;

        _selectedSession = null;
        _loadMessagesVersion++;
        _selectedGroupListBox = null;

        SessionGroupsItemsControl.ItemsSource = Array.Empty<SessionGroupItem>();
        _allSessionItems = [];
        _allSubagentCount = 0;
        SessionCountTextBlock.Text = "会话列表（加载中...）";
        SessionEmptyTextBlock.IsVisible = false;
        ResetDetailPanel();

        List<SessionListItem> items;
        int subagentCount;

        try
        {
            (items, subagentCount) = await Task.Run(() =>
            {
                var scannedSessions = SessionService.IsCodex(targetProviderId)
                    ? _sessionService.ScanCodexSessions(cancellationToken)
                    : SessionService.IsClaude(targetProviderId)
                        ? _sessionService.ScanClaudeSessions(cancellationToken)
                        : _sessionService.ScanGrokSessions(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                return SessionListBuilder.BuildItems(targetProviderId, scannedSessions);
            }, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            if (reloadVersion != _reloadSessionsVersion ||
                !string.Equals(_currentProviderId, targetProviderId, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (OwnerWindow is { } owner)
            {
                await DialogService.ShowErrorAsync(owner, "错误", $"扫描会话失败：{ex.Message}");
            }

            items = new List<SessionListItem>();
            subagentCount = 0;
        }

        if (reloadVersion != _reloadSessionsVersion ||
            !string.Equals(_currentProviderId, targetProviderId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _allSessionItems = items;
        _allSubagentCount = subagentCount;
        ApplySearchFilter(expandedGroups);
    }

    private void SessionSearchTextBox_TextChanged(object? sender, TextChangedEventArgs e)
    {
        if (sender is not TextBox textBox)
        {
            return;
        }

        var newKeyword = textBox.Text ?? string.Empty;
        if (newKeyword == _searchKeyword)
        {
            return;
        }

        _searchKeyword = newKeyword;
        // 输入停顿后再过滤并重置详情面板，避免输入法拼写期逐字重建列表。
        _searchDebouncer.Restart();
    }

    private void ApplySearchFilter(IReadOnlySet<string>? expandedGroups = null)
    {
        // 已同步到最新关键字，取消待触发的防抖过滤，避免重复刷新列表。
        _searchDebouncer.Cancel();

        var isSearchActive = !string.IsNullOrWhiteSpace(_searchKeyword);
        var filteredItems = SessionListBuilder.FilterItems(_allSessionItems, _searchKeyword);
        var subagentCount = isSearchActive
            ? filteredItems.Count(item => item.Session.IsSubagent)
            : _allSubagentCount;

        SessionGroupsItemsControl.ItemsSource = BuildSessionGroups(filteredItems, isSearchActive, expandedGroups);
        SessionCountTextBlock.Text = SessionListBuilder.BuildCountText(filteredItems.Count, subagentCount);
        SessionEmptyTextBlock.Text = isSearchActive ? "未找到匹配会话" : "暂无会话";
        SessionEmptyTextBlock.IsVisible = filteredItems.Count == 0;
    }

    private void ClearSelectedSessionForSearch()
    {
        _loadMessagesVersion++;
        _isSwitchingSelection = true;
        if (_selectedGroupListBox is not null)
        {
            _selectedGroupListBox.SelectedItem = null;
        }

        _isSwitchingSelection = false;
        _selectedGroupListBox = null;
        _selectedSession = null;
        ResetDetailPanel();
    }

    private void ResetDetailPanel()
    {
        SessionTitleTextBlock.Text = "请选择左侧会话";
        UpdateSessionIdDisplay(null);
        SessionProjectPathButton.Content = string.Empty;
        SessionProjectPathButton.IsVisible = false;
        SessionActionPanel.IsVisible = false;
        ShowMessagePlaceholder("选中会话后查看聊天详情");
    }

    private void UpdateSessionIdDisplay(string? sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            SessionIdTextBlock.Text = string.Empty;
            SessionIdTextBlock.IsVisible = false;
            return;
        }

        SessionIdTextBlock.Text = sessionId;
        SessionIdTextBlock.IsVisible = true;
    }

    internal void ShowMessagePlaceholder(string text)
    {
        if (_viewCancellation.IsCancellationRequested)
        {
            return;
        }

        ClearMessages();
        MessagesItemsControl.ItemsSource = new object[] { text };
    }

    internal void RenderMessages(IReadOnlyList<SessionMessage> messages)
    {
        ClearMessages();

        if (messages.Count == 0)
        {
            ShowMessagePlaceholder("暂无消息");
            return;
        }

        MessagesItemsControl.ItemsSource = SessionMessageViewBuilder.Build(_selectedSession?.ProviderId, messages);
        MessagesScrollViewer.ScrollToHome();
    }

    private Control CreateMessageItemControl(object? item) => item switch
    {
        string placeholder => CreateSelectableTextElement(placeholder, 13, CreateBrush("#8A97AA"), textWrapping: TextWrapping.Wrap),
        BubbleMessageView bubble => CreateBubbleMessageElement(bubble),
        ErrorMessageView error => CreateErrorMessageElement(error),
        CollapsedMessageView collapsed => CreateCollapsedMessageElement(collapsed),
        PlanMessageView plan => new ContentControl { Content = plan, HorizontalContentAlignment = HorizontalAlignment.Stretch },
        _ => new Panel()
    };

    private Control CreateBubbleMessageElement(BubbleMessageView view)
    {
        var isUser = view.IsUser;
        var bubble = new Border
        {
            Background = isUser ? UserBubbleGradientBrush : CreateBrush("#F7F9FC"),
            BorderBrush = isUser ? CreateBrush("#C3DBFA") : CreateBrush("#E6EDF5"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(13, 10, 13, 10),
            Margin = new Thickness(0, 0, 0, 10),
            HorizontalAlignment = isUser ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            MaxWidth = 540
        };

        var container = new StackPanel
        {
            Spacing = 5
        };

        var header = new Grid
        {
            Margin = new Thickness(0, 0, 0, 2)
        };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var roleText = CreateSelectableTextElement(
            view.Title,
            11.5,
            isUser ? CreateBrush("#3166C4") : CreateBrush("#5A677A"),
            FontWeight.SemiBold);
        header.Children.Add(roleText);

        AddTimestampToHeader(header, view, CreateBrush(isUser ? "#476287" : "#8A97AA"), 1);

        container.Children.Add(header);

        foreach (var imageDataUrl in view.ImageDataUrls)
        {
            var imageElement = CreateImageElementFromDataUrl(imageDataUrl);
            if (imageElement is not null)
            {
                container.Children.Add(imageElement);
            }
        }

        if (view.HasContent)
        {
            var body = view.IsMarkdown
                ? CreateMarkdownElement(view.Content)
                : CreateSelectableTextElement(
                    view.Content,
                    13,
                    isUser ? CreateBrush("#15253E") : CreateBrush("#1A2332"),
                    textWrapping: TextWrapping.Wrap);
            if (view.FullContent is { } fullContent && body is SelectableTextBlock text)
            {
                var copy = new MenuItem { Header = "复制" };
                copy.Click += (_, _) => text.Copy();
                var selectAll = new MenuItem { Header = "全选" };
                selectAll.Click += (_, _) => text.SelectAll();
                body.ContextMenu = new ContextMenu
                {
                    Items = { copy, selectAll, new Separator(), CreateCopyTextMenuItem("复制全文", fullContent) }
                };
            }

            container.Children.Add(body);
        }

        bubble.Child = container;
        return bubble;
    }

    private Control CreateMarkdownElement(string content)
    {
        var viewer = new Markdown.Avalonia.MarkdownScrollViewer
        {
            Engine = new Markdown.Avalonia.Markdown
            {
                HyperlinkCommand = new MarkdownLinkCommand(ex =>
                {
                    if (OwnerWindow is { } owner)
                    {
                        _ = DialogService.ShowErrorAsync(owner, "错误", $"打开链接失败：{ex.Message}");
                    }
                })
            },
            // 传入空 Styles 禁用内置默认主题，统一走 SessionView.Styles 中的 GithubLike + 晴空冰川覆盖样式。
            MarkdownStyle = new Styles(),
            SelectionBrush = CreateBrush("#BBD6FB"),
            SelectionEnabled = true,
            Markdown = SessionMessageViewBuilder.PrepareMarkdownForRendering(content)
        };
        viewer.ContextMenu = new ContextMenu { Items = { CreateCopyTextMenuItem("复制原始markdown", content) } };
        TextElement.SetFontSize(viewer, 13);
        TextElement.SetForeground(viewer, CreateBrush("#1A2332"));
        return viewer;
    }

    private MenuItem CreateCopyTextMenuItem(string header, string content)
    {
        var menuItem = new MenuItem { Header = header };
        menuItem.Click += async (_, _) =>
        {
            if (OwnerWindow is { } owner)
            {
                await ClipboardService.CopyTextAsync(owner, content);
            }
        };
        return menuItem;
    }

    private static Control CreateErrorMessageElement(ErrorMessageView view)
    {
        var bubble = new Border
        {
            Background = CreateBrush("#FEF2F3"),
            BorderBrush = CreateBrush("#F9CFD3"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 0, 0, 10),
            HorizontalAlignment = HorizontalAlignment.Left,
            MaxWidth = 540
        };

        var container = new StackPanel { Spacing = 5 };
        var header = new Grid { Margin = new Thickness(0, 0, 0, 2) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        header.Children.Add(CreateSelectableTextElement(view.Title, 12, CreateBrush("#D94854"), FontWeight.SemiBold));
        AddTimestampToHeader(header, view, CreateBrush("#D94854"), 1);

        container.Children.Add(header);
        container.Children.Add(CreateSelectableTextElement(view.Content, 12.5, CreateBrush("#9F2C36"), textWrapping: TextWrapping.Wrap));

        bubble.Child = container;
        return bubble;
    }

    private Control CreateCollapsedMessageElement(CollapsedMessageView view)
    {
        var root = new StackPanel
        {
            Margin = new Thickness(0, 0, 0, 10),
            HorizontalAlignment = view.IsUser ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            Spacing = 0
        };

        var chevronPath = new global::Avalonia.Controls.Shapes.Path
        {
            Data = _collapsedChevronGeometry,
            StrokeThickness = 1.5,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            Width = 10,
            Height = 10,
            Margin = new Thickness(0, 0, 5, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        chevronPath.Classes.Add("chevron-icon");

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        header.Children.Add(chevronPath);

        var titleText = CreateSelectableTextElement(view.Title, 12, CreateBrush("#325484"), FontWeight.SemiBold);
        Grid.SetColumn(titleText, 1);
        header.Children.Add(titleText);

        AddTimestampToHeader(header, view, CreateBrush("#8A97AA"), 2, new Thickness(8, 0, 0, 0));

        var headerButton = new Border
        {
            HorizontalAlignment = root.HorizontalAlignment,
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = header
        };
        headerButton.Classes.Add("collapsed-msg-header");

        Border? contentBorder = null;
        void EnsureContent()
        {
            if (contentBorder is not null)
            {
                return;
            }

            var content = new StackPanel();
            foreach (var imageDataUrl in view.ImageDataUrls)
            {
                if (CreateImageElementFromDataUrl(imageDataUrl) is { } image)
                {
                    content.Children.Add(image);
                }
            }

            content.Children.Add(CreateSelectableTextElement(view.Content, 12, CreateBrush("#325484"), textWrapping: TextWrapping.Wrap));
            contentBorder = new Border
            {
                Background = CreateBrush("#F2F6FC"),
                BorderBrush = CreateBrush("#DCE8F9"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 8, 10, 8),
                Child = content,
                Margin = new Thickness(0, 4, 0, 0)
            };
            root.Children.Add(contentBorder);
        }

        root.Children.Add(headerButton);

        // 未展开时不创建超长文本控件，避免首屏与窗口 resize 时参与布局。
        if (view.IsExpanded)
        {
            chevronPath.Data = _expandedChevronGeometry;
            EnsureContent();
        }

        headerButton.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(headerButton).Properties.IsLeftButtonPressed)
            {
                return;
            }

            view.IsExpanded = !view.IsExpanded;
            if (view.IsExpanded)
            {
                EnsureContent();
            }

            if (contentBorder is not null)
            {
                contentBorder.IsVisible = view.IsExpanded;
            }

            chevronPath.Data = view.IsExpanded ? _expandedChevronGeometry : _collapsedChevronGeometry;
        };

        return root;
    }

    private static void AddTimestampToHeader(
        Grid header,
        SessionMessageView view,
        IBrush foreground,
        int column,
        Thickness? margin = null)
    {
        if (!view.HasTimestamp)
        {
            return;
        }

        var timeText = CreateSelectableTextElement(view.TimestampText, 11.5, foreground);
        if (margin.HasValue)
        {
            timeText.Margin = margin.Value;
        }

        Grid.SetColumn(timeText, column);
        header.Children.Add(timeText);
    }

    private static Control CreateSelectableTextElement(
        string text,
        double fontSize,
        IBrush foreground,
        FontWeight? fontWeight = null,
        TextWrapping textWrapping = TextWrapping.NoWrap)
    {
        var textBlock = new SelectableTextBlock
        {
            Text = text,
            FontSize = fontSize,
            Foreground = foreground,
            TextWrapping = textWrapping,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        if (fontWeight.HasValue)
        {
            textBlock.FontWeight = fontWeight.Value;
        }

        return textBlock;
    }

    private void ClearMessages()
    {
        MessagesItemsControl.ItemsSource = null;
        // Bitmap 持有原生像素内存，移除控件后应立即释放。
        foreach (var image in _messageImages.Values)
        {
            image.Dispose();
        }

        _messageImages.Clear();
    }

    private Control? CreateImageElementFromDataUrl(string imageDataUrl)
    {
        if (!ImageDataUrlDecoder.TryDecode(imageDataUrl, out var imageBytes, out var fileExtension))
        {
            return null;
        }

        if (!_messageImages.TryGetValue(imageDataUrl, out var image))
        {
            image = DecodeImage(imageBytes);
            if (image is null)
            {
                return null;
            }

            _messageImages[imageDataUrl] = image;
        }

        var imageControl = new Image
        {
            Source = image,
            Stretch = Stretch.Uniform,
            MaxWidth = 420,
            MaxHeight = 320,
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        ToolTip.SetTip(imageControl, "双击查看原图，右键另存为");

        var saveAsMenuItem = new MenuItem { Header = "另存为..." };
        saveAsMenuItem.Click += async (_, _) => await SaveImageAsAsync(imageControl, imageBytes, fileExtension);
        imageControl.ContextMenu = new ContextMenu { Items = { saveAsMenuItem } };

        imageControl.PointerPressed += (_, e) =>
        {
            if (e.ClickCount != 2)
            {
                return;
            }

            ShowOriginalImageWindow(imageBytes, imageControl);
            e.Handled = true;
        };

        return new Border
        {
            Margin = new Thickness(0, 0, 0, 8),
            CornerRadius = new CornerRadius(6),
            ClipToBounds = true,
            Child = imageControl
        };
    }

    private static void ShowOriginalImageWindow(byte[] imageBytes, Control sourceElement)
    {
        // 预览拥有独立位图，切换会话释放详情图片时仍能继续查看原图。
        var image = DecodeImage(imageBytes);
        if (image is null)
        {
            return;
        }

        var previewImage = new Image
        {
            Source = image,
            Stretch = Stretch.None,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };

        var scrollViewer = new ScrollViewer
        {
            Content = previewImage,
            Background = CreateBrush("#111827"),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };

        var windowSize = GetOriginalImageWindowSize(image);
        var owner = TopLevel.GetTopLevel(sourceElement) as Window;
        var window = new Window
        {
            Title = "图片预览",
            Width = windowSize.Width,
            Height = windowSize.Height,
            MinWidth = 320,
            MinHeight = 240,
            Content = scrollViewer,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner
        };

        window.Closed += (_, _) =>
        {
            previewImage.Source = null;
            window.Content = null;
            image.Dispose();
        };

        if (owner is null)
        {
            window.Show();
            return;
        }

        window.Show(owner);
    }

    private static Size GetOriginalImageWindowSize(Bitmap image)
    {
        var windowWidth = Math.Clamp(image.PixelSize.Width + 40, 320, 1200);
        var windowHeight = Math.Clamp(image.PixelSize.Height + 70, 240, 800);
        return new Size(windowWidth, windowHeight);
    }

    private static async Task SaveImageAsAsync(Control sourceElement, byte[] imageBytes, string fileExtension)
    {
        var owner = (Window)TopLevel.GetTopLevel(sourceElement)!;
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "图片另存为",
            SuggestedFileName = $"image_{DateTime.Now:yyyyMMdd_HHmmss}.{fileExtension}",
            DefaultExtension = fileExtension,
            ShowOverwritePrompt = true,
            FileTypeChoices =
            [
                new FilePickerFileType($"{fileExtension.ToUpperInvariant()} 图片") { Patterns = [$"*.{fileExtension}"] }
            ]
        });
        if (file is null)
        {
            return;
        }

        try
        {
            await using var stream = await file.OpenWriteAsync();
            await stream.WriteAsync(imageBytes);
        }
        catch (Exception ex)
        {
            await DialogService.ShowErrorAsync(owner, "错误", $"保存图片失败：{ex.Message}");
        }
    }

    private static Bitmap? DecodeImage(byte[] imageBytes)
    {
        try
        {
            using var stream = new MemoryStream(imageBytes);
            return new Bitmap(stream);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static List<SessionGroupItem> BuildSessionGroups(
        IReadOnlyList<SessionListItem> items,
        bool isExpanded,
        IReadOnlySet<string>? expandedGroups = null)
    {
        return items
            .GroupBy(item => item.ProjectGroupName)
            .Select(group => new SessionGroupItem(group.Key, group.ToList())
            {
                IsExpanded = isExpanded || (expandedGroups?.Contains(group.Key) ?? false)
            })
            .ToList();
    }

    private void UpdateTabButtons()
    {
        SetTabButtonSelectedState(CodexTabButton, SessionService.IsCodex(_currentProviderId));
        SetTabButtonSelectedState(ClaudeTabButton, SessionService.IsClaude(_currentProviderId));
        SetTabButtonSelectedState(GrokTabButton, SessionService.IsGrok(_currentProviderId));
    }

    private static void SetTabButtonSelectedState(Button button, bool isSelected)
    {
        button.Classes.Set("selected", isSelected);
    }

    private static readonly IBrush UserBubbleGradientBrush = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
        GradientStops =
        {
            new GradientStop(Color.Parse("#E8F1FE"), 0),
            new GradientStop(Color.Parse("#D2E5FD"), 0.52),
            new GradientStop(Color.Parse("#B7D4FC"), 1)
        }
    };

    private static readonly Dictionary<string, IBrush> BrushCache = new(StringComparer.OrdinalIgnoreCase);

    private static IBrush CreateBrush(string hexColor)
    {
        if (BrushCache.TryGetValue(hexColor, out var cached))
        {
            return cached;
        }

        var brush = new SolidColorBrush(Color.Parse(hexColor));
        BrushCache[hexColor] = brush;
        return brush;
    }

    private sealed class SessionGroupItem
    {
        public SessionGroupItem(string groupName, List<SessionListItem> items)
        {
            GroupName = groupName;
            Items = items;
            Summary = SessionListBuilder.BuildGroupSummary(items);
        }

        public string GroupName { get; }
        public string Summary { get; }
        public List<SessionListItem> Items { get; }
        public bool IsExpanded { get; set; }
    }
}
