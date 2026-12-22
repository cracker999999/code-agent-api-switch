using System.IO;
using System.Windows.Data;
using System.Collections.ObjectModel;
using System.Runtime;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using APISwitch.Models;
using APISwitch.Services;
using WPF.Services;
using Media = System.Windows.Media;

namespace WPF.Views;

public partial class SessionView : System.Windows.Controls.UserControl
{
    private readonly SessionService _sessionService = new();
    private readonly CancellationTokenSource _viewCancellation = new();
    private string _currentProviderId = SessionService.ProviderCodex;
    private SessionMeta? _selectedSession;
    private int _reloadSessionsVersion;
    private int _loadMessagesVersion;
    private int _activeLoads;
    private double _sessionListWheelStepRemainder;
    private double _messagesWheelStepRemainder;
    private List<SessionListItem> _allSessionItems = [];
    private readonly HashSet<string> _expandedProjectGroups = new(StringComparer.Ordinal);
    private bool _isSyncingGroupExpander;
    private MdXaml.Markdown? _markdownEngine;
    private int _allSubagentCount;
    private string _searchKeyword = string.Empty;
    private readonly SearchDebouncer _searchDebouncer;
    private bool _isDisposed;

    public SessionView(string? initialProviderId = null)
    {
        _currentProviderId = SessionService.NormalizeProviderId(initialProviderId);
        InitializeComponent();
        ((SessionMessageContentConverter)Resources["SessionMessageContentConverter"]).View = this;

        // 关键字变化后当前选中项可能已被过滤掉，先清空详情面板再刷新列表。
        _searchDebouncer = new SearchDebouncer(() =>
        {
            _selectedSession = null;
            _loadMessagesVersion++;
            SessionListBox.SelectedItem = null;
            ResetDetailPanel();
            ApplySearchFilter();
        });

        UpdateTabButtons();
        _ = ReloadSessionsAsync();
    }

    private Window? OwnerWindow => Window.GetWindow(this);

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
        SessionListBox.ItemsSource = null;
        _selectedSession = null;
        _allSessionItems = [];
        _expandedProjectGroups.Clear();
        _markdownEngine = null;
        MessagesListControl.ItemsSource = null;
        Content = null;
        _viewCancellation.Dispose();
        ReleaseMemoryAfterClose();
    }

    private void ReleaseMemoryAfterClose()
    {
        if (!_viewCancellation.IsCancellationRequested || _activeLoads != 0)
        {
            return;
        }

        // 等待读取退出、关闭事件返回后再压缩大对象堆，真正归还扫描和详情留下的临时内存。
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(static () =>
        {
            GC.Collect();
            // 终结器释放渲染资源后再压缩；后台等待，避免阻塞需要调度器的 WPF 清理。
            _ = Task.Run(static () =>
            {
                GC.WaitForPendingFinalizers();
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            });
        }));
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

    private async void CodexTabButton_Click(object sender, RoutedEventArgs e)
    {
        if (SessionService.IsCodex(_currentProviderId))
        {
            return;
        }

        _currentProviderId = SessionService.ProviderCodex;
        UpdateTabButtons();
        await ReloadSessionsAsync();
    }

    private async void ClaudeTabButton_Click(object sender, RoutedEventArgs e)
    {
        if (SessionService.IsClaude(_currentProviderId))
        {
            return;
        }

        _currentProviderId = SessionService.ProviderClaude;
        UpdateTabButtons();
        await ReloadSessionsAsync();
    }

    private async void GrokTabButton_Click(object sender, RoutedEventArgs e)
    {
        if (SessionService.IsGrok(_currentProviderId))
        {
            return;
        }

        _currentProviderId = SessionService.ProviderGrok;
        UpdateTabButtons();
        await ReloadSessionsAsync();
    }

    private async void SessionListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_viewCancellation.IsCancellationRequested)
        {
            return;
        }

        if (SessionListBox.SelectedItem is not SessionListItem item)
        {
            _loadMessagesVersion++;
            _selectedSession = null;
            ResetDetailPanel();
            return;
        }

        _selectedSession = item.Session;
        SessionTitleTextBlock.Text = item.Title;
        UpdateSessionIdDisplay(_selectedSession.SessionId);
        UpdateProjectPathDisplay(_selectedSession.ProjectDir);
        SessionActionPanel.Visibility = Visibility.Visible;
        CleanSessionButton.Visibility = SessionService.IsCodex(_selectedSession.ProviderId)
            ? Visibility.Visible : Visibility.Collapsed;
        ShowMessagePlaceholder("加载中...");

        var currentVersion = ++_loadMessagesVersion;
        var selectedSession = item.Session;
        var cancellationToken = _viewCancellation.Token;
        List<SessionMessage> messages;
        _activeLoads++;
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

            DialogService.ShowError(OwnerWindow, "错误", $"加载会话失败：{ex.Message}");
            ShowMessagePlaceholder("加载失败");
            return;
        }
        finally
        {
            _activeLoads--;
            ReleaseMemoryAfterClose();
        }

        if (currentVersion != _loadMessagesVersion)
        {
            return;
        }

        RenderMessages(messages);
    }

    private void SubagentToggleButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton toggleButton || toggleButton.DataContext is not SessionListItem item)
        {
            return;
        }

        var isExpanded = toggleButton.IsChecked == true;
        item.SetExpanded(isExpanded);
        if (!isExpanded &&
            SessionListBox.SelectedItem is SessionListItem selectedItem &&
            item.ContainsDescendant(selectedItem))
        {
            SessionListBox.SelectedItem = item;
        }

        e.Handled = true;
    }

    private void SessionListBox_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        var scrollViewer = FindDescendantScrollViewer(SessionListBox);
        ApplyScaledWheel(scrollViewer, e, 0.5, ref _sessionListWheelStepRemainder);
    }

    private void MessagesScrollViewer_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        var scrollViewer = FindDescendantScrollViewer(MessagesListControl);
        ApplyScaledWheel(scrollViewer, e, 2.0, ref _messagesWheelStepRemainder);
    }

    private async void CleanSessionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedSession is not { } selectedSession || !SessionService.IsCodex(selectedSession.ProviderId))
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
            DialogService.ShowInfo(OwnerWindow, "清洗会话", message);
        }
        catch (Exception ex)
        {
            DialogService.ShowError(OwnerWindow, "错误", $"清洗会话失败：{ex.Message}");
        }
        finally
        {
            SessionActionPanel.IsEnabled = true;
        }
    }

    private async void DeleteSessionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedSession is null || OwnerWindow is not { } owner)
        {
            return;
        }

        var selectedSession = _selectedSession;
        var confirmationMessage = SessionService.IsCodex(selectedSession.ProviderId)
            ? $"确认将会话“{selectedSession.Title}”及其所有子代理、清洗备份移入回收站吗？"
            : $"确认将会话“{selectedSession.Title}”移入回收站吗？";
        if (!DialogService.Confirm(owner, "删除确认", confirmationMessage))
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
            DialogService.ShowError(owner, "错误", $"删除会话失败：{ex.Message}");
            return;
        }

        _selectedSession = null;
        _loadMessagesVersion++;
        await ReloadSessionsAsync(preserveExpandedGroups: true);
        ResetDetailPanel();
    }

    private void ResumeSessionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedSession is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_selectedSession.SessionId))
        {
            DialogService.ShowError(OwnerWindow, "错误", "当前会话没有可用的 Session ID，无法恢复。");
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

        DialogService.ShowError(OwnerWindow, "错误", $"恢复会话失败：{result.ErrorMessage}");
    }

    private async Task ReloadSessionsAsync(bool preserveExpandedGroups = false)
    {
        if (_viewCancellation.IsCancellationRequested)
        {
            return;
        }

        if (!preserveExpandedGroups)
        {
            _expandedProjectGroups.Clear();
        }

        var reloadVersion = ++_reloadSessionsVersion;
        var cancellationToken = _viewCancellation.Token;
        var targetProviderId = _currentProviderId;
        _selectedSession = null;
        _loadMessagesVersion++;
        SessionListBox.SelectedItem = null;
        SessionListBox.ItemsSource = null;
        _allSessionItems = [];
        _allSubagentCount = 0;
        SessionCountTextBlock.Text = "会话（加载中...）";
        SessionEmptyTextBlock.Visibility = Visibility.Collapsed;
        ResetDetailPanel();

        List<SessionListItem> items;
        int subagentCount;
        _activeLoads++;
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
            if (reloadVersion != _reloadSessionsVersion)
            {
                return;
            }

            DialogService.ShowError(OwnerWindow, "错误", $"扫描会话失败：{ex.Message}");
            items = new List<SessionListItem>();
            subagentCount = 0;
        }
        finally
        {
            _activeLoads--;
            ReleaseMemoryAfterClose();
        }

        if (reloadVersion != _reloadSessionsVersion)
        {
            return;
        }

        _allSessionItems = items;
        _allSubagentCount = subagentCount;
        ApplySearchFilter();
    }

    private void SessionSearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is not System.Windows.Controls.TextBox textBox)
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

    private void ApplySearchFilter()
    {
        // 已同步到最新关键字，取消待触发的防抖过滤，避免重复刷新列表。
        _searchDebouncer.Cancel();

        var isSearchActive = !string.IsNullOrWhiteSpace(_searchKeyword);
        var filteredItems = SessionListBuilder.FilterItems(_allSessionItems, _searchKeyword);
        var subagentCount = isSearchActive
            ? filteredItems.Count(item => item.Session.IsSubagent)
            : _allSubagentCount;

        var groupedView = CollectionViewSource.GetDefaultView(filteredItems);
        groupedView.GroupDescriptions.Clear();
        groupedView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(SessionListItem.ProjectGroupName)));

        SessionListBox.ItemsSource = groupedView;
        SessionCountTextBlock.Text = SessionListBuilder.BuildCountText(filteredItems.Count, subagentCount);
        SessionEmptyTextBlock.Text = isSearchActive ? "未找到匹配会话" : "暂无会话";
        SessionEmptyTextBlock.Visibility = filteredItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void GroupExpander_Loaded(object sender, RoutedEventArgs e)
    {
        SyncGroupExpanderState(sender);
    }

    private void GroupExpander_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        SyncGroupExpanderState(sender);
    }

    private void SyncGroupExpanderState(object sender)
    {
        if (sender is not Expander { DataContext: CollectionViewGroup { Name: string groupName } } expander)
        {
            return;
        }

        // 搜索时默认展开全部匹配分组；非搜索时恢复已展开的项目分组（如删除会话后重载或容器虚拟化复用）。
        var shouldExpand = !string.IsNullOrWhiteSpace(_searchKeyword) || _expandedProjectGroups.Contains(groupName);
        _isSyncingGroupExpander = true;
        try
        {
            expander.IsExpanded = shouldExpand;
        }
        finally
        {
            _isSyncingGroupExpander = false;
        }
    }

    private void GroupExpander_ExpandedChanged(object sender, RoutedEventArgs e)
    {
        // 搜索态自动展开和程序同步不覆盖用户手动的展开记忆。
        if (_isSyncingGroupExpander ||
            !ReferenceEquals(e.OriginalSource, sender) ||
            !string.IsNullOrWhiteSpace(_searchKeyword) ||
            sender is not Expander { DataContext: CollectionViewGroup { Name: string groupName } } expander)
        {
            return;
        }

        if (expander.IsExpanded)
        {
            _expandedProjectGroups.Add(groupName);
        }
        else
        {
            _expandedProjectGroups.Remove(groupName);
        }
    }

    private void ResetDetailPanel()
    {
        SessionTitleTextBlock.Text = "请选择左侧会话";
        UpdateSessionIdDisplay(null);
        SessionProjectPathTextBlock.Text = string.Empty;
        SessionProjectPathTextBlock.ToolTip = null;
        SessionProjectPathTextBlock.Visibility = Visibility.Collapsed;
        SessionActionPanel.Visibility = Visibility.Collapsed;
        ShowMessagePlaceholder("选中会话后查看聊天详情");
    }

    private void UpdateSessionIdDisplay(string? sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            SessionIdTextBlock.Text = string.Empty;
            SessionIdTextBlock.ToolTip = null;
            SessionIdTextBlock.Visibility = Visibility.Collapsed;
            return;
        }

        SessionIdTextBlock.Text = sessionId;
        SessionIdTextBlock.ToolTip = sessionId;
        SessionIdTextBlock.Visibility = Visibility.Visible;
    }

    private void SessionIdTextBlock_MouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (_selectedSession is null || string.IsNullOrWhiteSpace(_selectedSession.SourcePath))
        {
            return;
        }

        // 会话文件可能被删除或移动，只要父目录仍存在，就打开文件所在文件夹。
        var sessionFileDirectory = Path.GetDirectoryName(_selectedSession.SourcePath.Trim());
        OpenDirectoryWithDialog(sessionFileDirectory, "会话文件目录不存在或无法访问", "打开会话文件目录失败",
            selectFilePath: _selectedSession.SourcePath.Trim());
    }

    private void OpenDirectoryWithDialog(string? directory, string notFoundMessage, string failurePrefix, string? selectFilePath = null)
    {
        var result = ShellLauncher.OpenDirectory(directory, selectFilePath);
        switch (result.Status)
        {
            case OpenDirectoryStatus.NotFound:
                DialogService.ShowInfo(OwnerWindow, "提示", notFoundMessage);
                break;
            case OpenDirectoryStatus.Failed:
                DialogService.ShowError(OwnerWindow, "错误", $"{failurePrefix}：{result.ErrorMessage}");
                break;
        }
    }

    private void UpdateProjectPathDisplay(string? projectDir)
    {
        if (string.IsNullOrWhiteSpace(projectDir))
        {
            SessionProjectPathTextBlock.Text = string.Empty;
            SessionProjectPathTextBlock.ToolTip = null;
            SessionProjectPathTextBlock.Visibility = Visibility.Collapsed;
            return;
        }

        SessionProjectPathTextBlock.Text = projectDir;
        SessionProjectPathTextBlock.ToolTip = projectDir;
        SessionProjectPathTextBlock.Visibility = Visibility.Visible;
    }

    private void SessionProjectPathTextBlock_MouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (_selectedSession is null || string.IsNullOrWhiteSpace(_selectedSession.ProjectDir))
        {
            return;
        }

        OpenDirectoryWithDialog(_selectedSession.ProjectDir.Trim(), "目录不存在或无法访问", "打开目录失败");
    }

    internal void ShowMessagePlaceholder(string text)
    {
        if (_viewCancellation.IsCancellationRequested)
        {
            return;
        }

        MessagesListControl.ItemsSource = new ObservableCollection<string> { text };
    }

    internal void RenderMessages(IReadOnlyList<SessionMessage> messages)
    {
        if (messages.Count == 0)
        {
            ShowMessagePlaceholder("暂无消息");
            return;
        }

        // WPF 会保留不支持集合通知的 List 视图，连带使已关闭详情的整份消息无法回收。
        MessagesListControl.ItemsSource = new ObservableCollection<SessionMessageView>(
            SessionMessageViewBuilder.Build(_selectedSession?.ProviderId, messages));
        FindDescendantScrollViewer(MessagesListControl)?.ScrollToHome();
    }

    internal object? CreateMessageItemContent(object? item) => item switch
    {
        string placeholder => CreatePlaceholderElement(placeholder),
        BubbleMessageView bubble => CreateBubbleMessageElement(bubble),
        ErrorMessageView error => CreateErrorMessageElement(error),
        CollapsedMessageView collapsed => CreateCollapsedMessageElement(collapsed),
        PlanMessageView plan => plan,
        _ => null
    };

    private static FrameworkElement CreatePlaceholderElement(string text)
    {
        var placeholder = CreateSelectableTextElement(
            text,
            13,
            CreateBrush("#8A97AA"),
            textWrapping: TextWrapping.Wrap);
        placeholder.Margin = new Thickness(0, 10, 0, 0);
        return placeholder;
    }

    private FrameworkElement CreateBubbleMessageElement(BubbleMessageView view)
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
            HorizontalAlignment = isUser ? System.Windows.HorizontalAlignment.Right : System.Windows.HorizontalAlignment.Left,
            MaxWidth = 540
        };

        var container = new StackPanel();
        var header = new Grid
        {
            Margin = new Thickness(0, 0, 0, 5)
        };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var roleText = CreateSelectableTextElement(
            view.Title,
            11.5,
            isUser ? CreateBrush("#3166C4") : CreateBrush("#5A677A"),
            FontWeights.SemiBold);
        header.Children.Add(roleText);

        AddTimestampToHeader(header, view, CreateBrush(isUser ? "#476287" : "#8A97AA"));

        container.Children.Add(header);

        foreach (var imageDataUrl in view.ImageDataUrls)
        {
            var imageElement = CreateImageElementFromDataUrl(imageDataUrl);
            if (imageElement is null)
            {
                continue;
            }

            container.Children.Add(imageElement);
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
            if (view.FullContent is { } fullContent)
            {
                body.ContextMenu = CreateTextContextMenu(body, "复制全文", fullContent);
            }

            container.Children.Add(body);
        }

        bubble.Child = container;
        return bubble;
    }

    private FrameworkElement CreateMarkdownElement(string content)
    {
        _markdownEngine ??= new MdXaml.Markdown
        {
            DocumentStyle = (Style)FindResource("SessionMarkdownDocumentStyle"),
            Plugins = new MdXaml.Plugins.MdXamlPlugins(MdXaml.Plugins.SyntaxManager.Standard),
            HyperlinkCommand = new MarkdownLinkCommand(ex => DialogService.ShowError(
                OwnerWindow, "错误", $"打开链接失败：{ex.Message}"))
        };
        var document = _markdownEngine.Transform(SessionMessageViewBuilder.PrepareMarkdownForRendering(content));
        document.FontSize = 13;
        document.FontFamily = FontFamily;
        document.Foreground = CreateBrush("#1A2332");
        document.PagePadding = new Thickness(0);
        WrapCodeEditorsWithRoundedBorder(document, content);

        // Emoji 控件绑定文档时会再次扫描全文，长数字日志即使没有表情也会阻塞滚动。
        var hasEmoji = Emoji.Wpf.EmojiData.MatchOne.IsMatch(content);
        if (hasEmoji)
        {
            // WPF 原生 FlowDocument 不支持彩色 emoji 字体，用 Emoji.Wpf 替换成彩色内联并由 Emoji.Wpf.RichTextBox 保留原字符复制。
            Emoji.Wpf.FlowDocumentExtensions.SubstituteGlyphs(document);
        }

        // 使用只读富文本框保留选择、复制，并让外层会话面板负责纵向滚动。
        var textBox = hasEmoji ? new Emoji.Wpf.RichTextBox() : new System.Windows.Controls.RichTextBox();
        textBox.Document = document;
        textBox.IsReadOnly = true;
        textBox.IsReadOnlyCaretVisible = false;
        textBox.IsDocumentEnabled = true;
        textBox.IsUndoEnabled = false;
        textBox.Background = Media.Brushes.Transparent;
        textBox.BorderThickness = new Thickness(0);
        textBox.Padding = new Thickness(0);
        textBox.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        textBox.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        textBox.ContextMenu = CreateTextContextMenu(textBox, "复制原始markdown", content);
        return textBox;
    }

    private System.Windows.Controls.ContextMenu CreateTextContextMenu(FrameworkElement textBox, string header, string content) =>
        new()
        {
            Items =
            {
                new System.Windows.Controls.MenuItem { Header = "复制", Command = System.Windows.Input.ApplicationCommands.Copy, CommandTarget = textBox },
                new System.Windows.Controls.MenuItem { Header = "全选", Command = System.Windows.Input.ApplicationCommands.SelectAll, CommandTarget = textBox },
                new Separator(),
                CreateCopyTextMenuItem(header, content)
            }
        };

    private System.Windows.Controls.MenuItem CreateCopyTextMenuItem(string header, string content)
    {
        var menuItem = new System.Windows.Controls.MenuItem { Header = header };
        menuItem.Click += (_, _) =>
        {
            try
            {
                System.Windows.Clipboard.SetText(content);
            }
            catch (Exception ex)
            {
                DialogService.ShowError(OwnerWindow, "错误", $"复制失败：{ex.Message}");
            }
        };
        return menuItem;
    }

    // MdXaml 生成的 AvalonEdit TextEditor 默认无圆角，外包一层纯静态 Border 实现圆角纯白代码块。
    // WPF FlowDocument 的所有元素共享同一个 TextContainer 版本号，必须先收集再修改，禁止在枚举中改动 Child。
    private void WrapCodeEditorsWithRoundedBorder(System.Windows.Documents.FlowDocument document, string content)
    {
        var containers = new List<System.Windows.Documents.BlockUIContainer>();
        CollectCodeEditorContainers(document.Blocks, containers);

        foreach (var container in containers)
        {
            if (container.Child is not ICSharpCode.AvalonEdit.TextEditor editor)
            {
                continue;
            }

            // 代码块使用独立菜单，追加整条回复的原文复制，保留原有代码复制和全选。
            editor.ContextMenu.Items.Add(new Separator());
            editor.ContextMenu.Items.Add(CreateCopyTextMenuItem("复制原始markdown", content));
            container.Child = null;
            editor.BorderThickness = new Thickness(0);
            editor.Margin = new Thickness(0);
            editor.Padding = new Thickness(0);
            editor.Background = Media.Brushes.Transparent;
            editor.TextArea.SelectionBrush = CreateBrush("#CFE2FD");
            editor.TextArea.SelectionBorder = null;
            editor.TextArea.SelectionForeground = null;
            container.Margin = new Thickness(0, 6, 0, 8);
            container.Child = new Border
            {
                Background = CreateBrush("#FFFFFF"),
                BorderBrush = CreateBrush("#DCE6F4"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 8, 10, 8),
                Child = editor
            };
        }
    }

    private static void CollectCodeEditorContainers(
        System.Windows.Documents.BlockCollection blocks,
        List<System.Windows.Documents.BlockUIContainer> containers)
    {
        foreach (var block in blocks)
        {
            if (block is System.Windows.Documents.BlockUIContainer { Child: ICSharpCode.AvalonEdit.TextEditor } container)
            {
                containers.Add(container);
            }
            else if (block is System.Windows.Documents.Section section)
            {
                CollectCodeEditorContainers(section.Blocks, containers);
            }
            else if (block is System.Windows.Documents.List list)
            {
                foreach (var item in list.ListItems)
                {
                    CollectCodeEditorContainers(item.Blocks, containers);
                }
            }
            else if (block is System.Windows.Documents.Table table)
            {
                foreach (var group in table.RowGroups)
                {
                    foreach (var row in group.Rows)
                    {
                        foreach (var cell in row.Cells)
                        {
                            CollectCodeEditorContainers(cell.Blocks, containers);
                        }
                    }
                }
            }
        }
    }

    private static FrameworkElement CreateErrorMessageElement(ErrorMessageView view)
    {
        var bubble = new Border
        {
            Background = CreateBrush("#FEF2F3"),
            BorderBrush = CreateBrush("#F9CFD3"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 0, 0, 10),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
            MaxWidth = 540
        };

        var container = new StackPanel();
        var header = new Grid
        {
            Margin = new Thickness(0, 0, 0, 5)
        };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        header.Children.Add(CreateSelectableTextElement(
            view.Title,
            12,
            CreateBrush("#D94854"),
            FontWeights.SemiBold));

        AddTimestampToHeader(header, view, CreateBrush("#D94854"));

        container.Children.Add(header);
        container.Children.Add(CreateSelectableTextElement(
            view.Content,
            12.5,
            CreateBrush("#9F2C36"),
            textWrapping: TextWrapping.Wrap));

        bubble.Child = container;
        return bubble;
    }

    private static FrameworkElement CreateCollapsedMessageElement(CollapsedMessageView view)
    {
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        header.Children.Add(CreateSelectableTextElement(
            view.Title,
            12,
            CreateBrush("#325484"),
            FontWeights.SemiBold));

        AddTimestampToHeader(header, view, CreateBrush("#8A97AA"));

        var expander = new Expander
        {
            Header = header,
            IsExpanded = view.IsExpanded,
            Margin = new Thickness(0, 0, 0, 10),
            HorizontalAlignment = view.IsUser ? System.Windows.HorizontalAlignment.Right : System.Windows.HorizontalAlignment.Left
        };

        void EnsureContent()
        {
            if (expander.Content is not null)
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
            expander.Content = new Border
            {
                Background = CreateBrush("#F2F6FC"),
                BorderBrush = CreateBrush("#DCE8F9"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 4, 0, 0),
                Child = content
            };
        }

        // 未展开时不创建超长工具文本控件，避免首屏与窗口 resize 时参与布局。
        if (view.IsExpanded)
        {
            EnsureContent();
        }

        expander.Expanded += (_, _) =>
        {
            view.IsExpanded = true;
            EnsureContent();
        };
        expander.Collapsed += (_, _) => view.IsExpanded = false;

        return expander;
    }

    private static void AddTimestampToHeader(Grid header, SessionMessageView view, Media.Brush foreground)
    {
        if (!view.HasTimestamp)
        {
            return;
        }

        var timestampText = CreateSelectableTextElement(view.TimestampText, 11.5, foreground);
        Grid.SetColumn(timestampText, 1);
        header.Children.Add(timestampText);
    }

    private static System.Windows.Controls.TextBox CreateSelectableTextElement(
        string text,
        double fontSize,
        Media.Brush foreground,
        FontWeight? fontWeight = null,
        TextWrapping textWrapping = TextWrapping.NoWrap)
    {
        var textBox = new System.Windows.Controls.TextBox
        {
            Text = text,
            FontSize = fontSize,
            Foreground = foreground,
            Background = Media.Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            IsReadOnly = true,
            IsUndoEnabled = false,
            AcceptsReturn = true,
            TextWrapping = textWrapping,
            VerticalAlignment = VerticalAlignment.Center
        };

        if (fontWeight.HasValue)
        {
            textBox.FontWeight = fontWeight.Value;
        }

        return textBox;
    }

    private static FrameworkElement? CreateImageElementFromDataUrl(string imageDataUrl)
    {
        if (!ImageDataUrlDecoder.TryDecode(imageDataUrl, out var imageBytes, out var fileExtension))
        {
            return null;
        }

        var imageSource = DecodeImage(imageBytes);
        if (imageSource is null)
        {
            return null;
        }

        var imageControl = new System.Windows.Controls.Image
        {
            Source = imageSource,
            Stretch = Media.Stretch.Uniform,
            MaxWidth = 420,
            MaxHeight = 320,
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = "双击查看原图，右键另存为"
        };

        var saveAsMenuItem = new System.Windows.Controls.MenuItem { Header = "另存为..." };
        saveAsMenuItem.Click += (_, _) => SaveImageAs(imageControl, imageBytes, fileExtension);
        imageControl.ContextMenu = new System.Windows.Controls.ContextMenu { Items = { saveAsMenuItem } };

        imageControl.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount != 2)
            {
                return;
            }

            ShowOriginalImageWindow(imageSource, imageControl);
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

    private static void ShowOriginalImageWindow(Media.ImageSource imageSource, DependencyObject sourceElement)
    {
        var previewImage = new System.Windows.Controls.Image
        {
            Source = imageSource,
            Stretch = Media.Stretch.None,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };

        var scrollViewer = new ScrollViewer
        {
            Content = previewImage,
            Background = CreateBrush("#111827"),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };

        var windowSize = GetOriginalImageWindowSize(imageSource);
        var owner = Window.GetWindow(sourceElement);
        var window = new Window
        {
            Title = "图片预览",
            Width = windowSize.Width,
            Height = windowSize.Height,
            MinWidth = 320,
            MinHeight = 240,
            Content = scrollViewer,
            Owner = owner,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner
        };

        window.Show();
    }

    private static System.Windows.Size GetOriginalImageWindowSize(Media.ImageSource imageSource)
    {
        var imageWidth = imageSource.Width;
        var imageHeight = imageSource.Height;
        var windowWidth = Math.Clamp(imageWidth + 40, 320, SystemParameters.PrimaryScreenWidth * 0.9);
        var windowHeight = Math.Clamp(imageHeight + 70, 240, SystemParameters.PrimaryScreenHeight * 0.9);
        return new System.Windows.Size(windowWidth, windowHeight);
    }

    private static void SaveImageAs(DependencyObject sourceElement, byte[] imageBytes, string fileExtension)
    {
        // 图片控件只挂在会话窗口内,拿不到所属窗口说明调用链有误,直接抛出。
        var owner = Window.GetWindow(sourceElement)!;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "图片另存为",
            FileName = $"image_{DateTime.Now:yyyyMMdd_HHmmss}.{fileExtension}",
            DefaultExt = fileExtension,
            Filter = $"{fileExtension.ToUpperInvariant()} 图片|*.{fileExtension}",
            AddExtension = true,
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(owner) != true)
        {
            return;
        }

        try
        {
            File.WriteAllBytes(dialog.FileName, imageBytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DialogService.ShowError(owner, "错误", $"保存图片失败：{ex.Message}");
        }
    }

    private static Media.ImageSource? DecodeImage(byte[] imageBytes)
    {
        try
        {
            using var stream = new MemoryStream(imageBytes);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex) when (ex is FormatException or IOException or NotSupportedException)
        {
            return null;
        }
    }

    private void UpdateTabButtons()
    {
        SetTabButtonSelectedState(CodexTabButton, SessionService.IsCodex(_currentProviderId));
        SetTabButtonSelectedState(ClaudeTabButton, SessionService.IsClaude(_currentProviderId));
        SetTabButtonSelectedState(GrokTabButton, SessionService.IsGrok(_currentProviderId));
    }

    private static void SetTabButtonSelectedState(System.Windows.Controls.Button button, bool isSelected)
    {
        button.Tag = isSelected ? "Selected" : null;
    }

    private static ScrollViewer? FindDescendantScrollViewer(DependencyObject root)
    {
        for (var index = 0; index < Media.VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = Media.VisualTreeHelper.GetChild(root, index);
            if (child is ScrollViewer scrollViewer)
            {
                return scrollViewer;
            }

            var nested = FindDescendantScrollViewer(child);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    private static void ApplyScaledWheel(
        ScrollViewer? scrollViewer,
        System.Windows.Input.MouseWheelEventArgs e,
        double scale,
        ref double stepRemainder)
    {
        if (scrollViewer is null || scrollViewer.ScrollableHeight <= 0)
        {
            return;
        }

        var wheelLines = SystemParameters.WheelScrollLines;
        var steps = (e.Delta / (double)System.Windows.Input.Mouse.MouseWheelDeltaForOneLine) * wheelLines * scale;
        stepRemainder += steps;

        var wholeSteps = (int)Math.Truncate(Math.Abs(stepRemainder));
        if (wholeSteps <= 0)
        {
            e.Handled = true;
            return;
        }

        e.Handled = true;
        var isUp = stepRemainder > 0;
        for (var index = 0; index < wholeSteps; index++)
        {
            if (isUp)
            {
                scrollViewer.LineUp();
            }
            else
            {
                scrollViewer.LineDown();
            }
        }

        stepRemainder -= isUp ? wholeSteps : -wholeSteps;
    }

    private static readonly Media.LinearGradientBrush UserBubbleGradientBrush = CreateUserBubbleBrush();

    private static Media.LinearGradientBrush CreateUserBubbleBrush()
    {
        var brush = new Media.LinearGradientBrush(
            new Media.GradientStopCollection
            {
                new((Media.Color)Media.ColorConverter.ConvertFromString("#E8F1FE"), 0.0),
                new((Media.Color)Media.ColorConverter.ConvertFromString("#D2E5FD"), 0.52),
                new((Media.Color)Media.ColorConverter.ConvertFromString("#B7D4FC"), 1.0)
            },
            new System.Windows.Point(0, 0),
            new System.Windows.Point(1, 1));
        brush.Freeze();
        return brush;
    }

    private static readonly Dictionary<string, Media.SolidColorBrush> BrushCache = new(StringComparer.OrdinalIgnoreCase);

    private static Media.SolidColorBrush CreateBrush(string hexColor)
    {
        if (BrushCache.TryGetValue(hexColor, out var cached))
        {
            return cached;
        }

        var brush = new Media.SolidColorBrush((Media.Color)Media.ColorConverter.ConvertFromString(hexColor));
        brush.Freeze();
        BrushCache[hexColor] = brush;
        return brush;
    }
}

internal sealed class SessionGroupSummaryConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        value is CollectionViewGroup group
            ? SessionListBuilder.BuildGroupSummary(group.Items.Cast<SessionListItem>())
            : string.Empty;

    public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        throw new NotSupportedException();
}

// 在 Measure 阶段同步生成消息元素，确保 VirtualizingStackPanel 能测出真实高度、不会因 0 高而一次性实例化全部消息。
// 只绑定 DataContext：RelativeSource 查找祖先在新容器上会推迟到布局之后求值，首轮测量全为 0 高，
// 像素滚动随后按真实高度反复递归重测，长会话会栈溢出。
internal sealed class SessionMessageContentConverter : IValueConverter
{
    public SessionView? View { get; set; }

    public object? Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        View!.CreateMessageItemContent(value);

    public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        throw new NotSupportedException();
}
