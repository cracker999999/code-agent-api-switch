using System.Diagnostics;
using System.Text.RegularExpressions;
using APISwitch.Extensions;
using APISwitch.Models;
using APISwitch.Services;
using APISwitch.UI.Services;
using APISwitch.UI.Views;
using APISwitch.Utilities;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace APISwitch.UI;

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
    private readonly TranslateTransform _providerDropIndicatorTransform;
    private readonly DispatcherTimer _providerAutoScrollTimer;
    private readonly SearchDebouncer _searchDebouncer;
    private readonly ProviderDragController _providerDragController;
    private ModelSearchPanel? _modelSearchPanel;
    private bool _initialProvidersLoaded;

    private WorkspacePage _currentPage = WorkspacePage.Providers;
    private int _currentToolType;
    private readonly List<Provider>[] _providersByTool = [[], [], []];
    private List<Provider> _allProviders = [];
    private Provider? _activeProvider;
    // 测试状态按供应商 Id 记在窗口上，搜索过滤或刷新重建列表后按钮仍能恢复为“测试中”。
    private readonly HashSet<int> _testingProviderIds = [];
    private string _searchKeyword = string.Empty;
    private AppSettings _cachedSettings;

    private static readonly DataFormat<string> ProviderDragFormat =
        DataFormat.CreateStringApplicationFormat("APISwitch.Provider");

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

        _providerDropIndicatorTransform = new TranslateTransform();
        ProviderDropInsertionIndicator.RenderTransform = _providerDropIndicatorTransform;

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

        DragDrop.SetAllowDrop(this, true);
        DragDrop.AddDragOverHandler(this, MainWindow_DragOver);
        DragDrop.AddDragLeaveHandler(this, MainWindow_DragLeave);
        DragDrop.AddDropHandler(this, MainWindow_Drop);

        UpdateRailSelection();
        Opened += MainWindow_Opened;
    }

    private void MainWindow_Opened(object? sender, EventArgs e)
    {
        if (_initialProvidersLoaded)
        {
            return;
        }

        _initialProvidersLoaded = true;
        LoadProviders();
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

    public void OpenSessionManagerWindow()
    {
        ShowAndActivate();
        var providerId = SessionService.GetProviderIdForToolType(_currentToolType);
        if (_currentPage == WorkspacePage.Sessions && SubPageHost.Content is SessionView existingView)
        {
            _ = existingView.SelectProviderAsync(providerId);
            return;
        }

        SwitchPage(WorkspacePage.Sessions, providerId);
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (global::Avalonia.Application.Current is App app && app.HasStatusIcon && !app.IsExitRequested)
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

    private void MainWindow_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && DrawerOverlay.IsVisible)
        {
            CloseDrawer();
            e.Handled = true;
        }
    }

    // ==================== 左侧导轨与单窗切页（模型页保留查询状态） ====================

    private void RailProvidersButton_Click(object? sender, RoutedEventArgs e) => SwitchPage(WorkspacePage.Providers);
    private void RailSessionsButton_Click(object? sender, RoutedEventArgs e) => SwitchPage(WorkspacePage.Sessions);
    private void RailPromptsButton_Click(object? sender, RoutedEventArgs e) => SwitchPage(WorkspacePage.Prompts);
    private void RailModelsButton_Click(object? sender, RoutedEventArgs e) => SwitchPage(WorkspacePage.Models);
    private void RailSettingsButton_Click(object? sender, RoutedEventArgs e) => SwitchPage(WorkspacePage.Settings);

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
            SubPageHost.IsVisible = false;
            ProvidersPage.IsVisible = true;
            Title = "APISwitch";
            // ProvidersPage 切走时仅隐藏未销毁，且所有增删改与设置保存均已即时刷新，仅首次未加载时兜底拉取。
            if (!_initialProvidersLoaded)
            {
                _initialProvidersLoaded = true;
                LoadProviders();
            }

            return;
        }

        ProvidersPage.IsVisible = false;
        SubPageHost.IsVisible = true;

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

    private static void SetRailButtonState(Button button, bool isSelected)
    {
        button.Classes.Set("selected", isSelected);
    }

    // ==================== 三工具切换 ====================

    private void CodexTabButton_Click(object? sender, RoutedEventArgs e) => SwitchTool(0);
    private void ClaudeTabButton_Click(object? sender, RoutedEventArgs e) => SwitchTool(1);
    private void GrokTabButton_Click(object? sender, RoutedEventArgs e) => SwitchTool(2);

    private void SwitchTool(int toolType)
    {
        if (_currentToolType == toolType)
        {
            return;
        }

        _currentToolType = toolType;
        ProvidersScrollViewer.ScrollToHome();
        ApplyCurrentToolView(refreshTray: false);
    }

    // ==================== 窗内右侧抽屉（新增 / 编辑供应商） ====================

    private void AddProviderButton_Click(object? sender, RoutedEventArgs e)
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
        DrawerOverlay.IsVisible = true;
    }

    private void CloseDrawer()
    {
        if (DrawerHost.Content is ProviderDrawer drawer)
        {
            drawer.DisposeView();
        }

        DrawerHost.Content = null;
        DrawerOverlay.IsVisible = false;
    }

    private void DrawerBackdrop_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        CloseDrawer();
    }

    // ==================== Hero 主卡交互 ====================

    private void ActiveHeroCard_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.ClickCount != 2 || _activeProvider is null)
        {
            return;
        }

        if (IsClickFromInteractiveElement(e.Source as StyledElement, ActiveHeroCard))
        {
            return;
        }

        OpenEditProviderDrawer(_activeProvider);
        e.Handled = true;
    }

    private void HeroBaseUrlButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_activeProvider is not null)
        {
            OpenProviderBaseUrl(_activeProvider);
        }
    }

    private async void HeroModelButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_activeProvider is null || string.IsNullOrWhiteSpace(_activeProvider.TestModelDisplay))
        {
            return;
        }

        await ClipboardService.CopyTextAsync(this, _activeProvider.TestModelDisplay);
    }

    private void HeroTestButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_activeProvider is not null)
        {
            _ = TestProviderAsync(_activeProvider);
        }
    }

    private void HeroEditButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_activeProvider is not null)
        {
            OpenEditProviderDrawer(_activeProvider);
        }
    }

    private void HeroMoreButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_activeProvider is null || sender is not Button button)
        {
            return;
        }

        var provider = _activeProvider;
        var deleteItem = new MenuItem
        {
            Header = "删除   ✕",
            Foreground = GetBrush("DangerBrush")
        };
        deleteItem.Click += async (_, _) => await DeleteProviderAsync(provider);

        var flyout = new MenuFlyout { Items = { deleteItem } };
        flyout.ShowAt(button);
    }

    // ==================== 供应商卡片交互与 ··· 菜单 ====================

    private void BaseUrlButton_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: Provider provider })
        {
            OpenProviderBaseUrl(provider);
        }
    }

    private async void ModelNameButton_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: Provider provider } ||
            string.IsNullOrWhiteSpace(provider.TestModelDisplay))
        {
            return;
        }

        await ClipboardService.CopyTextAsync(this, provider.TestModelDisplay);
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
            _ = DialogService.ShowErrorAsync(this, "错误", $"打开链接失败：{ex.Message}");
        }
    }

    private async void ActivateProviderButton_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: Provider provider } || provider.IsActive)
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
            await DialogService.ShowErrorAsync(this, "启用失败", ex.Message);
        }
    }

    private void TestProviderButton_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: Provider provider })
        {
            _ = TestProviderAsync(provider);
        }
    }

    private async Task TestProviderAsync(Provider provider)
    {
        _testingProviderIds.Add(provider.Id);
        LoadProviders();

        try
        {
            var result = await _apiTestService.TestProviderAsync(provider);
            _testingProviderIds.Remove(provider.Id);
            if (result.Success)
            {
                _databaseService.UpdateTestStatus(provider.Id, 1);
                LoadProviders();
                await DialogService.ShowInfoAsync(this, "测试成功", $"供应商：{provider.Name}\n响应时间：{result.ResponseTimeMs ?? 0} ms");
                return;
            }

            _databaseService.UpdateTestStatus(provider.Id, 2);
            LoadProviders();
            await DialogService.ShowErrorAsync(this, "测试失败", $"供应商：{provider.Name}\n{result.Message}");
        }
        catch (Exception ex)
        {
            _testingProviderIds.Remove(provider.Id);
            _databaseService.UpdateTestStatus(provider.Id, 2);
            LoadProviders();
            await DialogService.ShowErrorAsync(this, "测试失败", $"供应商：{provider.Name}\n测试过程异常：{ex.Message}");
        }
    }

    private void EditProviderButton_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: Provider provider })
        {
            OpenEditProviderDrawer(provider);
        }
    }

    private void MoreActionsButton_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: Provider provider } button)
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

        var moveUpItem = new MenuItem { Header = "上移   ↑", IsEnabled = visibleIndex > 0 };
        moveUpItem.Click += (_, _) => MoveProviderInVisibleList(provider, -1);

        var moveDownItem = new MenuItem { Header = "下移   ↓", IsEnabled = visibleIndex >= 0 && visibleIndex < visibleList.Count - 1 };
        moveDownItem.Click += (_, _) => MoveProviderInVisibleList(provider, 1);

        var deleteItem = new MenuItem { Header = "删除   ✕", Foreground = GetBrush("DangerBrush") };
        deleteItem.Click += async (_, _) => await DeleteProviderAsync(provider);

        var flyout = new MenuFlyout { Items = { moveUpItem, moveDownItem, deleteItem } };
        flyout.ShowAt(button);
    }

    private void ProviderCard_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.ClickCount != 2 || sender is not Control { DataContext: Provider provider } card)
        {
            return;
        }

        if (IsClickFromInteractiveElement(e.Source as StyledElement, card))
        {
            return;
        }

        OpenEditProviderDrawer(provider);
        e.Handled = true;
    }

    private async Task DeleteProviderAsync(Provider provider)
    {
        var confirmed = await DialogService.ConfirmAsync(this, "删除确认", $"确认删除供应商“{provider.Name}”吗？");
        if (!confirmed)
        {
            return;
        }

        _databaseService.DeleteProvider(provider.Id);
        LoadProviders();
    }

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
        return anchorFullIndex < 0 || draggedFullIndex < 0 ? -1 : anchorFullIndex;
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

    // ==================== 拖拽排序 ====================

    private IReadOnlyList<Provider> LoadedProviders =>
        ProvidersItemsControl.ItemsSource as IReadOnlyList<Provider> ?? [];

    private void ProviderDragHandle_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: Provider } handle ||
            !e.Pointer.IsPrimary ||
            !e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed)
        {
            return;
        }

        var startPoint = e.GetPosition(ProvidersItemsControl);
        _providerDragController.BeginHandlePress(startPoint.X, startPoint.Y);
        e.Pointer.Capture(handle);
        e.Handled = true;
    }

    private async void ProviderDragHandle_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (sender is not Control { DataContext: Provider provider } handle ||
            !e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed)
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
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(ProviderDragFormat, provider.Id.ToString()));
            await DragDrop.DoDragDropAsync(e, data, DragDropEffects.Move);
        }
        catch (Exception ex)
        {
            await DialogService.ShowErrorAsync(this, "拖拽失败", $"调整供应商顺序失败：{ex.Message}");
        }
        finally
        {
            e.Pointer.Capture(null);
            _providerDragController.EndDrag();
        }
    }

    private void ProviderDragHandle_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        _providerDragController.ReleaseHandle();
        e.Pointer.Capture(null);
    }

    private void ProviderDragHandle_PointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        _providerDragController.ReleaseHandle();
    }

    private void MainWindow_DragOver(object? sender, DragEventArgs e)
    {
        if (!TryGetDraggedProviderId(e.DataTransfer, out var providerId) ||
            !_providerDragController.IsDraggingProvider(providerId))
        {
            return;
        }

        UpdateProviderDragTarget(e);
        e.DragEffects = DragDropEffects.Move;
        e.Handled = true;
    }

    private void MainWindow_DragLeave(object? sender, DragEventArgs e)
    {
        var position = e.GetPosition(this);
        if (_providerDragController.HasActiveDrag &&
            (position.X < 0 || position.X > Bounds.Width || position.Y < 0 || position.Y > Bounds.Height))
        {
            UpdateProviderDragTarget(e);
            e.Handled = true;
        }
    }

    private void MainWindow_Drop(object? sender, DragEventArgs e)
    {
        if (!TryGetDraggedProviderId(e.DataTransfer, out var providerId) ||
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

        e.DragEffects = hasTarget ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
        _providerDragController.EndDrag();
    }

    private void UpdateProviderDragTarget(DragEventArgs e)
    {
        var viewportPosition = e.GetPosition(ProvidersScrollViewer);
        _providerDragController.UpdateTarget(
            LoadedProviders,
            viewportPosition.X,
            viewportPosition.Y,
            viewportPosition.Y + ProvidersScrollViewer.Offset.Y);
    }

    private static bool TryGetDraggedProviderId(IDataTransfer data, out int providerId)
    {
        return int.TryParse(data.TryGetValue(ProviderDragFormat), out providerId) && providerId > 0;
    }

    private ProviderCardGeometry? GetProviderCardGeometry(int index)
    {
        var container = ProvidersItemsControl.ContainerFromIndex(index);
        var card = container?
            .GetSelfAndVisualDescendants()
            .OfType<Border>()
            .FirstOrDefault(item => item.Name == "ProviderCard");
        var cardTop = card?.TranslatePoint(new Point(0, 0), ProvidersScrollViewer);
        if (card is null || cardTop is null)
        {
            return null;
        }

        return new ProviderCardGeometry(cardTop.Value.Y + ProvidersScrollViewer.Offset.Y, card.Bounds.Height);
    }

    private ProviderDragScrollState GetProviderDragScrollState()
    {
        var offset = ProvidersScrollViewer.Offset;
        var maxOffsetY = Math.Max(0, ProvidersScrollViewer.Extent.Height - ProvidersScrollViewer.Viewport.Height);
        return new ProviderDragScrollState(
            ProvidersScrollViewer.Bounds.Width,
            ProvidersScrollViewer.Bounds.Height,
            offset.Y,
            maxOffsetY,
            ProviderDropInsertionIndicator.Height);
    }

    private void SetProviderDropIndicator(double? offset)
    {
        if (offset is not double indicatorOffset)
        {
            ProviderDropInsertionIndicator.IsVisible = false;
            return;
        }

        _providerDropIndicatorTransform.Y = indicatorOffset;
        ProviderDropInsertionIndicator.IsVisible = true;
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

        if (direction < 0)
        {
            ProvidersScrollViewer.LineUp();
        }
        else
        {
            ProvidersScrollViewer.LineDown();
        }

        _providerDragController.CompleteAutoScrollTick(LoadedProviders);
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

        if (refreshTray && global::Avalonia.Application.Current is App app)
        {
            app.RefreshTrayTooltip(_databaseService);
        }
    }

    private void UpdateRouteTile(
        int toolType,
        List<Provider> list,
        Button tile,
        TextBlock header,
        Ellipse dot,
        TextBlock countText,
        TextBlock nameText,
        TextBlock modelText)
    {
        var isSelected = _currentToolType == toolType;
        tile.Classes.Set("selected", isSelected);
        header.Foreground = GetBrush(isSelected ? "AccentTextBrush" : "TextMutedBrush");

        countText.Text = $"{list.Count} 供应商";
        var active = list.FirstOrDefault(p => p.IsActive);
        if (active is null)
        {
            nameText.Text = "未启用";
            modelText.Text = "—";
            dot.Fill = GetBrush("TextPlaceholderBrush");
            return;
        }

        nameText.Text = active.Name;
        modelText.Text = active.GetEffectiveTestModel(_cachedSettings);
        dot.Fill = GetBrush(active.TestStatus switch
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
            ActiveHeroCard.IsVisible = false;
            return;
        }

        ActiveHeroCard.IsVisible = true;
        HeroNameTextBlock.Text = _activeProvider.Name;
        HeroBaseUrlButton.Content = _activeProvider.BaseUrl;
        HeroModelButton.Content = _activeProvider.TestModelDisplay;

        HeroAdapterText.Text = _activeProvider.AdapterDisplay;
        HeroAdapterBadge.IsVisible = _activeProvider.UsesProxy;

        HeroRemarkTextBlock.Text = _activeProvider.Remark;
        HeroRemarkTextBlock.IsVisible = _activeProvider.HasRemark;

        if (_activeProvider.TestStatus == 1)
        {
            HeroStatusBadge.Background = GetBrush("HeroChipBrush");
            HeroStatusDot.Fill = GetBrush("OkBrush");
            HeroStatusText.Foreground = GetBrush("OkBrush");
            HeroStatusText.Text = "正常";
        }
        else if (_activeProvider.TestStatus == 2)
        {
            HeroStatusBadge.Background = GetBrush("DangerSoftBrush");
            HeroStatusDot.Fill = GetBrush("DangerBrush");
            HeroStatusText.Foreground = GetBrush("DangerBrush");
            HeroStatusText.Text = "失败";
        }
        else
        {
            HeroStatusBadge.Background = GetBrush("HeroChipBrush");
            HeroStatusDot.Fill = GetBrush("TextPlaceholderBrush");
            HeroStatusText.Foreground = GetBrush("HeroSubBrush");
            HeroStatusText.Text = "未测";
        }

        HeroTestButton.Content = _activeProvider.IsTesting ? "测试中..." : "测试";
        HeroTestButton.IsEnabled = !_activeProvider.IsTesting;
    }

    private void ApplySearchFilter()
    {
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
            EmptyListTextBlock.IsVisible = true;
        }
        else
        {
            EmptyListTextBlock.IsVisible = false;
        }
    }

    private void SearchTextBox_TextChanged(object? sender, TextChangedEventArgs e)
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
        _searchDebouncer.Restart();
    }

    private static bool IsClickFromInteractiveElement(StyledElement? source, StyledElement container)
    {
        var current = source;
        while (current is not null && current != container)
        {
            if (current is Button)
            {
                return true;
            }

            current = current.Parent;
        }

        return false;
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

    private IBrush GetBrush(string resourceKey)
    {
        return this.TryFindResource(resourceKey, out var res) && res is IBrush brush
            ? brush
            : Brushes.Transparent;
    }
}
