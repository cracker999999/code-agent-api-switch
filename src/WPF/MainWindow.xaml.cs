using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using APISwitch.Extensions;
using APISwitch.Models;
using APISwitch.Services;
using APISwitch.Utilities;
using WPF.Services;
using WPF.Views;
using DragDrop = System.Windows.DragDrop;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using DragEventHandler = System.Windows.DragEventHandler;
using MouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using MouseButtonState = System.Windows.Input.MouseButtonState;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;

namespace WPF;

public partial class MainWindow : Window
{
    private enum WorkspacePage
    {
        Providers,
        Sessions,
        Prompts,
        Models,
        Settings
    }

    private readonly DatabaseService _databaseService;
    private readonly ConfigWriterService _configWriterService;
    private readonly AppSettingsService _appSettingsService;
    private readonly ApiTestService _apiTestService;
    private readonly CodexProxyService _codexProxyService;
    private readonly ClaudeProxyService _claudeProxyService;
    private readonly DispatcherTimer _providerAutoScrollTimer;
    private readonly SearchDebouncer _searchDebouncer;
    private readonly ProviderDragController _providerDragController;
    private ModelSearchPanel? _modelSearchPanel;

    private WorkspacePage _currentPage = WorkspacePage.Providers;
    private int _currentToolType;
    private readonly List<Provider>[] _providersByTool = [[], [], []];
    private List<Provider> _allProviders = [];
    private Provider? _activeProvider;
    private ScrollViewer? _providersScrollViewer;
    // 测试状态按供应商 Id 记在窗口上，搜索过滤或刷新重建列表后按钮仍能恢复为“测试中”。
    private readonly HashSet<int> _testingProviderIds = [];
    private string _searchKeyword = string.Empty;
    private AppSettings _cachedSettings;

    private const string ProviderDragFormat = "APISwitch.Provider";

    public MainWindow(
        DatabaseService databaseService,
        ConfigWriterService configWriterService,
        AppSettingsService appSettingsService,
        CodexProxyService codexProxyService,
        ClaudeProxyService claudeProxyService)
    {
        _databaseService = databaseService;
        _configWriterService = configWriterService;
        _appSettingsService = appSettingsService;
        _codexProxyService = codexProxyService;
        _claudeProxyService = claudeProxyService;
        _apiTestService = new ApiTestService(_appSettingsService);
        _cachedSettings = _appSettingsService.Load();
        _currentToolType = 0;

        InitializeComponent();

        _providerAutoScrollTimer = new DispatcherTimer(DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(80)
        };
        _providerAutoScrollTimer.Tick += ProviderAutoScrollTimer_Tick;

        _searchDebouncer = new SearchDebouncer(ApplySearchFilter);

        _providerDragController = new ProviderDragController(
            GetProviderCardGeometry,
            GetProviderDragScrollState,
            SetProviderDropIndicator);
        _providerDragController.AutoScrollActiveChanged += SetProviderAutoScrollActive;

        // 即使子控件先将拖放事件标记为已处理，窗口仍需接收最终 Drop。
        AddHandler(DragDrop.DragOverEvent, new DragEventHandler(MainWindow_DragOver), true);
        AddHandler(DragDrop.DragLeaveEvent, new DragEventHandler(MainWindow_DragLeave), true);
        AddHandler(DragDrop.DropEvent, new DragEventHandler(MainWindow_Drop), true);

        UpdateRailSelection();
        LoadProviders();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (System.Windows.Application.Current is App app && !app.IsExitRequested)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        CloseDrawer();
        DisposeSubPage();
        _modelSearchPanel?.DisposeView();
        _modelSearchPanel = null;
        base.OnClosing(e);
    }

    private void MainWindow_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape && DrawerOverlay.Visibility == Visibility.Visible)
        {
            CloseDrawer();
            e.Handled = true;
        }
    }

    // ==================== 左侧导轨与单窗切页（按需创建，模型页保留查询状态） ====================

    private void RailProvidersButton_Click(object sender, RoutedEventArgs e) => SwitchPage(WorkspacePage.Providers);
    private void RailSessionsButton_Click(object sender, RoutedEventArgs e) => SwitchPage(WorkspacePage.Sessions);
    private void RailPromptsButton_Click(object sender, RoutedEventArgs e) => SwitchPage(WorkspacePage.Prompts);
    private void RailModelsButton_Click(object sender, RoutedEventArgs e) => SwitchPage(WorkspacePage.Models);
    private void RailSettingsButton_Click(object sender, RoutedEventArgs e) => SwitchPage(WorkspacePage.Settings);

    internal void OpenSessionManagerWindow()
    {
        var providerId = SessionService.GetProviderIdForToolType(_currentToolType);
        if (_currentPage == WorkspacePage.Sessions && SubPageHost.Content is SessionView existingView)
        {
            _ = existingView.SelectProviderAsync(providerId);
            return;
        }

        SwitchPage(WorkspacePage.Sessions, providerId);
    }

    private void SwitchPage(WorkspacePage targetPage, string? sessionProviderId = null)
    {
        if (_currentPage == targetPage && targetPage != WorkspacePage.Sessions)
        {
            return;
        }

        CloseDrawer();
        // 模型页切走时保留实例，返回时继续显示已完成或正在进行的查询。
        if (targetPage != WorkspacePage.Models && SubPageHost.Content is ModelSearchPanel modelSearchPanel)
        {
            _modelSearchPanel = modelSearchPanel;
            SubPageHost.Content = null;
        }
        else
        {
            DisposeSubPage();
        }

        _currentPage = targetPage;
        UpdateRailSelection();

        if (targetPage == WorkspacePage.Providers)
        {
            SubPageHost.Visibility = Visibility.Collapsed;
            ProvidersPage.Visibility = Visibility.Visible;
            Title = "APISwitch";
            // ProvidersPage 切走时仅隐藏未销毁，且所有增删改与设置保存均已即时刷新，切回无需全量重建卡片。
            return;
        }

        ProvidersPage.Visibility = Visibility.Collapsed;
        SubPageHost.Visibility = Visibility.Visible;

        switch (targetPage)
        {
            case WorkspacePage.Sessions:
                Title = "APISwitch · 会话管理";
                SubPageHost.Content = new SessionView(sessionProviderId ?? SessionService.GetProviderIdForToolType(_currentToolType));
                break;
            case WorkspacePage.Prompts:
                Title = "APISwitch · Prompt 收藏夹";
                SubPageHost.Content = new PromptPanel(_databaseService);
                break;
            case WorkspacePage.Models:
                Title = "APISwitch · 查找模型";
                _modelSearchPanel ??= new ModelSearchPanel(
                    Enumerable.Range(0, 3).SelectMany(_databaseService.GetProviders).ToList(),
                    new ModelDiscoveryService(_apiTestService));
                SubPageHost.Content = _modelSearchPanel;
                break;
            case WorkspacePage.Settings:
                Title = "APISwitch · 设置";
                SubPageHost.Content = new SettingsPanel(_appSettingsService, updated =>
                {
                    _cachedSettings = updated;
                    LoadProviders();
                });
                break;
        }
    }

    private void DisposeSubPage()
    {
        switch (SubPageHost.Content)
        {
            case SessionView sessionView:
                sessionView.DisposeView();
                break;
            case PromptPanel promptPanel:
                promptPanel.DisposeView();
                break;
            case ModelSearchPanel modelSearchPanel:
                modelSearchPanel.DisposeView();
                if (ReferenceEquals(_modelSearchPanel, modelSearchPanel))
                {
                    _modelSearchPanel = null;
                }
                break;
            case SettingsPanel settingsPanel:
                settingsPanel.DisposeView();
                break;
        }

        SubPageHost.Content = null;
    }

    private void UpdateRailSelection()
    {
        SetRailButtonState(RailProvidersButton, _currentPage == WorkspacePage.Providers);
        SetRailButtonState(RailSessionsButton, _currentPage == WorkspacePage.Sessions);
        SetRailButtonState(RailPromptsButton, _currentPage == WorkspacePage.Prompts);
        SetRailButtonState(RailModelsButton, _currentPage == WorkspacePage.Models);
        SetRailButtonState(RailSettingsButton, _currentPage == WorkspacePage.Settings);
    }

    private static void SetRailButtonState(System.Windows.Controls.Button button, bool isSelected)
    {
        button.Tag = isSelected ? "Selected" : null;
    }

    // ==================== 三工具总览切换 ====================

    private void CodexTabButton_Click(object sender, RoutedEventArgs e) => SwitchTool(0);
    private void ClaudeTabButton_Click(object sender, RoutedEventArgs e) => SwitchTool(1);
    private void GrokTabButton_Click(object sender, RoutedEventArgs e) => SwitchTool(2);

    private void SwitchTool(int toolType)
    {
        if (_currentToolType == toolType)
        {
            return;
        }

        _currentToolType = toolType;
        ProvidersScrollViewer?.ScrollToTop();
        ApplyCurrentToolView(refreshTray: false);
    }

    // ==================== 窗内右侧抽屉（新增 / 编辑供应商） ====================

    private void AddProviderButton_Click(object sender, RoutedEventArgs e)
    {
        OpenDrawer(new ProviderDrawer(
            _currentToolType,
            _appSettingsService,
            provider =>
            {
                provider.SortOrder = GetNextSortOrder();
                _databaseService.AddProvider(provider);
                CloseDrawer();
                LoadProviders();
            },
            CloseDrawer));
    }

    private void OpenEditProviderDrawer(Provider provider)
    {
        OpenDrawer(new ProviderDrawer(
            provider,
            _appSettingsService,
            updatedProvider =>
            {
                var hasConnectionChanged =
                    !string.Equals(provider.BaseUrl, updatedProvider.BaseUrl, StringComparison.Ordinal) ||
                    !string.Equals(provider.ApiKey, updatedProvider.ApiKey, StringComparison.Ordinal);
                var hasAdapterChanged = provider.UseChatCompletions != updatedProvider.UseChatCompletions ||
                    provider.UseGeminiNative != updatedProvider.UseGeminiNative ||
                    provider.ReplaceGeminiSystemPrompt != updatedProvider.ReplaceGeminiSystemPrompt ||
                    provider.UseGeminiNonStreaming != updatedProvider.UseGeminiNonStreaming;

                if (hasConnectionChanged || hasAdapterChanged)
                {
                    updatedProvider.TestStatus = 0;
                }

                _databaseService.UpdateProvider(updatedProvider);
                if (updatedProvider.IsActive && (hasConnectionChanged || hasAdapterChanged))
                {
                    ApplyProviderConfig(updatedProvider);
                }

                CloseDrawer();
                LoadProviders();
            },
            CloseDrawer));
    }

    private void OpenDrawer(ProviderDrawer drawer)
    {
        CloseDrawer();
        DrawerHost.Content = drawer;
        DrawerOverlay.Visibility = Visibility.Visible;
    }

    private void CloseDrawer()
    {
        if (DrawerHost.Content is ProviderDrawer drawer)
        {
            drawer.DisposeView();
        }

        DrawerHost.Content = null;
        DrawerOverlay.Visibility = Visibility.Collapsed;
    }

    private void DrawerBackdrop_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        CloseDrawer();
    }

    // ==================== Hero 主卡交互 ====================

    private void ActiveHeroCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2 || _activeProvider is null)
        {
            return;
        }

        if (IsClickFromInteractiveElement(e.OriginalSource as DependencyObject, ActiveHeroCard))
        {
            return;
        }

        OpenEditProviderDrawer(_activeProvider);
        e.Handled = true;
    }

    private void HeroBaseUrlHyperlink_Click(object sender, RoutedEventArgs e)
    {
        if (_activeProvider is not null)
        {
            OpenProviderBaseUrl(_activeProvider);
        }
    }

    private void HeroModelHyperlink_Click(object sender, RoutedEventArgs e)
    {
        if (_activeProvider is null || string.IsNullOrWhiteSpace(_activeProvider.TestModelDisplay))
        {
            return;
        }

        try
        {
            System.Windows.Clipboard.SetText(_activeProvider.TestModelDisplay);
        }
        catch (Exception ex)
        {
            DialogService.ShowError(this, "错误", $"复制失败：{ex.Message}");
        }
    }

    private void HeroTestButton_Click(object sender, RoutedEventArgs e)
    {
        if (_activeProvider is not null)
        {
            _ = TestProviderAsync(_activeProvider);
        }
    }

    private void HeroEditButton_Click(object sender, RoutedEventArgs e)
    {
        if (_activeProvider is not null)
        {
            OpenEditProviderDrawer(_activeProvider);
        }
    }

    private void HeroMoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (_activeProvider is null || sender is not System.Windows.Controls.Button button)
        {
            return;
        }

        var provider = _activeProvider;
        var menu = new ContextMenu
        {
            Style = (Style)FindResource("AirContextMenuStyle"),
            PlacementTarget = button,
            Placement = PlacementMode.Bottom
        };

        var deleteItem = new MenuItem
        {
            Header = "删除   ✕",
            Style = (Style)FindResource("AirDangerMenuItemStyle")
        };
        deleteItem.Click += (_, _) => DeleteProvider(provider);
        menu.Items.Add(deleteItem);
        menu.IsOpen = true;
    }

    // ==================== 供应商卡片交互与 ··· 更多菜单 ====================

    private void BaseUrlHyperlink_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Hyperlink { DataContext: Provider provider })
        {
            OpenProviderBaseUrl(provider);
        }
    }

    private void ModelNameHyperlink_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Hyperlink { DataContext: Provider provider } ||
            string.IsNullOrWhiteSpace(provider.TestModelDisplay))
        {
            return;
        }

        try
        {
            System.Windows.Clipboard.SetText(provider.TestModelDisplay);
        }
        catch (Exception ex)
        {
            DialogService.ShowError(this, "错误", $"复制失败：{ex.Message}");
        }
    }

    private void OpenProviderBaseUrl(Provider provider)
    {
        var input = provider.BaseUrl?.Trim();
        if (string.IsNullOrWhiteSpace(input))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = BuildOpenUrl(input),
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            DialogService.ShowError(this, "错误", $"打开链接失败：{ex.Message}");
        }
    }

    private void ActivateProviderButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: Provider provider })
        {
            return;
        }

        try
        {
            _databaseService.ActivateProvider(provider.Id, provider.ToolType);
            ApplyProviderConfig(provider);
            LoadProviders();
        }
        catch (Exception ex)
        {
            DialogService.ShowError(this, "启用失败", ex.Message);
        }
    }

    private void TestProviderButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: Provider provider })
        {
            _ = TestProviderAsync(provider);
        }
    }

    private async Task TestProviderAsync(Provider provider)
    {
        _testingProviderIds.Add(provider.Id);
        LoadProviders();

        ApiTestResult result;
        try
        {
            result = await _apiTestService.TestProviderAsync(provider);
        }
        finally
        {
            // 先清除测试状态再刷新列表，重建出的按钮才会恢复为“测试”。
            _testingProviderIds.Remove(provider.Id);
        }

        if (result.Success)
        {
            _databaseService.UpdateTestStatus(provider.Id, 1);
            LoadProviders();
            DialogService.ShowInfo(this, "测试成功", $"供应商：{provider.Name}\n响应时间：{result.ResponseTimeMs ?? 0} ms");
        }
        else
        {
            _databaseService.UpdateTestStatus(provider.Id, 2);
            LoadProviders();
            DialogService.ShowError(this, "测试失败", $"供应商：{provider.Name}\n{result.Message}");
        }
    }

    private void EditProviderButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: Provider provider })
        {
            OpenEditProviderDrawer(provider);
        }
    }

    private void MoreActionsButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { DataContext: Provider provider } button)
        {
            return;
        }

        var visibleList = LoadedProviders;
        var visibleIndex = -1;
        for (var i = 0; i < visibleList.Count; i++)
        {
            if (visibleList[i].Id == provider.Id)
            {
                visibleIndex = i;
                break;
            }
        }

        var menu = new ContextMenu
        {
            Style = (Style)FindResource("AirContextMenuStyle"),
            PlacementTarget = button,
            Placement = PlacementMode.Bottom
        };

        var moveUpItem = new MenuItem
        {
            Header = "上移   ↑",
            Style = (Style)FindResource("AirMenuItemStyle"),
            IsEnabled = visibleIndex > 0
        };
        moveUpItem.Click += (_, _) => MoveProviderInVisibleList(provider, -1);

        var moveDownItem = new MenuItem
        {
            Header = "下移   ↓",
            Style = (Style)FindResource("AirMenuItemStyle"),
            IsEnabled = visibleIndex >= 0 && visibleIndex < visibleList.Count - 1
        };
        moveDownItem.Click += (_, _) => MoveProviderInVisibleList(provider, 1);

        var deleteItem = new MenuItem
        {
            Header = "删除   ✕",
            Style = (Style)FindResource("AirDangerMenuItemStyle")
        };
        deleteItem.Click += (_, _) => DeleteProvider(provider);

        menu.Items.Add(moveUpItem);
        menu.Items.Add(moveDownItem);
        menu.Items.Add(deleteItem);
        menu.IsOpen = true;
    }

    private void ProviderCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2 || sender is not FrameworkElement { DataContext: Provider provider } card)
        {
            return;
        }

        if (IsClickFromInteractiveElement(e.OriginalSource as DependencyObject, card))
        {
            return;
        }

        OpenEditProviderDrawer(provider);
        e.Handled = true;
    }

    private void DeleteProvider(Provider provider)
    {
        if (!DialogService.Confirm(this, "删除确认", $"确认删除供应商“{provider.Name}”吗？"))
        {
            return;
        }

        _databaseService.DeleteProvider(provider.Id);
        LoadProviders();
    }

    // 激活项置顶在 Hero 卡后，列表展示备用项；上移/下移按可见相邻项映射到全量索引，避免跨过激活项时点一次无反应。
    private void MoveProviderInVisibleList(Provider provider, int delta)
    {
        var visibleList = LoadedProviders;
        var currentVisibleIndex = -1;
        for (var i = 0; i < visibleList.Count; i++)
        {
            if (visibleList[i].Id == provider.Id)
            {
                currentVisibleIndex = i;
                break;
            }
        }

        var targetVisibleIndex = currentVisibleIndex + delta;
        if (currentVisibleIndex < 0 || targetVisibleIndex < 0 || targetVisibleIndex >= visibleList.Count)
        {
            return;
        }

        var targetFullIndex = MapVisibleIndexToFullIndex(visibleList, currentVisibleIndex, targetVisibleIndex);
        if (targetFullIndex < 0)
        {
            return;
        }

        _databaseService.MoveProviderToIndex(provider.Id, _currentToolType, targetFullIndex);
        LoadProviders();
    }

    private int MapVisibleIndexToFullIndex(IReadOnlyList<Provider> visibleList, int draggedVisibleIndex, int destinationVisibleIndex)
    {
        var anchorId = visibleList[destinationVisibleIndex].Id;
        var anchorFullIndex = _allProviders.FindIndex(p => p.Id == anchorId);
        var draggedFullIndex = _allProviders.FindIndex(p => p.Id == visibleList[draggedVisibleIndex].Id);
        if (anchorFullIndex < 0 || draggedFullIndex < 0)
        {
            return -1;
        }

        return anchorFullIndex;
    }

    private void ApplyProviderConfig(Provider provider)
    {
        if (provider.ToolType == 0 && provider.UsesProxy)
        {
            _codexProxyService.Start(provider);
            try
            {
                _configWriterService.ApplyProvider(provider, CodexProxyService.LocalBaseUrl);
            }
            catch
            {
                _codexProxyService.Stop();
                throw;
            }
            return;
        }

        if (provider.ToolType == 0)
        {
            _codexProxyService.Stop();
        }

        if (provider.ToolType == 1 && provider.UsesProxy)
        {
            _claudeProxyService.Start(provider);
            try
            {
                _configWriterService.ApplyProvider(provider, ClaudeProxyService.LocalBaseUrl);
            }
            catch
            {
                _claudeProxyService.Stop();
                throw;
            }
            return;
        }

        if (provider.ToolType == 1)
        {
            _claudeProxyService.Stop();
        }

        _configWriterService.ApplyProvider(provider);
    }

    private static bool IsClickFromInteractiveElement(DependencyObject? source, DependencyObject container)
    {
        var current = source;
        while (current is not null && current != container)
        {
            if (current is System.Windows.Controls.Button || current is Hyperlink)
            {
                return true;
            }

            current = GetParentObject(current);
        }

        return false;
    }

    private static DependencyObject? GetParentObject(DependencyObject child)
    {
        if (child is FrameworkContentElement contentElement)
        {
            return contentElement.Parent;
        }

        if (child is Visual visual)
        {
            return VisualTreeHelper.GetParent(visual);
        }

        return null;
    }

    // ==================== 拖拽排序 ====================

    private IReadOnlyList<Provider> LoadedProviders =>
        ProvidersItemsControl.ItemsSource as IReadOnlyList<Provider>
        ?? [];

    private void ProviderDragHandle_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: Provider } handle ||
            e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var startPoint = e.GetPosition(ProvidersItemsControl);
        _providerDragController.BeginHandlePress(startPoint.X, startPoint.Y);
        handle.CaptureMouse();
        e.Handled = true;
    }

    private void ProviderDragHandle_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: Provider provider } handle ||
            e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var currentPoint = e.GetPosition(ProvidersItemsControl);
        if (!_providerDragController.TryStartDrag(provider, currentPoint.X, currentPoint.Y))
        {
            return;
        }

        e.Handled = true;
        try
        {
            var data = new System.Windows.DataObject();
            data.SetData(ProviderDragFormat, provider.Id.ToString(), false);
            DragDrop.DoDragDrop(handle, data, DragDropEffects.Move);
        }
        finally
        {
            if (handle.IsMouseCaptured)
            {
                handle.ReleaseMouseCapture();
            }

            _providerDragController.EndDrag();
        }
    }

    private void ProviderDragHandle_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _providerDragController.ReleaseHandle();
        if (sender is UIElement element && element.IsMouseCaptured)
        {
            element.ReleaseMouseCapture();
        }
    }

    private void ProviderDragHandle_LostMouseCapture(object sender, MouseEventArgs e)
    {
        _providerDragController.ReleaseHandle();
    }

    private void MainWindow_DragOver(object sender, DragEventArgs e)
    {
        if (!TryGetDraggedProviderId(e.Data, out var providerId) ||
            !_providerDragController.IsDraggingProvider(providerId))
        {
            return;
        }

        UpdateProviderDragTarget(e);
        // 自有拖拽在布局瞬间更新时仍保持 Move，避免 OLE 拖放被临时判定为无效。
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
    }

    private void MainWindow_DragLeave(object sender, DragEventArgs e)
    {
        var position = e.GetPosition(this);
        if (_providerDragController.HasActiveDrag &&
            (position.X < 0 || position.X > ActualWidth || position.Y < 0 || position.Y > ActualHeight))
        {
            UpdateProviderDragTarget(e);
            e.Handled = true;
        }
    }

    private void MainWindow_Drop(object sender, DragEventArgs e)
    {
        if (!TryGetDraggedProviderId(e.Data, out var providerId) ||
            !_providerDragController.IsDraggingProvider(providerId))
        {
            return;
        }

        UpdateProviderDragTarget(e);
        var hasTarget = _providerDragController.HasPendingTarget;
        var visibleList = LoadedProviders;
        if (hasTarget && _providerDragController.GetPendingMove(visibleList) is { } move)
        {
            var draggedVisibleIndex = -1;
            for (var i = 0; i < visibleList.Count; i++)
            {
                if (visibleList[i].Id == move.ProviderId)
                {
                    draggedVisibleIndex = i;
                    break;
                }
            }

            var targetFullIndex = draggedVisibleIndex >= 0
                ? MapVisibleIndexToFullIndex(visibleList, draggedVisibleIndex, move.DestinationIndex)
                : move.DestinationIndex;
            if (targetFullIndex >= 0)
            {
                _databaseService.MoveProviderToIndex(move.ProviderId, move.ToolType, targetFullIndex);
                LoadProviders();
            }
        }

        e.Effects = hasTarget ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
        _providerDragController.EndDrag();
    }

    private ScrollViewer? ProvidersScrollViewer =>
        _providersScrollViewer ??= ProvidersItemsControl.Template?.FindName("PART_ProvidersScrollViewer", ProvidersItemsControl) as ScrollViewer;

    private void UpdateProviderDragTarget(DragEventArgs e)
    {
        if (ProvidersScrollViewer is not { } scrollViewer)
        {
            return;
        }

        var viewportPosition = e.GetPosition(scrollViewer);
        _providerDragController.UpdateTarget(
            LoadedProviders,
            viewportPosition.X,
            viewportPosition.Y,
            viewportPosition.Y + scrollViewer.VerticalOffset);
    }

    private static bool TryGetDraggedProviderId(System.Windows.IDataObject data, out int providerId)
    {
        providerId = 0;
        return data.GetDataPresent(ProviderDragFormat, false) &&
               data.GetData(ProviderDragFormat, false) is string value &&
               int.TryParse(value, out providerId) &&
               providerId > 0;
    }

    private ProviderCardGeometry? GetProviderCardGeometry(int index)
    {
        if (ProvidersScrollViewer is not { } scrollViewer ||
            ProvidersItemsControl.ItemContainerGenerator.ContainerFromIndex(index) is not ContentPresenter container)
        {
            return null;
        }

        var template = container.ContentTemplate ?? ProvidersItemsControl.ItemTemplate;
        if (template?.FindName("ProviderCard", container) is not Border card)
        {
            return null;
        }

        // VirtualizingStackPanel 的容器位于视口坐标系，加上 VerticalOffset 换算为统一内容坐标。
        var top = card.TranslatePoint(new Point(0, 0), scrollViewer).Y + scrollViewer.VerticalOffset;
        return new ProviderCardGeometry(top, card.ActualHeight);
    }

    private ProviderDragScrollState GetProviderDragScrollState()
    {
        if (ProvidersScrollViewer is not { } scrollViewer)
        {
            return default;
        }

        return new ProviderDragScrollState(
            scrollViewer.ActualWidth,
            scrollViewer.ActualHeight,
            scrollViewer.VerticalOffset,
            scrollViewer.ScrollableHeight,
            ProviderDropInsertionIndicator.Height);
    }

    private void SetProviderDropIndicator(double? offset)
    {
        if (offset is not double indicatorOffset)
        {
            ProviderDropInsertionIndicator.Visibility = Visibility.Collapsed;
            return;
        }

        ProviderDropIndicatorTransform.Y = indicatorOffset;
        ProviderDropInsertionIndicator.Visibility = Visibility.Visible;
    }

    private void SetProviderAutoScrollActive(bool isActive)
    {
        if (isActive)
        {
            _providerAutoScrollTimer.Start();
        }
        else
        {
            _providerAutoScrollTimer.Stop();
        }
    }

    private void ProviderAutoScrollTimer_Tick(object? sender, EventArgs e)
    {
        if (!_providerDragController.TryGetAutoScrollDirection(out var direction))
        {
            _providerAutoScrollTimer.Stop();
            return;
        }

        if (ProvidersScrollViewer is not { } scrollViewer)
        {
            _providerAutoScrollTimer.Stop();
            return;
        }

        if (direction < 0)
        {
            scrollViewer.LineUp();
        }
        else
        {
            scrollViewer.LineDown();
        }

        // LineUp/LineDown 在后续布局阶段才更新 VerticalOffset，延后到布局完成后再换算插入槽位。
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, CompleteProviderAutoScroll);
    }

    private void CompleteProviderAutoScroll()
    {
        if (_providerDragController.HasActiveDrag)
        {
            _providerDragController.CompleteAutoScrollTick(LoadedProviders);
        }
    }

    // ==================== 数据加载、三工具总览条与 Hero 卡刷新 ====================

    private void LoadProviders()
    {
        _providersByTool[0] = _databaseService.GetProviders(0);
        _providersByTool[1] = _databaseService.GetProviders(1);
        _providersByTool[2] = _databaseService.GetProviders(2);
        ApplyCurrentToolView(refreshTray: true);
    }

    private void ApplyCurrentToolView(bool refreshTray)
    {
        _providerDragController.ClearGeometry();
        var codexList = _providersByTool[0];
        var claudeList = _providersByTool[1];
        var grokList = _providersByTool[2];

        UpdateRouteTile(0, codexList, CodexRouteTile, CodexTileHeader, CodexTileDot, CodexTileCount, CodexTileName, CodexTileModel);
        UpdateRouteTile(1, claudeList, ClaudeRouteTile, ClaudeTileHeader, ClaudeTileDot, ClaudeTileCount, ClaudeTileName, ClaudeTileModel);
        UpdateRouteTile(2, grokList, GrokRouteTile, GrokTileHeader, GrokTileDot, GrokTileCount, GrokTileName, GrokTileModel);

        _allProviders = _currentToolType switch
        {
            0 => codexList,
            1 => claudeList,
            _ => grokList
        };

        for (var index = 0; index < _allProviders.Count; index++)
        {
            _allProviders[index].CanMoveUp = index > 0;
            _allProviders[index].CanMoveDown = index < _allProviders.Count - 1;
            _allProviders[index].TestModelDisplay = _allProviders[index].GetEffectiveTestModel(_cachedSettings);
            _allProviders[index].IsTesting = _testingProviderIds.Contains(_allProviders[index].Id);
        }

        _activeProvider = _allProviders.FirstOrDefault(p => p.IsActive);
        UpdateActiveHeroCard();
        ApplySearchFilter();

        if (refreshTray && System.Windows.Application.Current is App app)
        {
            app.RefreshTrayTooltip();
        }
    }

    private void UpdateRouteTile(
        int toolType,
        List<Provider> list,
        System.Windows.Controls.Button tile,
        TextBlock header,
        System.Windows.Shapes.Ellipse dot,
        TextBlock countText,
        TextBlock nameText,
        TextBlock modelText)
    {
        var isSelected = _currentToolType == toolType;
        tile.Tag = isSelected ? "Selected" : null;
        header.Foreground = (System.Windows.Media.Brush)FindResource(isSelected ? "AccentTextBrush" : "TextMutedBrush");

        countText.Text = $"{list.Count} 供应商";
        var active = list.FirstOrDefault(p => p.IsActive);
        if (active is null)
        {
            nameText.Text = "未启用";
            modelText.Text = "—";
            dot.Fill = (System.Windows.Media.Brush)FindResource("TextPlaceholderBrush");
            return;
        }

        nameText.Text = active.Name;
        modelText.Text = active.GetEffectiveTestModel(_cachedSettings);
        dot.Fill = (System.Windows.Media.Brush)FindResource(active.TestStatus switch
        {
            1 => "OkBrush",
            2 => "DangerBrush",
            _ => "TextPlaceholderBrush"
        });
    }

    private void UpdateActiveHeroCard()
    {
        if (_activeProvider is null)
        {
            ActiveHeroCard.Visibility = Visibility.Collapsed;
            return;
        }

        ActiveHeroCard.Visibility = Visibility.Visible;
        HeroNameTextBlock.Text = _activeProvider.Name;
        HeroBaseUrlRun.Text = _activeProvider.BaseUrl;
        HeroModelTextBlock.Text = _activeProvider.TestModelDisplay;

        if (_activeProvider.UsesProxy)
        {
            HeroAdapterText.Text = _activeProvider.AdapterDisplay;
            HeroAdapterBadge.Visibility = Visibility.Visible;
        }
        else
        {
            HeroAdapterBadge.Visibility = Visibility.Collapsed;
        }

        if (_activeProvider.HasRemark)
        {
            HeroRemarkTextBlock.Text = _activeProvider.Remark;
            HeroRemarkTextBlock.Visibility = Visibility.Visible;
        }
        else
        {
            HeroRemarkTextBlock.Visibility = Visibility.Collapsed;
        }

        if (_activeProvider.TestStatus == 1)
        {
            HeroStatusBadge.Background = (System.Windows.Media.Brush)FindResource("HeroChipBrush");
            HeroStatusDot.Fill = (System.Windows.Media.Brush)FindResource("OkBrush");
            HeroStatusText.Foreground = (System.Windows.Media.Brush)FindResource("OkBrush");
            HeroStatusText.Text = "正常";
        }
        else if (_activeProvider.TestStatus == 2)
        {
            HeroStatusBadge.Background = (System.Windows.Media.Brush)FindResource("DangerSoftBrush");
            HeroStatusDot.Fill = (System.Windows.Media.Brush)FindResource("DangerBrush");
            HeroStatusText.Foreground = (System.Windows.Media.Brush)FindResource("DangerBrush");
            HeroStatusText.Text = "失败";
        }
        else
        {
            HeroStatusBadge.Background = (System.Windows.Media.Brush)FindResource("HeroChipBrush");
            HeroStatusDot.Fill = (System.Windows.Media.Brush)FindResource("TextPlaceholderBrush");
            HeroStatusText.Foreground = (System.Windows.Media.Brush)FindResource("HeroSubBrush");
            HeroStatusText.Text = "未测";
        }

        HeroTestButton.Content = _activeProvider.IsTesting ? "测试中..." : "测试";
        HeroTestButton.IsEnabled = !_activeProvider.IsTesting;
    }

    private void ApplySearchFilter()
    {
        // 已同步到最新关键字，取消待触发的防抖过滤，避免重复刷新列表。
        _searchDebouncer.Cancel();

        var standby = _allProviders.Where(p => !p.IsActive);
        List<Provider> visible;
        if (string.IsNullOrWhiteSpace(_searchKeyword))
        {
            visible = standby.ToList();
        }
        else
        {
            var keyword = _searchKeyword.Trim();
            visible = standby.Where(p =>
                p.MatchesSearchKeyword(keyword) ||
                (p.GetEffectiveTestModel(_cachedSettings)?.Contains(keyword, StringComparison.OrdinalIgnoreCase) ?? false)
            ).ToList();
        }

        ProvidersItemsControl.ItemsSource = visible;
        if (visible.Count == 0)
        {
            EmptyListTextBlock.Text = string.IsNullOrWhiteSpace(_searchKeyword)
                ? (_activeProvider is null ? "暂无供应商，点击右上角新增" : "暂无备用线路")
                : "未找到匹配的备用供应商";
            EmptyListTextBlock.Visibility = Visibility.Visible;
        }
        else
        {
            EmptyListTextBlock.Visibility = Visibility.Collapsed;
        }
    }

    private void SearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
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
        // 输入停顿后再过滤，避免输入法拼写期逐字重建列表。
        _searchDebouncer.Restart();
    }

    private int GetNextSortOrder()
    {
        var providers = _databaseService.GetProviders(_currentToolType);
        return providers.Count == 0 ? 1 : providers.Max(p => p.SortOrder) + 1;
    }

    private static string BuildOpenUrl(string input)
    {
        var normalized = input;
        if (!Regex.IsMatch(normalized, @"^[a-z][a-z0-9+\-.]*://", RegexOptions.IgnoreCase))
        {
            normalized = $"https://{normalized}";
        }

        return Regex.Replace(
            normalized,
            @"/v1/?(?=($|[?#]))",
            string.Empty,
            RegexOptions.IgnoreCase);
    }
}
