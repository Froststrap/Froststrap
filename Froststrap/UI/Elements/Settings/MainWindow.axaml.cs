// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Avalonia.LogicalTree;
using Avalonia.Controls.Notifications;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.UI.Controls;
using Froststrap.UI.Elements.Controls;
using Froststrap.UI.Elements.Settings.Pages;
using Froststrap.UI.Elements.Settings.Pages.FastFlags;
using Froststrap.UI.Elements.Settings.Pages.GlobalSettings;
using Froststrap.UI.Elements.Settings.Pages.Mods;
using Froststrap.UI.Utility;
using Froststrap.UI.ViewModels.Settings;
using Froststrap.UI.ViewModels.Settings.FastFlags;
using Froststrap.UI.ViewModels.Settings.GlobalSettings;
using Froststrap.UI.ViewModels.Settings.Mods;
using LucideAvalonia.Enum;
using System.ComponentModel;

namespace Froststrap.UI.Elements.Settings;

internal sealed partial class MainWindow : Base.AvaloniaWindow, ILanguageAware, IDisposable
{
    protected override bool ApplyTopPadding => false;
    public static MainWindow? Instance { get; private set; }

    public static bool IsStagingPages { get; private set; }

    private static readonly FluentEntranceTransition pageTransition = new() { VerticalOffset = 40, Duration = TimeSpan.FromMilliseconds(250) };
    private CancellationTokenSource? pageTransitionCts;
    private Control? currentPageView;
    private readonly Dictionary<Control, object> hostedPages = [];
    private bool disposed;

    public static void OnShown(Control page, Action action)
    {
        page.AttachedToVisualTree += (_, _) =>
        {
            if (!IsStagingPages && page.IsVisible)
                action();
        };

        page.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && page.IsVisible && !IsStagingPages && TopLevel.GetTopLevel(page) is not null)
                action();
        };
    }

    private static bool DetachWhenHidden(Control view) => view is ModGeneratorPage or CommunityModsPage;

    public static WindowNotificationManager? NotificationManager { get; private set; }

    public static void NavigateToIntegrations()
    {
        Instance?._viewModel?.NavigateToIntegrationsCommand.Execute(null);
    }

    private static Models.Persistable.WindowState State => App.State.Prop.SettingsWindow;
    private readonly MainWindowViewModel? _viewModel;

    // Size and position of the window when it is not maximized.
    // A maximized window reports the full screen size, so it must not be saved as the normal size.
    private Size _normalSize;
    private PixelPoint _normalPosition;

    public NextAction CloseAction => _viewModel?.CloseAction ?? NextAction.Terminate;
    private readonly HashSet<string> _indexedPageTags = [];
    private readonly Dictionary<string, WeakReference<Control>> _indexedViews = [];
    private readonly SearchIndexBuilder _searchIndexBuilder = new();
    private bool _isIndexingAllPagesStarted;
    private SearchDialog? _searchOverlay;
    private readonly ConditionalWeakTable<object, Control> _pageViews = new();
    private EventHandler? _remoteDataHandler;

    private void ToggleSidebar(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        NavView.IsPaneOpen = !NavView.IsPaneOpen;

    private const double NotificationHeight = 80;
    private const double NotificationSpacing = 15;
    private const double NotificationSlideDistance = 500;
    private const int MaxVisibleNotifications = 3;
    private readonly List<NotificationEntry> _notifications = [];
    private sealed class NotificationEntry
    {
        public required Border Element { get; init; }
        public required TranslateTransform Transform { get; init; }
        public CancellationTokenSource? TimeoutCts { get; set; }
    }

    public MainWindow()
    {
        Instance = this;
        InitializeComponent();
        LanguageObservers.Track(this);

        _viewModel = new MainWindowViewModel();
        DataContext = _viewModel;

        _viewModel.RequestSaveNoticeEvent += (_, _) => ShowSaveNotification();
        _viewModel.RequestCloseWindowEvent += (_, _) => Close();
        _viewModel.SearchBar.SearchResultSelected += (_, item) => OnSearchResultSelected(item);

        App.Logger.Debug("Initializing settings window");

        App.GlobalSettings.LoadedChanged += OnGlobalSettingsLoadedChanged;
        UpdateGbsEnabled();

        LoadState();
        TrackNormalBounds();

        _remoteDataHandler = OnRemoteDataLoaded;
        App.RemoteData.Subscribe(_remoteDataHandler);

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;

        this.Closing += MainWindow_Closing;
        this.Closed += MainWindow_Closed;

        Dispatcher.UIThread.Post(() =>
        {
            if (_viewModel == null) return;
            UpdatePageView(_viewModel.CurrentPage);
            UpdateSelectedNavigationViewItem(_viewModel.SelectedPage);

            _ = PrewarmPagesAsync();
        }, DispatcherPriority.Loaded);

#if DEBUG
        AddHandler(KeyDownEvent, OnPreviewKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.F3 || e.KeyModifiers != KeyModifiers.None)
            return;

        if (this.FindControl<Grid>("RootGrid") is { } rootGrid)
            PerformanceOverlay.Toggle(this, rootGrid);

        e.Handled = true;
#endif
    }

    public void OnLanguageChanged()
    {
        _indexedPageTags.Clear();
        _searchIndexBuilder.Clear();
        _viewModel?.SearchBar.SetSearchIndex([]);
        _isIndexingAllPagesStarted = false;
    }

    private void OnGlobalSettingsLoadedChanged(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(UpdateGbsEnabled);
    }

    private void UpdateGbsEnabled()
    {
        _viewModel?.RefreshGbsEnabled();

        bool enabled = _viewModel?.GBSEnabled ?? App.GlobalSettings.Loaded;
        gbs.Opacity = enabled ? 1 : 0.5;
        gbs.IsEnabled = enabled;
    }

    private static List<string> GetPrewarmPages()
    {
        // the mod generator isn't prewarmed: its glyph previews cost ~30MB and are only built while it's on screen anyway
        List<string> pages = ["integrations", "appearance", "fastflags", "mods", "shortcuts", "playersettings", "studiosettings", "froststrapsettings"];

        if (BootstrapperViewModel.HasFreshRegionCache())
            pages.Insert(1, "bootstrapper");

        return pages;
    }

    private async Task PrewarmPagesAsync()
    {
        await Task.Delay(400);

        var host = this.FindControl<Panel>("PageHost");
        if (host == null || _viewModel == null)
            return;

        foreach (string pageTag in GetPrewarmPages())
        {
            if (_viewModel == null || Instance != this)
                return;

            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);

            try
            {
                if (_viewModel.PrewarmPage(pageTag) is not { } viewModel)
                    continue;

                var view = ResolveViewForViewModel(viewModel);
                if (view == null)
                    continue;

                view.DataContext = viewModel;
                _pageViews.AddOrUpdate(viewModel, view);

                view.Opacity = 0;
                view.IsHitTestVisible = false;
                view.ZIndex = -1;

                IsStagingPages = true;
                try
                {
                    host.Children.Add(view);
                    hostedPages[view] = viewModel;
                }
                finally
                {
                    IsStagingPages = false;
                }

                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);

                if (!ReferenceEquals(currentPageView, view))
                {
                    view.IsVisible = false;
                    view.ClearValue(OpacityProperty);
                    view.ClearValue(IsHitTestVisibleProperty);
                    view.ClearValue(ZIndexProperty);
                }

                _indexedViews[pageTag] = new(view);

                if (!_indexedPageTags.Contains(pageTag) && _pageInfo.TryGetValue(pageTag, out var info))
                {
                    IndexPage(view, pageTag, info.Title(), info.Icon);
                    _indexedPageTags.Add(pageTag);
                }
            }
            catch (Exception ex)
            {
                App.Logger.Warn($"Couldn't prepare the {pageTag} page: {ex.Message}");
            }

            await Task.Delay(50);
        }

        App.Logger.Info("Prepared settings pages in the background");
    }

    private SearchDialog? EnsureSearchOverlay()
    {
        if (_viewModel == null)
            return null;

        if (_searchOverlay != null)
            return _searchOverlay;

        var overlay = new SearchDialog();
        overlay.Subscribe(_viewModel.SearchBar);
        overlay.Dismissed += (_, _) => overlay.Hide();

        Grid.SetRow(overlay, 0);
        Grid.SetRowSpan(overlay, 3);
        overlay.ZIndex = 2000;

        if (this.FindControl<Grid>("RootGrid") is { } rootGrid)
            rootGrid.Children.Add(overlay);

        _searchOverlay = overlay;
        return overlay;
    }

    public void ShowCommunityModInfo(CommunityMod mod)
    {
        if (this.FindControl<Grid>("RootGrid") is not { } rootGrid)
            return;

        var overlay = new CommunityModInfoOverlay(mod);
        Grid.SetRow(overlay, 0);
        Grid.SetRowSpan(overlay, 3);
        overlay.ZIndex = 2000;

        App.FrostRPC?.SetDialog($"Viewing {mod.Name}");
        overlay.Dismissed += (_, _) =>
        {
            rootGrid.Children.Remove(overlay);
            App.FrostRPC?.ClearDialog();
        };

        rootGrid.Children.Add(overlay);
    }

    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        // Maximize only after the window is open, so that it uses the correct screen and work area
        if (State.Maximized)
            this.WindowState = Avalonia.Controls.WindowState.Maximized;

        NotificationManager = new WindowNotificationManager(TopLevel.GetTopLevel(this))
        {
            Position = NotificationPosition.TopRight,
            MaxItems = 3
        };
    }

    public void StartIndexingAllPagesIfNeeded()
    {
        if (_isIndexingAllPagesStarted) return;
        _isIndexingAllPagesStarted = true;
        _ = IndexMissingPagesAsync();
    }

    private void TitleBarGrid_PointerPressed(object sender, PointerPressedEventArgs e) =>
        TitleBarDrag.HandlePointerPressed(this, e);

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_viewModel == null) return;

        if (e.PropertyName == nameof(MainWindowViewModel.CurrentPage))
        {
            UpdatePageView(_viewModel.CurrentPage);
        }
        else if (e.PropertyName == nameof(MainWindowViewModel.SelectedPage))
        {
            UpdateSelectedNavigationViewItem(_viewModel.SelectedPage);
        }
    }

    private void OnRemoteDataLoaded(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var data = App.RemoteData.Prop;
            if (data is null) return;

            bool show = data.AlertEnabled && !string.IsNullOrWhiteSpace(data.AlertContent);
            AlertBar.IsVisible = show;
            AlertBar.IsOpen = show;

            if (!show)
                return;

            AlertBar.Message = data.AlertContent;
            AlertBar.Severity = data.AlertSeverity;
        });
    }

    private SearchBarItem? _pendingSearchScrollItem;

    private void OnSearchResultSelected(SearchBarItem item)
    {
        _searchOverlay?.Hide();

        _pendingSearchScrollItem = item;

        if (_viewModel?.SelectedPage != item.PageTag)
        {
            SaveCurrentPage();

            var action = GetNavigationAction(item.PageTag ?? "");
            action?.Invoke();
        }
        else
        {
            ScrollToSearchItem(item);
        }
    }

    private Action? GetNavigationAction(string pageTag)
    {
        return pageTag switch
        {
            "home" => () => _viewModel?.NavigateToHomeCommand.Execute(null),
            "integrations" => () => _viewModel?.NavigateToIntegrationsCommand.Execute(null),
            "bootstrapper" => () => _viewModel?.NavigateToBootstrapperCommand.Execute(null),
            "playersettings" => () => _viewModel?.NavigateToPlayerSettingsCommand.Execute(null),
            "studiosettings" => () => _viewModel?.NavigateToStudioSettingsCommand.Execute(null),
            "froststrapsettings" => () => _viewModel?.NavigateToFroststrapSettingsCommand.Execute(null),
            "mods" => () => _viewModel?.NavigateToPresetModsCommand.Execute(null),
            "fastflags" => () => _viewModel?.NavigateToFastFlagsCommand.Execute(null),
            "appearance" => () => _viewModel?.NavigateToAppearanceCommand.Execute(null),
            "globalsettings" => () => _viewModel?.NavigateToGlobalSettingsCommand.Execute(null),
            "shortcuts" => () => _viewModel?.NavigateToShortcutsCommand.Execute(null),
            "quickplay" => () => _viewModel?.NavigateToQuickPlayCommand.Execute(null),
            _ => null
        };
    }

    private readonly Dictionary<string, (Func<string> Title, LucideIconNames Icon)> _pageInfo = new()
    {
        ["home"] = (() => Strings.Menu_Home_Title, LucideIconNames.House),
        ["integrations"] = (() => Strings.Menu_Integrations_Title, LucideIconNames.Plus),
        ["bootstrapper"] = (() => Strings.Menu_Bootstrapper_Title, LucideIconNames.Play),
        ["playersettings"] = (() => Strings.Menu_PlayerSettings_Title, LucideIconNames.Joystick),
        ["studiosettings"] = (() => Strings.Menu_StudioSettings_Title, LucideIconNames.Hammer),
        ["froststrapsettings"] = (() => Strings.Menu_FroststrapSettings_Title, LucideIconNames.Settings),
        ["mods"] = (() => Strings.Menu_PresetMods_Title, LucideIconNames.BookOpen),
        ["fastflags"] = (() => Strings.Menu_FastFlags_Title, LucideIconNames.Flag),
        ["appearance"] = (() => Strings.Menu_Appearance_Title, LucideIconNames.Palette),
        ["globalsettings"] = (() => Strings.Menu_GlobalSettings_Title, LucideIconNames.PenLine),
        ["shortcuts"] = (() => Strings.Common_Shortcuts, LucideIconNames.Link2)
    };

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Deliberate: page views are long-lived UI objects owned by the page host")]
    private void UpdatePageView(object? viewModel)
    {
        SaveCurrentPage();

        var host = this.FindControl<Panel>("PageHost");
        if (host == null || viewModel == null) return;

        string pageTag = _viewModel?.SelectedPage ?? "";
        bool isCachedView = _pageViews.TryGetValue(viewModel, out var view);
        view ??= ResolveViewForViewModel(viewModel);
        if (view == null) return;

        if (ReferenceEquals(currentPageView, view)) return;

        Control? previousView = currentPageView;
        bool keepPrevious = false;

        if (previousView != null)
        {
            hostedPages.TryGetValue(previousView, out var previousPageViewModel);
            bool previousCached = previousPageViewModel != null && _viewModel?.IsCachedPage(previousPageViewModel) == true;

            if (previousView.DataContext is IDisposable previousViewModel
                && !ReferenceEquals(previousViewModel, viewModel)
                && _viewModel?.IsCachedPage(previousViewModel) != true)
            {
                previousViewModel.Dispose();
            }

            keepPrevious = previousCached && !DetachWhenHidden(previousView);
            if (!keepPrevious)
            {
                host.Children.Remove(previousView);
                hostedPages.Remove(previousView);
            }
        }

        if (!isCachedView && _viewModel?.IsCachedPage(viewModel) == true)
            _pageViews.AddOrUpdate(viewModel, view);

        if (view.GetVisualParent() is Border staging && staging.Name == "OffscreenPrewarmCanvas")
            staging.Child = null;

        if (!ReferenceEquals(view.DataContext, viewModel))
            view.DataContext = viewModel;

        view.ClearValue(OpacityProperty);
        view.ClearValue(IsHitTestVisibleProperty);
        view.ClearValue(ZIndexProperty);

        currentPageView = view;

        if (!host.Children.Contains(view))
        {
            view.IsVisible = false;
            host.Children.Add(view);
        }
        hostedPages[view] = viewModel;

        foreach (var child in host.Children.ToList())
        {
            if (ReferenceEquals(child, view) || (keepPrevious && ReferenceEquals(child, previousView)))
                continue;

            if (hostedPages.TryGetValue(child, out var hostedViewModel) && _viewModel?.IsCachedPage(hostedViewModel) == true)
            {
                child.IsVisible = false;
            }
            else
            {
                host.Children.Remove(child);
                hostedPages.Remove(child);
            }
        }

        pageTransitionCts?.Cancel();
        pageTransitionCts?.Dispose();
        pageTransitionCts = new CancellationTokenSource();
        _ = RunPageTransition(keepPrevious ? previousView : null, view, pageTransitionCts.Token);

        Dispatcher.UIThread.Post(() =>
        {
            if (!string.IsNullOrEmpty(pageTag))
                _indexedViews[pageTag] = new(view);

            if (!string.IsNullOrEmpty(pageTag) && _pageInfo.TryGetValue(pageTag, out var info)
                && !_indexedPageTags.Contains(pageTag))
            {
                IndexPage(view, pageTag, info.Title(), info.Icon);
                _indexedPageTags.Add(pageTag);
            }

            if (_pendingSearchScrollItem != null)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    ScrollToSearchItem(_pendingSearchScrollItem);
                    _pendingSearchScrollItem = null;
                }, DispatcherPriority.Render);
            }
        }, DispatcherPriority.Background);
    }

    private async Task RunPageTransition(Control? from, Control to, CancellationToken token)
    {
        // the slide-in only applies its first frame on the next animation tick, so start hidden to avoid a flash
        if (!App.Settings.Prop.DisableAnimations)
            to.Opacity = 0;

        try
        {
            await pageTransition.Start(from, to, true, token);
        }
        catch (Exception ex)
        {
            App.Logger.Warn($"Page transition failed: {ex.Message}");
            to.IsVisible = true;
        }
        finally
        {
            to.ClearValue(OpacityProperty);

            if (from != null && !ReferenceEquals(currentPageView, from))
                from.IsVisible = false;
        }
    }

    private void NavView_ItemInvoked(object? sender, FANavigationViewItemInvokedEventArgs e)
    {
        if (e.InvokedItemContainer is FANavigationViewItem navItem && navItem.Tag is string tag)
        {
            if (tag == "about")
            {
                _viewModel?.OpenAboutCommand.Execute(null);

                if (_viewModel != null)
                {
                    string page = _viewModel.SelectedPage;

                    Dispatcher.UIThread.Post(
                        () => UpdateSelectedNavigationViewItem(page),
                        DispatcherPriority.Loaded);
                }

                return;
            }

            if (_viewModel != null && _viewModel.SelectedPage == tag)
            {
                return;
            }

            var action = GetNavigationAction(tag);
            action?.Invoke();
        }
    }

    private void OpenSearchOverlay(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_viewModel == null) return;

        RefreshOpenedPagesInIndex();
        StartIndexingAllPagesIfNeeded();

        EnsureSearchOverlay()?.Show();
    }

    private void RefreshOpenedPagesInIndex()
    {
        if (_viewModel == null) return;

        foreach (var (pageTag, reference) in _indexedViews)
        {
            if (!_indexedPageTags.Contains(pageTag)
                || !_pageInfo.TryGetValue(pageTag, out var info)
                || !reference.TryGetTarget(out var view)
                || view.DataContext is null)
                continue;

            _searchIndexBuilder.Remove(pageTag);
            _viewModel.SearchBar.SetSearchIndex([.. _viewModel.SearchBar.GetSearchIndex().Where(item => item.PageTag != pageTag)]);
            IndexPage(view, pageTag, info.Title(), info.Icon);
        }
    }

    private void UpdateSelectedNavigationViewItem(string selectedPage)
    {
        var navView = this.FindControl<FANavigationView>("NavView");
        if (navView == null) return;

        foreach (var item in navView.MenuItems)
        {
            if (item is FANavigationViewItem navItem && navItem.Tag is string tag && tag == selectedPage)
            {
                navView.SelectedItem = navItem;
                return;
            }
        }
    }

    private static Control? ResolveViewForViewModel(object viewModel) => viewModel switch
    {
        IntegrationsViewModel => new IntegrationsPage(),
        BootstrapperViewModel => new BootstrapperPage(),
        PlayerSettingsViewModel => new PlayerSettingsPage(),
        StudioSettingsViewModel => new StudioSettingsPage(),
        FroststrapSettingsViewModel => new FroststrapSettingsPage(),
        ModsPresetsViewModel => new ModsPresetsPage(),
        FastFlagsViewModel => new FastFlagsPage(),
        AppearanceViewModel => new AppearancePage(),
        GlobalSettingsViewModel => new GlobalSettingsPage(),
        ShortcutsViewModel => new ShortcutsPage(),
        QuickPlayViewModel => new QuickPlayPage(),
        HomeViewModel => new HomePage(),
        GlobalSettingsEditorViewModel => new GlobalSettingsEditor(),
        FastFlagEditorViewModel => new FastFlagEditor(),
        CommunityModsViewModel => new CommunityModsPage(),
        ModGeneratorViewModel => new ModGeneratorPage(),
        ModsViewModel => new ModsPage(),
        _ => null
    };

    public void LoadState()
    {
        double left = State.Left, top = State.Top;

        var screen = Screens.Primary?.Bounds;
        if (screen != null)
        {
            if (left > screen.Value.Width) left = 0;
            if (top > screen.Value.Height) top = 0;
        }

        if (State.Width > 0) this.Width = State.Width;
        if (State.Height > 0) this.Height = State.Height;

        if (left > 0 && top > 0)
        {
            this.WindowStartupLocation = WindowStartupLocation.Manual;
            this.Position = new PixelPoint((int)left, (int)top);
        }

        _normalSize = new Size(this.Width, this.Height);
        _normalPosition = this.Position;
    }

    private void TrackNormalBounds()
    {
        // Check the state after the event is done. While the window is being maximized,
        // the new position or size can arrive before WindowState changes.
        void Update() => Dispatcher.UIThread.Post(() =>
        {
            if (this.WindowState != Avalonia.Controls.WindowState.Normal)
                return;

            _normalPosition = this.Position;
            _normalSize = new Size(this.Width, this.Height);
        });

        this.PositionChanged += (_, _) => Update();

        this.PropertyChanged += (_, e) =>
        {
            if (e.Property == ClientSizeProperty)
                Update();
        };
    }

    private void ShowSaveNotification()
    {
        ShowNotification(
            Strings.Menu_SettingsSaved_Title,
            Strings.Menu_SettingsSaved_Message,
            FAInfoBarSeverity.Success,
            3000);
    }

    public static void ShowGlobalNotification(string title, string subtitle, FAInfoBarSeverity type, int timeout = 3000, LucideIconNames? icon = null)
    {
        Dispatcher.UIThread.Post(() => Instance?.ShowNotification(title, subtitle, type, timeout, icon));
    }

    public void ShowNotification(string title, string subtitle, FAInfoBarSeverity type, int timeout, LucideIconNames? customIcon = null)
    {
        var notificationPanel = this.FindControl<Panel>("NotificationPanel");
        if (notificationPanel == null) return;

        var iconSymbol = customIcon ?? (type == FAInfoBarSeverity.Success
            ? LucideIconNames.CircleCheck
            : LucideIconNames.TriangleAlert);

        var contentGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            Margin = new Thickness(0)
        };
        var icon = new LucideAvalonia.Lucide
        {
            Icon = type == FAInfoBarSeverity.Success ? LucideIconNames.Check : LucideIconNames.X,
            StrokeBrush = new SolidColorBrush(
                type == FAInfoBarSeverity.Success
                    ? Color.Parse("#00D084")
                    : Color.Parse("#FFB900")
            ),
            Margin = new Thickness(25, 15, 20, 15),
            FontSize = 20,
            Width = 20,
            Height = 20,
        };
        Grid.SetColumn(icon, 0);
        contentGrid.Children.Add(icon);

        var textPanel = new StackPanel { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Spacing = 2 };
        var titleText = new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, FontSize = 16, Margin = new Thickness(0, 2) };
        titleText.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("TextFillColorPrimaryBrush"));
        var subtitleText = new TextBlock { Text = subtitle, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2) };
        subtitleText.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("TextFillColorSecondaryBrush"));
        textPanel.Children.Add(titleText);
        textPanel.Children.Add(subtitleText);
        Grid.SetColumn(textPanel, 1);
        contentGrid.Children.Add(textPanel);

        var closeButton = new IconButton
        {
            Icon = LucideIconNames.X,
            IconSize = 12,
            CornerRadius = new CornerRadius(0, 10, 10, 0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8, 4, 8, 4),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            Margin = new Thickness(20, 0, 0, 0),
            Width = 50,
        };
        closeButton.Bind(IconButton.ForegroundProperty, new DynamicResourceExtension("TextFillColorSecondaryBrush"));
        Grid.SetColumn(closeButton, 2);
        contentGrid.Children.Add(closeButton);

        var transform = new TranslateTransform(App.Settings.Prop.DisableAnimations ? 0 : NotificationSlideDistance, 0);
        if (!App.Settings.Prop.DisableAnimations)
        {
            transform.Transitions =
            [
                new DoubleTransition { Property = TranslateTransform.XProperty, Duration = TimeSpan.FromMilliseconds(250), Easing = new QuarticEaseOut() },
                new DoubleTransition { Property = TranslateTransform.YProperty, Duration = TimeSpan.FromMilliseconds(200), Easing = new QuarticEaseOut() }
            ];
        }

        var notification = new Border
        {
            Margin = new Thickness(0, 15, 15, 0),
            MinWidth = 350,
            Height = NotificationHeight,
            CornerRadius = new CornerRadius(10),
            RenderTransform = transform,
            Child = new Surface
            {
                CornerRadius = new CornerRadius(10),
                [!Surface.BackgroundProperty] = new DynamicResourceExtension("NotificationBackgroundColor"),
                Content = contentGrid
            },
            BoxShadow = new BoxShadows(new BoxShadow { Blur = 10, OffsetY = 4, Color = Color.Parse("#40000000") }),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top
        };

        var entry = new NotificationEntry { Element = notification, Transform = transform };

        void Dismiss() => DismissNotification(entry);

        closeButton.Click += (s, e) => { e.Handled = true; Dismiss(); };
        notification.PointerPressed += (s, e) => { if (e.Source is IconButton) return; Dismiss(); };

        _notifications.Insert(0, entry);
        notificationPanel.Children.Add(notification);

        while (_notifications.Count > MaxVisibleNotifications)
            DismissNotification(_notifications[^1]);

        RepositionNotifications();

        var cts = new CancellationTokenSource();
        entry.TimeoutCts = cts;

        Dispatcher.UIThread.InvokeAsync(async () =>
        {
            if (!App.Settings.Prop.DisableAnimations)
            {
                await Task.Delay(50);
                if (cts.IsCancellationRequested) return;
                transform.X = 0;
            }

            await Task.Delay(timeout);
            if (!cts.IsCancellationRequested)
                Dismiss();
        });
    }

    private async void DismissNotification(NotificationEntry entry)
    {
        if (!_notifications.Remove(entry)) return;

        entry.TimeoutCts?.Cancel();
        RepositionNotifications();

        if (!App.Settings.Prop.DisableAnimations)
        {
            entry.Transform.X = NotificationSlideDistance;
            await Task.Delay(350);
        }

        var notificationPanel = this.FindControl<Panel>("NotificationPanel");
        if (notificationPanel != null && notificationPanel.Children.Contains(entry.Element))
            notificationPanel.Children.Remove(entry.Element);
    }

    private void RepositionNotifications()
    {
        for (var i = 0; i < _notifications.Count; i++)
            _notifications[i].Transform.Y = i * (NotificationHeight + NotificationSpacing);
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Deliberate: the view models and pages are long-lived UI objects owned by the indexed page tree")]
    private async Task IndexMissingPagesAsync()
    {
        if (_viewModel == null) return;

        var allPageTags = new List<string>
        {
            "home",
            "integrations",
            "bootstrapper",
            "playersettings",
            "studiosettings",
            "froststrapsettings",
            "mods",
            "appearance",
            "fastflags",
            "globalsettings",
            "shortcuts"
        };

        if (!_viewModel.GBSEnabled)
            allPageTags.Remove("globalsettings");

        var pagesToIndex = allPageTags.Where(tag => !_indexedPageTags.Contains(tag)).ToList();
        if (pagesToIndex.Count == 0) return;

        Dispatcher.UIThread.Post(() => _viewModel.SearchBar.IsIndexing = true);

        var stagingArea = this.FindControl<Border>("OffscreenIndexingCanvas");
        if (stagingArea == null)
        {
            App.Logger.Error("OffscreenIndexingCanvas not found");
            Dispatcher.UIThread.Post(() => _viewModel.SearchBar.IsIndexing = false);
            return;
        }

        stagingArea.IsVisible = true;

        try
        {
            foreach (var pageTag in pagesToIndex)
            {
                try
                {
                    object? vm = pageTag switch
                    {
                        "integrations" => new IntegrationsViewModel(),
                        "bootstrapper" => new BootstrapperViewModel(),
                        "playersettings" => new PlayerSettingsViewModel(),
                        "studiosettings" => new StudioSettingsViewModel(),
                        "froststrapsettings" => new FroststrapSettingsViewModel(),
                        "mods" => new ModsPresetsViewModel(),
                        "fastflags" => new FastFlagsViewModel(),
                        "appearance" => new AppearanceViewModel(),
                        "globalsettings" => new GlobalSettingsViewModel(),
                        "shortcuts" => new ShortcutsViewModel(),
                        _ => null
                    };

                    if (vm == null) continue;

                    IDisposable? trackedVm = vm as IDisposable;

                    Control? view = null;

                    try
                    {
                        view = ResolveViewForViewModel(vm);

                        if (view == null)
                            continue;

                        view.DataContext = vm;
                        trackedVm = null;
                    }
                    finally
                    {
                        trackedVm?.Dispose();
                    }

                    var container = new Border { Child = view };
                    IsStagingPages = true;
                    try
                    {
                        stagingArea.Child = container;
                    }
                    finally
                    {
                        IsStagingPages = false;
                    }

                    await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
                    await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);

                    var (title, icon) = _pageInfo[pageTag];
                    IndexPage(view, pageTag, title(), icon);
                    _indexedPageTags.Add(pageTag);

                    container.Child = null;
                    stagingArea.Child = null;
                    view.DataContext = null;
                    (vm as IDisposable)?.Dispose();
                    stagingArea.UpdateLayout();
                    await Task.Delay(30);
                }
                catch (Exception ex)
                {
                    App.Logger.Error($"Error indexing {pageTag}: {ex.Message}");
                }
            }
        }
        finally
        {
            stagingArea.IsVisible = false;
            Dispatcher.UIThread.Post(() =>
            {
                _viewModel.SearchBar.IsIndexing = false;
                _viewModel.SearchBar.RefreshSearchResults();
            });
        }
    }

    private void IndexPage(Control pageView, string pageTag, string pageTitle, LucideIconNames pageIcon)
    {
        if (_viewModel == null) return;

        try
        {
            var addedItems = _searchIndexBuilder.ScanRenderedPageForElements(pageView, pageTag);

            if (addedItems.Count > 0)
            {
                var navAction = GetNavigationAction(pageTag);
                foreach (var item in addedItems)
                {
                    item.PageName = pageTitle;
                    item.IconSymbol = pageIcon;
                    if (navAction != null)
                        item.NavigateAction = navAction;
                }

                _viewModel.SearchBar.SetSearchIndex([.. _viewModel.SearchBar.GetSearchIndex(), .. addedItems]);
            }
        }
        catch (Exception ex)
        {
            App.Logger.Error($"Failed to scan page {pageTag}: {ex.Message}");
        }
    }

    private void ScrollToSearchItem(SearchBarItem item)
    {
        try
        {
            if (currentPageView is not { } pageView) return;

            if (!string.IsNullOrWhiteSpace(item.ParentSectionName))
            {
                var parentExpander = pageView.GetLogicalDescendants()
                    .OfType<CardExpander>()
                    .FirstOrDefault(ce => (ce.Header as string) == item.ParentSectionName);

                parentExpander?.IsExpanded = true;
            }

            Control? targetControl = null;

            switch (item.Category)
            {
                case "Section":
                    targetControl = pageView.GetLogicalDescendants()
                        .OfType<CardExpander>()
                        .FirstOrDefault(ce => (ce.Header as string) == item.DisplayName);
                    break;

                case "Setting":
                    targetControl = pageView.GetLogicalDescendants()
                        .OfType<OptionControl>()
                        .FirstOrDefault(oc => oc.Header == item.DisplayName);
                    break;

                case "Action":
                    targetControl = pageView.GetLogicalDescendants()
                        .OfType<CardAction>()
                        .FirstOrDefault(ca => (ca.Content as string) == item.DisplayName);
                    break;

                case "Label":
                    targetControl = pageView.GetLogicalDescendants()
                        .OfType<TextBlock>()
                        .FirstOrDefault(tb => tb.Text == item.DisplayName);
                    break;
            }

            targetControl?.BringIntoView();
        }
        catch (Exception ex)
        {
            App.Logger.Error($"Failed scrolling to item: {ex.Message}");
        }
    }

    private void SaveWindowState()
    {
        bool isNormal = this.WindowState == Avalonia.Controls.WindowState.Normal;
        var size = isNormal ? new Size(this.Width, this.Height) : _normalSize;
        var position = isNormal ? this.Position : _normalPosition;

        State.Maximized = this.WindowState == Avalonia.Controls.WindowState.Maximized;
        State.Width = size.Width;
        State.Height = size.Height;
        State.Left = position.X;
        State.Top = position.Y;

        App.State.SaveSetting(nameof(App.State.Prop.SettingsWindow));
    }

    private void SaveCurrentPage()
    {
        if (_viewModel?.CurrentPage != null)
        {
            App.State.Prop.LastPage = _viewModel.CurrentPage.GetType().FullName;
            App.State.SaveSetting("LastPage");
        }
    }

    public void Dispose()
    {
        if (this.disposed)
            return;

        this.disposed = true;

        pageTransitionCts?.Cancel();
        pageTransitionCts?.Dispose();
        pageTransitionCts = null;

        _viewModel?.Dispose();
    }

    #region Event Handlers

    private async void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (MainWindowViewModel.HasUnsavedChanges)
        {
            e.Cancel = true;

            // owned by this window, so it can't open behind it or get attached to another one
            var result = await Frontend.ShowMessageBox(
                Strings.Menu_UnsavedChangesPrompt,
                MessageBoxImage.Warning,
                MessageBoxButton.YesNoCancel,
                owner: this
            );

            if (result == MessageBoxResult.Yes)
                _viewModel?.SaveSettings();
            else if (result == MessageBoxResult.Cancel)
                return;

            SaveWindowState();

            this.Closing -= MainWindow_Closing;
            this.Close();
            return;
        }

        SaveWindowState();
        SaveCurrentPage();
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        App.GlobalSettings.LoadedChanged -= OnGlobalSettingsLoadedChanged;
        Dispose();

        if (_remoteDataHandler != null)
        {
            App.RemoteData.Unsubscribe(_remoteDataHandler);
            _remoteDataHandler = null;
        }

        _viewModel?.DisposePages();

        NotificationManager = null;
        Instance = null;
        App.SettingsOpen = false;

        _ = Task.Run(() =>
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        }, CancellationToken.None);

        App.Logger.Info("Settings window closed");
    }

    #endregion
}
