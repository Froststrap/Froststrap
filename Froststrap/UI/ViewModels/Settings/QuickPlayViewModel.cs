// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

﻿using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using FluentAvalonia.UI.Controls;
using Froststrap.Integrations;
using Froststrap.Integrations.AccountManager;
using Froststrap.Services;
using Froststrap.UI.Elements.Controls;
using Froststrap.UI.Elements.Dialogs;
using Froststrap.UI.Converters;
using Froststrap.UI.Elements.Settings;
using Froststrap.UI.ViewModels.Dialogs;
using Froststrap.RobloxInterfaces;
using LucideAvalonia.Enum;
using System.Collections.ObjectModel;
using System.Windows.Input;

namespace Froststrap.UI.ViewModels.Settings;

internal sealed class QuickPlayViewModel : NotifyPropertyChangedViewModel, IDisposable, IGameMenuActions
{
    internal enum QuickPlayTab
    {
        Continue,
        Recommended,
        Favorites
    }

    private bool _isLoading;
    private bool _isLoadingSubplaces;
    private UniverseDetails? _selectedUniverseDetails;
    private readonly string _cachePath = Path.Combine(Paths.Cache, "GameHistory.json");
    private static readonly JsonSerializerOptions HistoryLoadOptions = new() { PropertyNameCaseInsensitive = true };
    private List<GameHistoryEntry> _allHistory = [];

    private bool _isJoiningBestRegion;
    private bool _isFavoritesLoading;
    private QuickPlayTab _selectedTab = QuickPlayTab.Continue;
    private bool _favoritesLoaded;
    private bool _isRecommendedLoading;
    private bool _recommendationsLoaded;
    private bool _recentGamesLoaded;

    private string _searchQuery = "";
    private string _serverId = "";
    private long _linkPlaceId;
    private string? _linkJobId;
    private string? _linkAccessCode;
    private string? _linkLinkCode;
    private string? _linkLaunchCommand;
    private int _linkResolveSeq;
    private bool _isSearchFlyoutOpen;
    private bool _isGameSearchLoading;
    private CancellationTokenSource? _searchDebounceCts;
    private const int SearchPageSize = 10;
    private readonly List<OmniSearchContent> _searchBuffer = [];
    private string? _searchCursor;
    private bool _searchExhausted = true;
    private int _searchGeneration;
    private bool _isLoadingMoreSearch;
    private CancellationTokenSource? _gameInfoCts;
    private CancellationTokenSource? _subplacesCts;
    private QuickPlayGameItem? _selectedGame;
    private OmniSearchContent? _selectedSearchResult;
    private bool _isGamePageOpen;
    private QuickPlayGameItem? _gamePageItem;
    private bool _disposed;
    private readonly Action<AccountManagerAccount?> _onAccountChangedUiRefresh;

    private ObservableCollection<QuickPlayGameItem> _recentGames = [];
    private ObservableCollection<QuickPlayGameItem> _favoriteGames = [];
    private ObservableCollection<QuickPlayGameItem> _recommendedGames = [];
    private ObservableCollection<OmniSearchContent> _searchResults = [];
    private ObservableCollection<PlaceInfo> _subplaces = [];

    public ObservableCollection<QuickPlayGameItem> RecentGames
    {
        get => _recentGames;
        private set => SetProperty(ref _recentGames, value);
    }

    public ObservableCollection<QuickPlayGameItem> FavoriteGames
    {
        get => _favoriteGames;
        private set => SetProperty(ref _favoriteGames, value);
    }

    public ObservableCollection<QuickPlayGameItem> RecommendedGames
    {
        get => _recommendedGames;
        private set => SetProperty(ref _recommendedGames, value);
    }

    public ObservableCollection<OmniSearchContent> SearchResults
    {
        get => _searchResults;
        private set => SetProperty(ref _searchResults, value);
    }

    public ObservableCollection<PlaceInfo> Subplaces
    {
        get => _subplaces;
        private set => SetProperty(ref _subplaces, value);
    }

    public UniverseDetails? SelectedUniverseDetails
    {
        get => _selectedUniverseDetails;
        set => SetProperty(ref _selectedUniverseDetails, value);
    }

    public bool IsLoading
    {
        get => _isLoading;
        set
        {
            if (SetProperty(ref _isLoading, value))
                OnPropertyChanged(nameof(ShowRecentEmpty));
        }
    }

    public bool IsLoadingSubplaces
    {
        get => _isLoadingSubplaces;
        set
        {
            if (SetProperty(ref _isLoadingSubplaces, value))
                OnPropertyChanged(nameof(ShowSubplacesEmpty));
        }
    }

    public bool IsJoiningBestRegion
    {
        get => _isJoiningBestRegion;
        set => SetProperty(ref _isJoiningBestRegion, value);
    }

    public bool IsFavoritesLoading
    {
        get => _isFavoritesLoading;
        set
        {
            if (SetProperty(ref _isFavoritesLoading, value))
                OnPropertyChanged(nameof(ShowFavoritesEmpty));
        }
    }

    public bool IsRecommendedLoading
    {
        get => _isRecommendedLoading;
        set
        {
            if (SetProperty(ref _isRecommendedLoading, value))
                OnPropertyChanged(nameof(ShowRecommendedEmpty));
        }
    }

    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            if (SetProperty(ref _searchQuery, value))
                OnSearchQueryChanged(value);
        }
    }

    public string ServerId
    {
        get => _serverId;
        set
        {
            if (SetProperty(ref _serverId, value))
                OnServerIdChanged(value);
        }
    }

    public bool IsSearchFlyoutOpen
    {
        get => _isSearchFlyoutOpen;
        set => SetProperty(ref _isSearchFlyoutOpen, value);
    }

    public bool IsGameSearchLoading
    {
        get => _isGameSearchLoading;
        set => SetProperty(ref _isGameSearchLoading, value);
    }

    public QuickPlayGameItem? SelectedGame
    {
        get => _selectedGame;
        private set
        {
            if (SetProperty(ref _selectedGame, value))
            {
                OnPropertyChanged(nameof(HasSelectedGame));
                OnPropertyChanged(nameof(CurrentSearchPlaceId));
                OnPropertyChanged(nameof(CurrentSearchUniverseId));
                OnPropertyChanged(nameof(HasCurrentSearchPlace));
                ShowPrivateServersFromSearchCommand.NotifyCanExecuteChanged();
                JoinServerByIdCommand.NotifyCanExecuteChanged();
                JoinBestRegionFromSearchCommand.NotifyCanExecuteChanged();
                RefreshSubplacesForCurrentSelection();
            }
        }
    }

    public bool HasSelectedGame => SelectedGame != null;

    public bool IsGamePageOpen
    {
        get => _isGamePageOpen;
        private set => SetProperty(ref _isGamePageOpen, value);
    }

    public QuickPlayGameItem? GamePageItem
    {
        get => _gamePageItem;
        private set => SetProperty(ref _gamePageItem, value);
    }

    public bool IsListLayout
    {
        get => App.State.Prop.QuickPlayListLayout;
        set
        {
            if (App.State.Prop.QuickPlayListLayout == value)
                return;

            App.State.Prop.QuickPlayListLayout = value;
            OnPropertyChanged(nameof(IsListLayout));
            OnPropertyChanged(nameof(IsGridLayout));
        }
    }

    public bool IsGridLayout
    {
        get => !IsListLayout;
        set => IsListLayout = !value;
    }

    public OmniSearchContent? SelectedSearchResult
    {
        get => _selectedSearchResult;
        set
        {
            if (SetProperty(ref _selectedSearchResult, value))
            {
                OnPropertyChanged(nameof(CurrentSearchPlaceId));
                OnPropertyChanged(nameof(CurrentSearchUniverseId));
                OnPropertyChanged(nameof(HasCurrentSearchPlace));
                ShowPrivateServersFromSearchCommand.NotifyCanExecuteChanged();
                JoinServerByIdCommand.NotifyCanExecuteChanged();
                JoinBestRegionFromSearchCommand.NotifyCanExecuteChanged();
                RefreshSubplacesForCurrentSelection();
            }
        }
    }

    public long CurrentSearchPlaceId =>
        SelectedGame?.PlaceId
        ?? SelectedSearchResult?.RootPlaceId
        ?? 0;

    public long CurrentSearchUniverseId =>
        SelectedGame?.UniverseId
        ?? (long)(SelectedSearchResult?.UniverseId ?? 0);

    public bool HasCurrentSearchPlace => CurrentSearchPlaceId != 0;

    public QuickPlayTab SelectedTab
    {
        get => _selectedTab;
        set
        {
            if (SetProperty(ref _selectedTab, value))
            {
                if (value == QuickPlayTab.Continue && !_recentGamesLoaded)
                {
                    IsLoading = true;
                    RecentGames = [];
                    OnPropertyChanged(nameof(HasRecentGames));
                    OnPropertyChanged(nameof(ShowRecentEmpty));
                    _ = LoadRecentGamesAsync();
                }
                else if (value == QuickPlayTab.Recommended && !_recommendationsLoaded)
                {
                    IsRecommendedLoading = true;
                    RecommendedGames = [];
                    OnPropertyChanged(nameof(HasRecommendedGames));
                    OnPropertyChanged(nameof(ShowRecommendedEmpty));
                    _ = LoadRecommendedGamesAsync();
                }
                else if (value == QuickPlayTab.Favorites && !_favoritesLoaded)
                {
                    IsFavoritesLoading = true;
                    FavoriteGames = [];
                    OnPropertyChanged(nameof(HasFavoriteGames));
                    _ = LoadFavoriteGamesAsync();
                }
            }
        }
    }

    public int SelectedTabIndex
    {
        get => (int)SelectedTab;
        set => SelectedTab = (QuickPlayTab)value;
    }

    public bool HasRecentGames => RecentGames.Count > 0;
    public bool HasFavoriteGames => FavoriteGames.Count > 0;
    public bool HasRecommendedGames => RecommendedGames.Count > 0;
    public bool ShowRecentEmpty => !IsLoading && !HasRecentGames;
    public bool ShowRecommendedEmpty => !IsRecommendedLoading && !HasRecommendedGames;
    public bool ShowFavoritesEmpty => !IsFavoritesLoading && !HasFavoriteGames;
#pragma warning disable CA1822
    public bool IsLoggedIn => AccountManager.Shared?.ActiveAccount != null;
#pragma warning restore CA1822

    public bool HasSubplaces => Subplaces.Count > 0;
    public bool ShowSubplacesEmpty => !IsLoadingSubplaces && !HasSubplaces;
#pragma warning disable CA1822
    public bool HasActiveAccount => AccountManager.Shared?.ActiveAccount != null;
#pragma warning restore CA1822
    public bool CanJoinBestRegion => HasActiveAccount && !IsJoiningBestRegion;

    public ICommand JoinGameCommand { get; }
    public ICommand OpenGamePageCommand { get; }
    public ICommand CloseGamePageCommand { get; }
    public ICommand RejoinLastServerCommand { get; }
    public ICommand ViewServersCommand { get; }
    public ICommand ViewRobloxServersCommand { get; }
    public ICommand ViewReviewsCommand { get; }
    public ICommand VisitPageCommand { get; }
    public ICommand ViewSubplacesCommand { get; }
    public ICommand JoinSubplaceCommand { get; }
    public ICommand ShowPrivateServersCommand { get; }
    public ICommand JoinPrivateServerCommand { get; }
    public ICommand JoinBestRegionCommand { get; }
    public ICommand ClearSearchCommand { get; }
    public ICommand LoadMoreSearchResultsCommand { get; }
    public IRelayCommand JoinServerByIdCommand { get; }
    public IAsyncRelayCommand JoinBestRegionFromSearchCommand { get; }
    public IRelayCommand ShowPrivateServersFromSearchCommand { get; }

    public QuickPlayViewModel()
    {
        JoinGameCommand = new RelayCommand<QuickPlayGameItem>(item =>
        {
            if (item != null) GameServers.Join(item.PlaceId);
        });

        OpenGamePageCommand = new RelayCommand<QuickPlayGameItem>(item =>
        {
            if (item == null) return;
            GamePageItem = item;
            IsGamePageOpen = true;
        });

        CloseGamePageCommand = new RelayCommand(() =>
        {
            IsGamePageOpen = false;
            GamePageItem = null;
        });

        RejoinLastServerCommand = new RelayCommand<QuickPlayGameItem>(item =>
        {
            if (item != null)
                GameServers.Join(item.PlaceId, item.LastJobId);
        });

        ViewServersCommand = new RelayCommand<QuickPlayGameItem>(async item =>
        {
            if (item == null) return;
            await ShowRobloxServersDialogAsync(item.PlaceId, item.UniverseId, item.OriginalDetails, isTracked: true);
        });

        ViewRobloxServersCommand = new RelayCommand<QuickPlayGameItem>(async item =>
        {
            if (item == null) return;
            await ShowRobloxServersDialogAsync(item.PlaceId, item.UniverseId, item.OriginalDetails, isTracked: false);
        });

        ViewReviewsCommand = new RelayCommand<QuickPlayGameItem>(async item =>
        {
            if (item == null || MainWindow.Instance is not { } owner) return;
            var dialog = new RoReviewsDialog(item.PlaceId, item.Name, item.ThumbnailUrl);
            await dialog.ShowDialog(owner);
        });

        ViewSubplacesCommand = new RelayCommand<QuickPlayGameItem>(async item =>
        {
            if (item == null || item.UniverseId == 0) return;
            await ShowSubplaceJoinDialogAsync(item.UniverseId);
        });

        JoinSubplaceCommand = new RelayCommand<PlaceInfo>(subplace =>
        {
            if (subplace != null) GameServers.Join(subplace.Id);
        });

        ShowPrivateServersCommand = new RelayCommand<QuickPlayGameItem>(async item =>
        {
            if (item == null || item.PlaceId == 0) return;
            await ShowPrivateServerJoinDialogAsync(item.PlaceId);
        });

        JoinPrivateServerCommand = new RelayCommand<string>(accessCode =>
        {
            if (string.IsNullOrWhiteSpace(accessCode)) return;
            GameServers.Join(CurrentSearchPlaceId, accessCode: accessCode);
        });

        VisitPageCommand = new RelayCommand<QuickPlayGameItem>(item =>
        {
            if (item != null) GameServers.OpenGamePage(item.PlaceId);
        });

        JoinBestRegionCommand = new RelayCommand<QuickPlayGameItem>(async item =>
        {
            if (item == null || item.PlaceId == 0 || IsJoiningBestRegion) return;

            IsJoiningBestRegion = true;
            try
            {
                await JoinBestRegionCoreAsync(item);
            }
            finally
            {
                IsJoiningBestRegion = false;
            }
        });

        ClearSearchCommand = new RelayCommand(ClearSearch);
        LoadMoreSearchResultsCommand = new RelayCommand(LoadMoreSearchResults);
        JoinServerByIdCommand = new RelayCommand(JoinServerById, () => CanJoinServerById);
        JoinBestRegionFromSearchCommand = new AsyncRelayCommand(JoinBestRegionFromSearchAsync, () => CanJoinBestRegionFromSearch);

        ShowPrivateServersFromSearchCommand = new RelayCommand(
            async () =>
            {
                long placeId = CurrentSearchPlaceId;
                if (placeId == 0) return;
                await ShowPrivateServerJoinDialogAsync(placeId);
            },
            () => HasCurrentSearchPlace);

        _onAccountChangedUiRefresh = _ =>
        {
            Dispatcher.UIThread.InvokeAsync(() =>
            {
                OnPropertyChanged(nameof(HasActiveAccount));
                OnPropertyChanged(nameof(CanJoinBestRegion));
                OnPropertyChanged(nameof(IsLoggedIn));
                JoinBestRegionFromSearchCommand.NotifyCanExecuteChanged();
            });
        };
        AccountManager.Shared.ActiveAccountChanged += _onAccountChangedUiRefresh;

        AccountManager.Shared.ActiveAccountChanged += OnActiveAccountChanged;
        _ = SafeInitializeAsync();
    }

    internal static async Task JoinBestRegionCoreAsync(QuickPlayGameItem item)
    {
        if (AccountManager.Shared?.ActiveAccount == null)
        {
            await Frontend.ShowMessageBox(
                Strings.Menu_QuickPlay_PleaseSelectAccount,
                MessageBoxImage.Warning);
            return;
        }

        using var fetcher = new RobloxServerFetcher();
        bool success = await fetcher.JoinBestServerAsync(
            item.PlaceId,
            showConfirmation: false
        );

        if (success)
        {
            MainWindow.ShowGlobalNotification(
                Strings.Menu_QuickPlay_BestRegionJoined_Title,
                string.Format(
                    CultureInfo.InvariantCulture,
                    Strings.Menu_QuickPlay_BestRegionJoined_Message,
                    item.Name),
                FAInfoBarSeverity.Success,
                4000,
                LucideIconNames.Globe);
        }
    }

    internal static async Task ShowRobloxServersDialogAsync(long placeId, long universeId, UniverseDetails? details, bool isTracked)
    {
        if (MainWindow.Instance is not { } owner) return;
        var vm = new RobloxServersDialogViewModel(placeId, universeId, details, isTracked);
        var dialog = new RobloxServersDialog { DataContext = vm };
        await dialog.ShowDialog(owner);
    }

    internal static async Task ShowSubplaceJoinDialogAsync(long universeId)
    {
        if (MainWindow.Instance is not { } owner) return;
        var vm = new SubplaceJoinDialogViewModel(universeId);
        var dialog = new SubplaceJoinDialog { DataContext = vm };
        await dialog.ShowDialog(owner);
    }

    internal static async Task ShowPrivateServerJoinDialogAsync(long placeId)
    {
        if (AccountManager.Shared?.ActiveAccount == null)
        {
            await Frontend.ShowMessageBox(Strings.Menu_QuickPlay_PleaseSelectAccount, MessageBoxImage.Warning);
            return;
        }

        if (MainWindow.Instance is not { } owner) return;
        var vm = new PrivateServerJoinDialogViewModel(placeId);
        var dialog = new PrivateServerJoinDialog { DataContext = vm };
        await dialog.ShowDialog(owner);
    }

    private async Task SafeInitializeAsync()
    {
        try
        {
            await Initialize();
        }
        catch (Exception ex)
        {
            App.Logger.Error($"QuickPlay initialization failed: {ex.Message}");
        }
    }

    private async Task Initialize()
    {
        _allHistory = await Task.Run(() => LoadLocalHistory(_cachePath));
        _recentGamesLoaded = false;
        if (SelectedTab == QuickPlayTab.Continue)
        {
            IsLoading = true;
            await LoadRecentGamesAsync();
        }
    }

    private void ClearSearch()
    {
        SearchQuery = string.Empty;
        SwapSearchResults([]);
        ClearSelectedGame();
        SelectedSearchResult = null;
        IsSearchFlyoutOpen = false;
        ResetSearchPaging();
    }

    private void OnServerIdChanged(string value)
    {
        if (!string.IsNullOrWhiteSpace(value) && LooksLikeRobloxLink(value))
        {
            // a link was pasted into the Server ID box: resolve it the same way as in the search box
            _linkResolveSeq++;
            _ = ResolvePastedLinkAsync(value.Trim(), _linkResolveSeq);
            return;
        }

        // user edited Server ID by hand and it no longer matches the resolved link
        if (_linkPlaceId != 0 && !string.Equals(value?.Trim(), _linkJobId, StringComparison.Ordinal))
        {
            _linkResolveSeq++;
            ClearResolvedLink();
            JoinServerByIdCommand.NotifyCanExecuteChanged();
        }
    }

    private void OnSearchQueryChanged(string value)
    {
        // a link pasted into the Server ID box should survive typing a place id
        bool keepServerIdLink = LooksLikeRobloxLink(ServerId);
        if (!keepServerIdLink)
        {
            ClearResolvedLink();
            _linkResolveSeq++;
        }

        JoinServerByIdCommand.NotifyCanExecuteChanged();
        JoinBestRegionFromSearchCommand.NotifyCanExecuteChanged();

        if (string.IsNullOrWhiteSpace(value))
        {
            IsSearchFlyoutOpen = false;
            SwapSearchResults([]);
            ClearSelectedGame();
            SelectedSearchResult = null;
            ResetSearchPaging();
            CancelSearchDebounce();
            return;
        }

        if (long.TryParse(value, out var placeId))
        {
            IsSearchFlyoutOpen = false;
            SwapSearchResults([]);
            SelectedSearchResult = null;
            _ = LoadSelectedGameInfoAsync(placeId);
            ResetSearchPaging();
            CancelSearchDebounce();
            return;
        }

        if (LooksLikeRobloxLink(value))
        {
            IsSearchFlyoutOpen = false;
            SwapSearchResults([]);
            SelectedSearchResult = null;
            _linkResolveSeq++;
            _ = ResolvePastedLinkAsync(value, _linkResolveSeq);
            return;
        }

        if (SelectedSearchResult != null &&
            string.Equals(value, SelectedSearchResult.Name, StringComparison.Ordinal))
        {
            return;
        }

        if (TryParsePlaceId(value, out var typedPlaceId))
        {
            SelectedSearchResult = null;
            _ = LoadSelectedGameInfoAsync(typedPlaceId);
        }

        ResetSearchPaging();
        CancelSearchDebounce();
        _searchDebounceCts = new CancellationTokenSource();
        _ = DebouncedSearchTriggerAsync(_searchDebounceCts.Token);
    }

    private void ResetSearchPaging()
    {
        _searchGeneration++;
        _searchBuffer.Clear();
        _searchCursor = null;
        _searchExhausted = true;
    }

    public void SelectSearchResult(OmniSearchContent result)
    {
        CancelSearchDebounce();
        SelectedSearchResult = result;
        SearchQuery = result.Name ?? string.Empty;
        IsSearchFlyoutOpen = false;
        SwapSearchResults([]);
        _ = LoadSelectedGameInfoAsync(result.RootPlaceId);
    }

    private void CancelSearchDebounce()
    {
#pragma warning disable CA1849
        _searchDebounceCts?.Cancel();
#pragma warning restore CA1849
        _searchDebounceCts?.Dispose();
        _searchDebounceCts = null;
    }

    private static bool TryParsePlaceId(string? value, out long placeId) =>
        long.TryParse(value?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out placeId) && placeId > 0;

    private long SearchPlaceId => TryParsePlaceId(SearchQuery, out var placeId) ? placeId : CurrentSearchPlaceId;

    private bool CanJoinServerById =>
        SearchPlaceId != 0 || _linkPlaceId != 0 || _linkLaunchCommand != null;

    private bool CanJoinBestRegionFromSearch =>
        HasActiveAccount && SearchPlaceId != 0;

    // Roblox gameInstanceId is always a GUID
    private static bool IsValidJobId(string? jobId) =>
        !string.IsNullOrWhiteSpace(jobId) && Guid.TryParse(jobId.Trim(), out _);

    private void JoinServerById()
    {
        if (_linkPlaceId == 0 && _linkLaunchCommand != null)
        {
            Process.Start(new ProcessStartInfo(_linkLaunchCommand) { UseShellExecute = true });
            return;
        }

        if (_linkPlaceId != 0)
        {
            // only let the server id box override it if the link itself carried one,
            // otherwise a leftover server id would replace the link's access/link code
            string? linkJobId = _linkJobId;
            if (linkJobId != null && IsValidJobId(ServerId))
                linkJobId = ServerId.Trim();

            LaunchRoblox(_linkPlaceId, linkJobId, _linkAccessCode, _linkLinkCode);
            return;
        }

        if (!long.TryParse(SearchQuery, out var placeId)) return;

        string? jobId = null;
        if (!string.IsNullOrWhiteSpace(ServerId))
        {
            if (IsValidJobId(ServerId))
            {
                jobId = ServerId.Trim();
            }
            else
            {
                App.Logger.Info("Server ID is not a valid GUID, ignoring it");
            }
        }

        GameServers.Join(placeId, jobId);
    }

    private static bool LooksLikeRobloxLink(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;

        string v = value.Trim();
        return v.StartsWith("roblox://", StringComparison.OrdinalIgnoreCase)
            || v.StartsWith("roblox-player:", StringComparison.OrdinalIgnoreCase)
            || v.Contains("roblox.com", StringComparison.OrdinalIgnoreCase)
            || v.StartsWith("ro.blox.com/", StringComparison.OrdinalIgnoreCase);
    }

    private void ClearResolvedLink()
    {
        _linkPlaceId = 0;
        _linkJobId = null;
        _linkAccessCode = null;
        _linkLinkCode = null;
        _linkLaunchCommand = null;
    }

    private async Task ResolvePastedLinkAsync(string link, int seq)
    {
        string? command = await GameJoin.GetLaunchCommandByLink(link);
        if (seq != _linkResolveSeq)
            return;

        if (command is null)
        {
            App.Logger.Info("Pasted link did not resolve to a launch command");
            return;
        }

        App.Logger.Info($"Resolved pasted link to launch command: {command}");

        long placeId = 0;
        string? jobId = null;
        string? accessCode = null;
        string? linkCode = null;

        try
        {
            var query = System.Web.HttpUtility.ParseQueryString(new Uri(command).Query);
            if (long.TryParse(query["placeId"], out long parsedPlaceId))
                placeId = parsedPlaceId;
            jobId = query["gameInstanceId"];
            accessCode = query["accessCode"];
            linkCode = query["linkCode"];
        }
        catch (UriFormatException)
        {
            return;
        }

        if (seq != _linkResolveSeq)
            return;

        // never keep a non-GUID as job id
        if (!IsValidJobId(jobId))
            jobId = null;

        if (placeId <= 0)
        {
            if (command.StartsWith("roblox://", StringComparison.Ordinal))
            {
                _linkLaunchCommand = command;
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    JoinServerByIdCommand.NotifyCanExecuteChanged();
                });
            }
            return;
        }

        _linkPlaceId = placeId;
        _linkJobId = jobId;
        _linkAccessCode = accessCode;
        _linkLinkCode = linkCode;

        // set after the link fields so OnServerIdChanged sees a matching _linkJobId and keeps the link
        if (!string.IsNullOrEmpty(jobId))
            ServerId = jobId;

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            JoinServerByIdCommand.NotifyCanExecuteChanged();
        });

        _ = LoadSelectedGameInfoAsync(placeId);
    }

    private async Task JoinBestRegionFromSearchAsync()
    {
        long placeId = SearchPlaceId;
        if (placeId == 0) return;

        await JoinBestRegionAsync(placeId, placeId.ToString(CultureInfo.InvariantCulture));
    }

    private async Task JoinBestRegionAsync(long placeId, string displayName)
    {
        if (placeId == 0 || IsJoiningBestRegion) return;

        if (!HasActiveAccount)
        {
            await Frontend.ShowMessageBox(
                Strings.Menu_QuickPlay_PleaseSelectAccount,
                MessageBoxImage.Warning);
            return;
        }

        IsJoiningBestRegion = true;
        try
        {
            using var fetcher = new RobloxServerFetcher();
            bool success = await fetcher.JoinBestServerAsync(
                placeId,
                showConfirmation: false
            );

            if (success)
            {
                MainWindow.ShowGlobalNotification(
                    Strings.Menu_QuickPlay_BestRegionJoined_Title,
                    string.Format(
                        CultureInfo.InvariantCulture,
                        Strings.Menu_QuickPlay_BestRegionJoined_Message,
                        displayName),
                    FAInfoBarSeverity.Success,
                    4000,
                    LucideIconNames.Globe);
            }
        }
        finally
        {
            IsJoiningBestRegion = false;
        }
    }

    private void ClearSelectedGame()
    {
#pragma warning disable CA1849
        _gameInfoCts?.Cancel();
#pragma warning restore CA1849
        _gameInfoCts?.Dispose();
        _gameInfoCts = null;
        SelectedGame = null;
    }

    private void RefreshSubplacesForCurrentSelection()
    {
#pragma warning disable CA1849
        _subplacesCts?.Cancel();
#pragma warning restore CA1849
        _subplacesCts?.Dispose();
        _subplacesCts = new CancellationTokenSource();
        var token = _subplacesCts.Token;

        long universeId = CurrentSearchUniverseId;

        if (universeId > 0)
        {
            _ = FetchSubplacesAsync(universeId, token);
        }
        else
        {
            Subplaces = [];
            IsLoadingSubplaces = false;
            OnPropertyChanged(nameof(HasSubplaces));
            OnPropertyChanged(nameof(ShowSubplacesEmpty));
        }
    }

    private async Task FetchSubplacesAsync(long universeId, CancellationToken token = default)
    {
        try
        {
            if (token.IsCancellationRequested) return;

            IsLoadingSubplaces = true;
            Subplaces = [];
            OnPropertyChanged(nameof(HasSubplaces));
            OnPropertyChanged(nameof(ShowSubplacesEmpty));

            Uri url = UrlBuilder.BuildApiUrl(
                "develop",
                $"v1/universes/{universeId}/places?isUniverseCreation=false&limit=100&sortOrder=Asc"
            );

            var subplacesResponse = await Http.GetJson<ApiPageResponse<SubplaceData>>(url);
            if (token.IsCancellationRequested) return;

            if (subplacesResponse?.Data != null && subplacesResponse.Data.Count > 0)
            {
                var tempSubplaces = subplacesResponse.Data
                    .Select(place => new PlaceInfo(place.Id, place.UniverseId, place.Name, "", thumbnailDecodeWidth: 80))
                    .ToList();

                var thumbRequests = tempSubplaces.Select(p => new ThumbnailRequest
                {
                    TargetId = (ulong)p.Id,
                    Type = ThumbnailType.PlaceIcon,
                    Size = ThumbnailSize.Detailed,
                    Format = ThumbnailFormat.Png
                }).ToList();

                try
                {
                    var urls = await Thumbnails.GetThumbnailUrlsAsync(thumbRequests, CancellationToken.None);
                    if (token.IsCancellationRequested) return;
                    for (int i = 0; i < tempSubplaces.Count; i++)
                    {
                        tempSubplaces[i].ThumbnailUrl = urls.ElementAtOrDefault(i) ?? "";
                    }
                }
                catch (Exception ex)
                {
                    App.Logger.Error($"Subplace thumbnail fetch failed: {ex.Message}");
                }

                if (token.IsCancellationRequested) return;
                Subplaces = new ObservableCollection<PlaceInfo>(tempSubplaces);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.Error($"Subplace fetch failed: {ex.Message}");
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                IsLoadingSubplaces = false;
                OnPropertyChanged(nameof(HasSubplaces));
                OnPropertyChanged(nameof(ShowSubplacesEmpty));
            }
        }
    }

    private async Task LoadSelectedGameInfoAsync(long placeId)
    {
#pragma warning disable CA1849
        _gameInfoCts?.Cancel();
#pragma warning restore CA1849
        _gameInfoCts?.Dispose();
        _gameInfoCts = new CancellationTokenSource();
        var token = _gameInfoCts.Token;

        SelectedGame = null;

        try
        {
            var url = UrlBuilder.BuildApiUrl("apis", $"universes/v1/places/{placeId}/universe");
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            using var response = await App.HttpClient.SendAsync(request, token);
            if (!response.IsSuccessStatusCode) return;

            var json = await response.Content.ReadAsStringAsync(token);
            var universe = JsonHelper.Deserialize<UniverseIdResponse>(json);
            if (universe?.UniverseId is not { } universeId || universeId == 0) return;

            if (token.IsCancellationRequested) return;

            await UniverseDetails.FetchBulk(universeId.ToString(CultureInfo.InvariantCulture));
            if (token.IsCancellationRequested) return;

            var details = UniverseDetails.LoadFromCache(universeId);

            var item = new QuickPlayGameItem
            {
                UniverseId = universeId,
                PlaceId = placeId,
                Name = details?.Data?.Name ?? Strings.Menu_QuickPlay_UnknownGame,
                Creator = details?.Data?.Creator?.Name ?? Strings.Common_Unknown,
                Playing = details?.Data?.Playing ?? 0,
                Visits = details?.Data?.Visits ?? 0,
                OriginalDetails = details,
                Source = GameSource.None,
                IsVerified = details?.Data?.Creator?.HasVerifiedBadge ?? false
            };

            var thumbRequests = new List<ThumbnailRequest>
            {
                new()
                {
                    TargetId = (ulong)universeId,
                    Type = ThumbnailType.GameIcon,
                    Size = ThumbnailSize.Detailed,
                    Format = ThumbnailFormat.Png
                }
            };

            var urls = await Thumbnails.GetThumbnailUrlsAsync(thumbRequests, token);
            if (token.IsCancellationRequested) return;
            if (urls.Length > 0 && !string.IsNullOrEmpty(urls[0]))
            {
                item.ThumbnailUrl = urls[0]!;
                item.ThumbnailBitmap = await ImageLoader.LoadAsync(urls[0]!, 380);
                if (token.IsCancellationRequested) return;
            }

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (!token.IsCancellationRequested)
                    SelectedGame = item;
            }, DispatcherPriority.Background, token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.Error($"Failed to load selected game info: {ex.Message}");
        }
    }

    private async Task DebouncedSearchTriggerAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(600, token);
            if (!token.IsCancellationRequested && !string.IsNullOrWhiteSpace(SearchQuery))
            {
                await SearchGamesAsync(token);
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    IsSearchFlyoutOpen = SearchResults.Count > 0 && !string.IsNullOrWhiteSpace(SearchQuery);
                }, DispatcherPriority.Background, token);
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task SearchGamesAsync(CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(SearchQuery)) return;

        int generation = ++_searchGeneration;
        IsGameSearchLoading = true;
        try
        {
            var (results, next) = await Experiences.SuggestPageAsync(SearchQuery, null, token);

            if (token.IsCancellationRequested || generation != _searchGeneration)
                return;

            _searchBuffer.Clear();
            _searchBuffer.AddRange(results);
            _searchCursor = next;
            _searchExhausted = String.IsNullOrEmpty(next);

            List<OmniSearchContent> chunk = _searchBuffer.Take(SearchPageSize).ToList();

            await Experiences.LoadSuggestionIconsAsync(chunk, token);

            if (token.IsCancellationRequested || generation != _searchGeneration)
                return;

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (token.IsCancellationRequested || generation != _searchGeneration)
                    return;

                SwapSearchResults([.. chunk]);
                IsSearchFlyoutOpen = SearchResults.Count > 0 && !string.IsNullOrWhiteSpace(SearchQuery);
            }, DispatcherPriority.Background, token);
        }
        catch (Exception ex) { App.Logger.Error($"Search error: {ex.Message}"); }
        finally { IsGameSearchLoading = false; }
    }

    public void LoadMoreSearchResults()
    {
        if (_isLoadingMoreSearch)
            return;

        if (String.IsNullOrWhiteSpace(SearchQuery) || long.TryParse(SearchQuery, out _))
            return;

        if (SearchResults.Count < _searchBuffer.Count || (!_searchExhausted && !String.IsNullOrEmpty(_searchCursor)))
            _ = LoadMoreSearchResultsAsync();
    }

    private async Task LoadMoreSearchResultsAsync()
    {
        _isLoadingMoreSearch = true;
        int generation = _searchGeneration;

        try
        {
            if (SearchResults.Count >= _searchBuffer.Count && !_searchExhausted && !String.IsNullOrEmpty(_searchCursor))
            {
                var (results, next) = await Experiences.SuggestPageAsync(SearchQuery, _searchCursor);

                if (generation != _searchGeneration)
                    return;

                int added = 0;

                foreach (var item in results)
                {
                    if (_searchBuffer.Any(x => x.UniverseId == item.UniverseId))
                        continue;

                    _searchBuffer.Add(item);
                    added++;
                }

                _searchCursor = next;
                _searchExhausted = added == 0 || String.IsNullOrEmpty(next);
            }

            if (generation != _searchGeneration)
                return;

            await AppendNextSearchChunkAsync(generation);
        }
        catch (Exception ex) { App.Logger.Error($"Search load more failed: {ex.Message}"); }
        finally { _isLoadingMoreSearch = false; }
    }

    private async Task AppendNextSearchChunkAsync(int generation)
    {
        if (SearchResults.Count >= _searchBuffer.Count)
            return;

        int next = Math.Min(_searchBuffer.Count, SearchResults.Count + SearchPageSize);
        List<OmniSearchContent> chunk = _searchBuffer.GetRange(SearchResults.Count, next - SearchResults.Count);

        await Experiences.LoadSuggestionIconsAsync(chunk, CancellationToken.None);

        if (generation != _searchGeneration)
            return;

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (generation != _searchGeneration)
                return;

            foreach (var item in chunk)
            {
                if (!SearchResults.Contains(item))
                    SearchResults.Add(item);
            }
        }, DispatcherPriority.Background);
    }

    private async Task LoadRecentGamesAsync()
    {
        try
        {
            var localGames = await LoadLocalGamesAsync();

            List<QuickPlayGameItem> apiGames = [];
            if (HasActiveAccount)
            {
                apiGames = await FetchRecentlyVisitedFromApiAsync();
            }

            await SetRecentGamesFromSources(localGames, apiGames);
            _recentGamesLoaded = true;
        }
        catch (Exception ex)
        {
            App.Logger.Error($"Failed to load recent games: {ex.Message}");
        }
        finally
        {
            IsLoading = false;
        }
    }

    private async Task<List<QuickPlayGameItem>> LoadLocalGamesAsync()
    {
        var universeIds = _allHistory.Select(x => x.UniverseId).Where(id => id > 0).Distinct().ToList();
        if (universeIds.Count > 0)
            await UniverseDetails.FetchBulk(string.Join(",", universeIds));

        // Load playtime data from PlaytimeDb
        var playtimeByUniverse = await LoadPlaytimeDataAsync(universeIds);

        var history = _allHistory;
        var localGames = await Task.Run(() =>
        {
            var list = new List<QuickPlayGameItem>();
            foreach (var entry in history)
            {
                if (entry.UniverseId == 0) continue;

                var details = UniverseDetails.LoadFromCache(entry.UniverseId);
                var lastSession = entry.Servers.OrderByDescending(s => s.JoinedAt).FirstOrDefault();

                playtimeByUniverse.TryGetValue(entry.UniverseId, out var playtimeData);

                list.Add(new QuickPlayGameItem
                {
                    UniverseId = entry.UniverseId,
                    PlaceId = entry.PlaceId,
                    Name = details?.Data?.Name ?? Strings.Menu_QuickPlay_UnknownGame,
                    Creator = details?.Data?.Creator?.Name ?? Strings.Common_Unknown,
                    Playing = details?.Data?.Playing ?? 0,
                    Visits = details?.Data?.Visits ?? 0,
                    ServerCount = entry.Servers.Count,
                    LastJobId = lastSession?.JobId,
                    OriginalDetails = details,
                    Source = GameSource.Tracked,
                    LastPlayedTicks = lastSession?.JoinedAt.Ticks ?? 0,
                    IsVerified = details?.Data?.Creator?.HasVerifiedBadge ?? false,
                    TotalPlaytimeSeconds = playtimeData?.TotalSeconds ?? 0,
                    SessionCount = playtimeData?.SessionCount ?? 0,
                    LastPlayedAt = playtimeData?.LastPlayedAt
                });
            }
            return list;
        });

        return localGames;
    }

    private static async Task<Dictionary<long, PlaytimeData>> LoadPlaytimeDataAsync(List<long> universeIds)
    {
        var result = new Dictionary<long, PlaytimeData>();
        var activeAccount = AccountManager.Shared?.ActiveAccount;
        if (activeAccount == null) return result;

        try
        {
            using var db = new PlaytimeDb();
            var totals = await db.GetTotalsPerUniverseAsync(activeAccount.UserId);

            foreach (var total in totals)
            {
                if (universeIds.Contains(total.UniverseId))
                {
                    var sessions = await db.GetSessionsAsync(activeAccount.UserId, total.UniverseId);
                    var lastPlayed = sessions.Count > 0 ? sessions.Max(s => s.StartedAt) : 0;
                    result[total.UniverseId] = new PlaytimeData
                    {
                        TotalSeconds = total.TotalSeconds,
                        SessionCount = sessions.Count(s => s.Deleted == 0),
                        LastPlayedAt = lastPlayed > 0 ? DateTimeOffset.FromUnixTimeSeconds(lastPlayed).DateTime : null
                    };
                }
            }
        }
        catch (Exception ex)
        {
            App.Logger.Error($"Failed to load playtime data: {ex.Message}");
        }
        return result;
    }

    private sealed class PlaytimeData
    {
        public long TotalSeconds { get; set; }
        public int SessionCount { get; set; }
        public DateTime? LastPlayedAt { get; set; }
    }

    private static List<GameHistoryEntry> LoadLocalHistory(string cachePath)
    {
        try
        {
            if (!File.Exists(cachePath)) return [];

            string json = File.ReadAllText(cachePath);
            var entries = JsonHelper.Deserialize<List<GameHistoryEntry>>(json, HistoryLoadOptions) ?? [];

            var validEntries = entries.Where(e => e.UniverseId > 0).ToList();
            if (validEntries.Count != entries.Count)
            {
                try
                {
                    var cleanJson = JsonHelper.Serialize(validEntries, HistoryLoadOptions);
                    File.WriteAllText(cachePath, cleanJson);
                    App.Logger.Info("Cleaned GameHistory.json by removing entries with UniverseId = 0");
                }
                catch (Exception ex)
                {
                    App.Logger.Error($"Failed to rewrite cleaned cache: {ex.Message}");
                }
            }
            return validEntries;
        }
        catch (Exception ex)
        {
            App.Logger.Error($"Error loading history: {ex.Message}");
            return [];
        }
    }

    private static string? ActiveCookie()
    {
        var manager = AccountManager.Shared;

        return manager?.ActiveAccount is { } account
            ? manager.GetRoblosecurityForUser(account.UserId)
            : null;
    }

    private static HttpRequestMessage CookieRequest(HttpMethod method, Uri url, string cookie)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Add("Cookie", $".ROBLOSECURITY={cookie}");
        return request;
    }

    internal static async Task<List<QuickPlayGameItem>> FetchRecentlyVisitedFromApiAsync()
    {
        string? cookie = ActiveCookie();
        if (string.IsNullOrEmpty(cookie)) return [];

        var url = UrlBuilder.BuildApiUrl("apis", "search-landing-page-api/v1?sessionId=Meddsam");

        using var request = CookieRequest(HttpMethod.Get, url, cookie);

        try
        {
            var result = await Http.SendJson<SearchLandingResponse>(request);
            var recentSort = result?.Sorts?.FirstOrDefault(s => s.SortId == "RecentlyVisited");
            if (recentSort?.Games == null) return [];

            var games = new List<QuickPlayGameItem>();
            long baseTicks = DateTime.UtcNow.Ticks;
            for (int i = 0; i < recentSort.Games.Count; i++)
            {
                var apiGame = recentSort.Games[i];
                if (apiGame.UniverseId == 0) continue;
                games.Add(new QuickPlayGameItem
                {
                    UniverseId = apiGame.UniverseId,
                    PlaceId = apiGame.RootPlaceId,
                    Name = apiGame.Name ?? Strings.Menu_QuickPlay_UnknownGame,
                    Playing = apiGame.PlayerCount,
                    Source = GameSource.RobloxApi,
                    LastPlayedTicks = baseTicks - i
                });
            }
            return games;
        }
        catch (Exception ex)
        {
            App.Logger.Error($"Failed to fetch recent games API: {ex.Message}");
            return [];
        }
    }

    private static List<QuickPlayGameItem> MergeByApiOrder(List<QuickPlayGameItem> localGames, List<QuickPlayGameItem> apiGames)
    {
        var validLocal = localGames.Where(g => g.UniverseId != 0).ToList();
        var validApi = apiGames.Where(g => g.UniverseId != 0).ToList();

        var localByUniverse = validLocal
            .GroupBy(g => g.UniverseId)
            .ToDictionary(g => g.Key, g => g.First());

        var result = new List<QuickPlayGameItem>(validApi.Count);

        foreach (var apiGame in validApi)
        {
            if (localByUniverse.TryGetValue(apiGame.UniverseId, out var localGame))
            {
                localGame.LastPlayedTicks = Math.Max(localGame.LastPlayedTicks, apiGame.LastPlayedTicks);
                result.Add(localGame);
                localByUniverse.Remove(apiGame.UniverseId);
            }
            else
            {
                result.Add(apiGame);
            }
        }

        var apiUniverseIds = new HashSet<long>(validApi.Select(g => g.UniverseId));
        result.AddRange(validLocal.Where(g => !apiUniverseIds.Contains(g.UniverseId)));

        return result;
    }

    internal static async Task EnrichGamesWithDetails(List<QuickPlayGameItem> games)
    {
        var needDetails = games.Where(g => g.OriginalDetails == null && g.UniverseId > 0).ToList();
        if (needDetails.Count > 0)
        {
            var ids = needDetails.Select(g => g.UniverseId.ToString(CultureInfo.InvariantCulture)).ToList();
            await UniverseDetails.FetchBulk(string.Join(",", ids));
            foreach (var game in needDetails)
            {
                var details = UniverseDetails.LoadFromCache(game.UniverseId);
                if (details?.Data != null)
                {
                    game.OriginalDetails = details;
                    game.Creator = details.Data.Creator?.Name ?? Strings.Common_Unknown;
                    if (string.IsNullOrEmpty(game.Name)) game.Name = details.Data.Name ?? Strings.Menu_QuickPlay_UnknownGame;
                    game.Playing = details.Data.Playing;
                    game.Visits = details.Data.Visits;
                    if (game.PlaceId == 0) game.PlaceId = details.Data.RootPlaceId;
                    game.IsVerified = details.Data.Creator?.HasVerifiedBadge ?? false;
                }
            }
        }

        var needThumb = games.Where(g => string.IsNullOrEmpty(g.ThumbnailUrl)).ToList();
        if (needThumb.Count > 0)
            await FetchThumbnailsForGames(needThumb);

        // Enrich with playtime data
        await EnrichWithPlaytimeDataAsync(games);
    }

    private static async Task EnrichWithPlaytimeDataAsync(List<QuickPlayGameItem> games)
    {
        var activeAccount = AccountManager.Shared?.ActiveAccount;
        if (activeAccount == null) return;

        var universeIds = games.Where(g => g.UniverseId > 0).Select(g => g.UniverseId).Distinct().ToList();
        if (universeIds.Count == 0) return;

        // Ensure game metadata is cached
        if (App.PlaytimeGameMetadataFetcher != null)
        {
            await App.PlaytimeGameMetadataFetcher.EnsureGamesCachedAsync(universeIds);
        }

        try
        {
            using var db = new PlaytimeDb();
            var totals = await db.GetTotalsPerUniverseAsync(activeAccount.UserId);

            var totalsDict = totals.ToDictionary(t => t.UniverseId, t => t.TotalSeconds);
            var sessionsDict = new Dictionary<long, (int Count, DateTime? LastPlayed)>();

            foreach (var universeId in universeIds)
            {
                var sessions = await db.GetSessionsAsync(activeAccount.UserId, universeId);
                var validSessions = sessions.Where(s => s.Deleted == 0).ToList();
                if (validSessions.Count > 0)
                {
                    var lastPlayed = validSessions.Max(s => s.StartedAt);
                    sessionsDict[universeId] = (validSessions.Count, lastPlayed > 0 ? DateTimeOffset.FromUnixTimeSeconds(lastPlayed).DateTime : null);
                }
            }

            foreach (var game in games)
            {
                if (totalsDict.TryGetValue(game.UniverseId, out var total))
                    game.TotalPlaytimeSeconds = total;
                if (sessionsDict.TryGetValue(game.UniverseId, out var sessionData))
                {
                    game.SessionCount = sessionData.Count;
                    game.LastPlayedAt = sessionData.LastPlayed;
                }
            }
        }
        catch (Exception ex)
        {
            App.Logger.Error($"Failed to enrich games with playtime data: {ex.Message}");
        }
    }

    private static async Task FetchThumbnailsForGames(List<QuickPlayGameItem> games)
    {
        var eligibleGames = games.Where(item => item.UniverseId != 0).ToList();
        if (eligibleGames.Count == 0) return;

        var thumbRequests = eligibleGames
            .Select(item => new ThumbnailRequest
            {
                TargetId = (ulong)item.UniverseId,
                Type = ThumbnailType.GameIcon,
                Size = ThumbnailSize.Detailed,
                Format = ThumbnailFormat.Png
            }).ToList();

        try
        {
            var urls = await Thumbnails.GetThumbnailUrlsAsync(thumbRequests, CancellationToken.None);

            var downloadTasks = eligibleGames.Select(async (game, i) =>
            {
                string? url = urls.ElementAtOrDefault(i);
                if (string.IsNullOrEmpty(url)) return;

                game.ThumbnailUrl = url;
                game.ThumbnailBitmap = await ImageLoader.LoadAsync(url, 380);
            });

            await Task.WhenAll(downloadTasks);
        }
        catch (Exception ex) { App.Logger.Error($"Thumbnail fetch failed: {ex.Message}"); }
    }

    private async Task SetRecentGamesFromSources(List<QuickPlayGameItem> localGames, List<QuickPlayGameItem> apiGames)
    {
        var merged = await Task.Run(() => MergeByApiOrder(localGames, apiGames));
        await EnrichGamesWithDetails(merged);

        var newCollection = new ObservableCollection<QuickPlayGameItem>(merged);

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            RecentGames = newCollection;
            OnPropertyChanged(nameof(HasRecentGames));
            OnPropertyChanged(nameof(ShowRecentEmpty));
        }, DispatcherPriority.Background);
    }

    private async Task RefreshApiGamesInBackground()
    {
        if (!HasActiveAccount) return;

        try
        {
            var freshApiGames = await FetchRecentlyVisitedFromApiAsync();
            if (freshApiGames.Count == 0) return;

            if (SelectedTab == QuickPlayTab.Continue && _recentGamesLoaded)
            {
                var localGames = await LoadLocalGamesAsync();
                await SetRecentGamesFromSources(localGames, freshApiGames);
            }
        }
        catch (Exception ex)
        {
            App.Logger.Error($"Background refresh failed: {ex.Message}");
        }
    }

    private async void OnActiveAccountChanged(AccountManagerAccount? account)
    {
        try
        {
            await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                _recentGamesLoaded = false;
                _favoritesLoaded = false;
                _recommendationsLoaded = false;

                RecentGames = [];
                FavoriteGames = [];
                RecommendedGames = [];
                OnPropertyChanged(nameof(HasRecentGames));
                OnPropertyChanged(nameof(HasFavoriteGames));
                OnPropertyChanged(nameof(HasRecommendedGames));
                OnPropertyChanged(nameof(ShowRecentEmpty));
                OnPropertyChanged(nameof(ShowRecommendedEmpty));

                _allHistory = await Task.Run(() => LoadLocalHistory(_cachePath));

                if (account != null)
                {
                    _ = RefreshApiGamesInBackground();

                    if (SelectedTab == QuickPlayTab.Continue)
                    {
                        IsLoading = true;
                        await LoadRecentGamesAsync();
                    }
                    else if (SelectedTab == QuickPlayTab.Favorites)
                    {
                        IsFavoritesLoading = true;
                        await LoadFavoriteGamesAsync();
                    }
                    else if (SelectedTab == QuickPlayTab.Recommended)
                    {
                        IsRecommendedLoading = true;
                        await LoadRecommendedGamesAsync();
                    }
                }
                else
                {
                    if (SelectedTab == QuickPlayTab.Continue)
                    {
                        IsLoading = true;
                        await LoadRecentGamesAsync();
                    }
                }

                OnPropertyChanged(nameof(IsLoggedIn));
            });
        }
        catch (Exception ex)
        {
            App.Logger.Error($"Account change handler failed: {ex.Message}");
        }
    }

    public void InvalidateFavorites()
    {
        _favoritesLoaded = false;

        if (SelectedTab != QuickPlayTab.Favorites || !HasActiveAccount)
            return;

        IsFavoritesLoading = true;
        FavoriteGames = [];
        OnPropertyChanged(nameof(HasFavoriteGames));
        _ = LoadFavoriteGamesAsync();
    }

    private async Task LoadFavoriteGamesAsync()
    {
        if (!HasActiveAccount)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                FavoriteGames = [];
                OnPropertyChanged(nameof(HasFavoriteGames));
                OnPropertyChanged(nameof(ShowFavoritesEmpty));
            });
            _favoritesLoaded = true;
            IsFavoritesLoading = false;
            return;
        }

        try
        {
            var games = await FetchFavoritesFromApiAsync(AccountManager.Shared!.ActiveAccount!.UserId);
            await EnrichGamesWithDetails(games);
            var newCollection = new ObservableCollection<QuickPlayGameItem>(games);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                FavoriteGames = newCollection;
                OnPropertyChanged(nameof(HasFavoriteGames));
                OnPropertyChanged(nameof(ShowFavoritesEmpty));
            });
            _favoritesLoaded = true;
        }
        catch (Exception ex)
        {
            App.Logger.Error($"Failed to load favorite games: {ex.Message}");
            _favoritesLoaded = false;
        }
        finally
        {
            IsFavoritesLoading = false;
        }
    }

    private static async Task<List<QuickPlayGameItem>> FetchFavoritesFromApiAsync(long userId)
    {
        string? cookie = ActiveCookie();
        if (string.IsNullOrEmpty(cookie)) return [];

        var url = UrlBuilder.BuildApiUrl("games", $"v2/users/{userId}/favorite/games?accessFilter=0&limit=100&sortOrder=Desc");

        using var request = CookieRequest(HttpMethod.Get, url, cookie);

        var response = await Http.SendJson<ApiPageResponse<FavoriteGameData>>(request);
        if (response?.Data == null) return [];

        var games = new List<QuickPlayGameItem>();
        foreach (var fav in response.Data)
        {
            if (fav.Id == 0 || fav.RootPlace == null || fav.RootPlace.Id == 0) continue;
            games.Add(new QuickPlayGameItem
            {
                UniverseId = fav.Id,
                PlaceId = fav.RootPlace.Id,
                Name = fav.Name ?? Strings.Menu_QuickPlay_UnknownGame,
                Creator = fav.Creator?.Name ?? Strings.Common_Unknown,
                Visits = fav.PlaceVisits,
                Source = GameSource.None
            });
        }
        return games;
    }

    private async Task LoadRecommendedGamesAsync()
    {
        if (!HasActiveAccount)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                RecommendedGames = [];
                OnPropertyChanged(nameof(HasRecommendedGames));
                OnPropertyChanged(nameof(ShowRecommendedEmpty));
            });
            _recommendationsLoaded = true;
            IsRecommendedLoading = false;
            return;
        }

        try
        {
            var games = await FetchRecommendedFromApiAsync();
            if (games.Count > 50)
                games = [.. games.Take(50)];

            await EnrichGamesWithDetails(games);
            var newCollection = new ObservableCollection<QuickPlayGameItem>(games);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                RecommendedGames = newCollection;
                OnPropertyChanged(nameof(HasRecommendedGames));
                OnPropertyChanged(nameof(ShowRecommendedEmpty));
            });
            _recommendationsLoaded = true;
        }
        catch (Exception ex)
        {
            App.Logger.Error($"Failed to load recommended games: {ex.Message}");
            _recommendationsLoaded = false;
        }
        finally
        {
            IsRecommendedLoading = false;
        }
    }

    private static async Task<List<QuickPlayGameItem>> FetchRecommendedFromApiAsync()
    {
        string? cookie = ActiveCookie();
        if (string.IsNullOrEmpty(cookie)) return [];

        var payload = new OmniRecommendationRequest
        {
            PageType = "Home",
            SessionId = Guid.NewGuid().ToString(),
            SupportedTreatmentTypes = ["SortlessGrid"],
            SduiTreatmentTypes = ["Carousel", "HeroUnit"],
            CpuCores = Environment.ProcessorCount,
            MaxResolution = "2560x1440",
            MaxMemory = 32768,
            NetworkType = "4g"
        };

        var jsonPayload = JsonHelper.Serialize(payload);

        using var request = CookieRequest(HttpMethod.Post, UrlBuilder.BuildApisUrl("discovery-api/omni-recommendation"), cookie);
        request.Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
        request.Headers.Add("User-Agent", "Roblox/WinInet");
        request.Headers.Add("Referer", UrlBuilder.BuildApiUrl("www", "home").ToString());

        var response = await Http.SendJson<OmniRecommendationResponse>(request);
        if (response?.Sorts == null) return [];

        var recommendedSort = response.Sorts
            .FirstOrDefault(s => s.TopicId == 100000000 &&
                                 s.TreatmentType == "SortlessGrid" &&
                                 s.RecommendationList != null);

        if (recommendedSort?.RecommendationList == null) return [];

        var gameItems = new List<QuickPlayGameItem>();
        foreach (var rec in recommendedSort.RecommendationList)
        {
            if (rec.ContentType != "Game") continue;
            if (response.ContentMetadata?.Game != null &&
                response.ContentMetadata.Game.TryGetValue(rec.ContentId.ToString(CultureInfo.InvariantCulture), out var details))
            {
                gameItems.Add(new QuickPlayGameItem
                {
                    UniverseId = rec.ContentId,
                    PlaceId = details.RootPlaceId,
                    Name = details.Name ?? Strings.Menu_QuickPlay_UnknownGame,
                    Creator = "Unknown",
                    Playing = details.PlayerCount,
                    Visits = details.TotalUpVotes + details.TotalDownVotes,
                    Source = GameSource.None
                });
            }
            else
            {
                gameItems.Add(new QuickPlayGameItem
                {
                    UniverseId = rec.ContentId,
                    PlaceId = rec.ContentId,
                    Name = Strings.Menu_QuickPlay_UnknownGame,
                    Source = GameSource.None
                });
            }
        }

        return gameItems;
    }

    private static void LaunchRoblox(long placeId, string? jobId = null, string? accessCode = null, string? linkCode = null)
    {
        if (placeId == 0) return;
        string deeplink = $"roblox://experiences/start?placeId={placeId}";

        if (!string.IsNullOrEmpty(accessCode))
            deeplink += "&accessCode=" + Uri.EscapeDataString(accessCode);
        else if (IsValidJobId(jobId))
            deeplink += "&gameInstanceId=" + Uri.EscapeDataString(jobId!.Trim());
        else if (!string.IsNullOrEmpty(linkCode))
            deeplink += "&linkCode=" + Uri.EscapeDataString(linkCode);

        Process.Start(new ProcessStartInfo(deeplink) { UseShellExecute = true });
    }

    private void SwapSearchResults(ObservableCollection<OmniSearchContent> next)
    {
        // Thumbnails are owned by ImageLoader's bounded cache (and may be shared between
        // items/views), so they must not be disposed here: disposing a bitmap that is still
        // bound to an Image crashes the layout pass, and a disposed entry would be served
        // from the cache on the next lookup.
        SearchResults = next;
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    private void Dispose(bool disposing)
    {
        if (_disposed) return;

        if (disposing)
        {
            _searchDebounceCts?.Cancel();
            _gameInfoCts?.Cancel();
            _subplacesCts?.Cancel();
            _searchDebounceCts?.Dispose();
            _searchDebounceCts = null;

            _gameInfoCts?.Dispose();
            _gameInfoCts = null;

            _subplacesCts?.Dispose();
            _subplacesCts = null;

            AccountManager.Shared.ActiveAccountChanged -= _onAccountChangedUiRefresh;
            AccountManager.Shared.ActiveAccountChanged -= OnActiveAccountChanged;
        }

        _disposed = true;
    }
}