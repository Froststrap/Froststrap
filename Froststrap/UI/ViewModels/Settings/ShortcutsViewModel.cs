// SPDX-FileCopyrightText: 2026 Froststrap
// Copyright (C) Froststrap Team
//
// SPDX-License-Identifier: MPL-2.0

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using Avalonia.Threading;
using Avalonia.Media.Imaging;
using Froststrap.RobloxInterfaces;

namespace Froststrap.UI.ViewModels.Settings;

internal sealed class ShortcutsViewModel : NotifyPropertyChangedViewModel, IDisposable
{
    // Use .lnk as the canonical name.
    // Shortcut.cs resolves the correct filename internally
    public ShortcutTask DesktopIconTask { get; } = new("Desktop", Paths.Desktop, $"{ProjectInfo.Name}.lnk");
    public ShortcutTask StartMenuIconTask { get; } = new("StartMenu", Paths.WindowsStartMenu, $"{ProjectInfo.Name}.lnk");
    public ShortcutTask PlayerIconTask { get; } = ShortcutTask.ForLaunch(LaunchMode.Player, Strings.LaunchMenu_LaunchRoblox);
    public ShortcutTask StudioIconTask { get; } = ShortcutTask.ForLaunch(LaunchMode.Studio, Strings.LaunchMenu_LaunchRobloxStudio);
    public ShortcutTask SettingsIconTask { get; } = new("Settings", Paths.Desktop, $"{Strings.Menu_Title}.lnk", "--settings");
    public ExtractIconsTask ExtractIconsTask { get; } = new();

    protected override string[] LocalizedProperties => [nameof(PreviewName), nameof(PreviewId), nameof(ShortcutStatus), nameof(LinkPreviewName), nameof(LinkPreviewId), nameof(LinkShortcutStatus)];

    #region Fields
    private string _searchQuery = "";
    private bool _isGameSearchLoading;
    private string _placeId = "";
    private string _jobId = "";
    private string _accessCode = "";
    private LocalizedText _previewName = LocalizedText.Empty;
    private LocalizedText _previewId = LocalizedText.Empty;
    private Bitmap? _previewIcon;
    private LocalizedText _shortcutStatus = LocalizedText.Empty;
    private bool _isSearchFlyoutOpen;
    private OmniSearchContent? _selectedSearchResult;
    private CancellationTokenSource? _searchDebounceCts;
    private const int SearchPageSize = 10;
    private readonly List<OmniSearchContent> _searchBuffer = [];
    private string? _searchCursor;
    private bool _searchExhausted = true;
    private int _searchGeneration;
    private bool _isLoadingMoreSearch;
    private bool _isProcessingSelection;
    private int _linkResolveSeq;
    private string _gameLink = "";
    private string _linkPlaceId = "";
    private string _linkJobId = "";
    private string _linkAccessCode = "";
    private LocalizedText _linkPreviewName = LocalizedText.Empty;
    private LocalizedText _linkPreviewId = LocalizedText.Empty;
    private Bitmap? _linkPreviewIcon;
    private LocalizedText _linkShortcutStatus = LocalizedText.Empty;
    private CancellationTokenSource? _gameLinkDebounceCts;
    private int _gameLinkResolveSeq;
    private bool _linkAccessCodeIsLinkCode;
    private bool _disposed;
    #endregion

    #region Properties
    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            if (SetProperty(ref _searchQuery, value))
                OnSearchQueryChanged(value);
        }
    }

    public bool IsGameSearchLoading
    {
        get => _isGameSearchLoading;
        set => SetProperty(ref _isGameSearchLoading, value);
    }

    public string PlaceId
    {
        get => _placeId;
        set => SetProperty(ref _placeId, value);
    }

    public string JobId
    {
        get => _jobId;
        set => SetProperty(ref _jobId, value);
    }

    public string AccessCode
    {
        get => _accessCode;
        set => SetProperty(ref _accessCode, value);
    }

    public string GameLink
    {
        get => _gameLink;
        set
        {
            if (SetProperty(ref _gameLink, value))
                OnGameLinkChanged(value);
        }
    }

    public string LinkPreviewName
    {
        get => _linkPreviewName.ToString();
        set => SetText(ref _linkPreviewName, new(() => value));
    }

    public string LinkPreviewId
    {
        get => _linkPreviewId.ToString();
        set => SetText(ref _linkPreviewId, new(() => value));
    }

    public Bitmap? LinkPreviewIcon
    {
        get => _linkPreviewIcon;
        set => SetProperty(ref _linkPreviewIcon, value);
    }

    public string LinkShortcutStatus
    {
        get => _linkShortcutStatus.ToString();
        set => SetText(ref _linkShortcutStatus, new(() => value));
    }

    public string PreviewName
    {
        get => _previewName.ToString();
        set => SetText(ref _previewName, new(() => value));
    }

    public string PreviewId
    {
        get => _previewId.ToString();
        set => SetText(ref _previewId, new(() => value));
    }

    public Bitmap? PreviewIcon
    {
        get => _previewIcon;
        set => SetProperty(ref _previewIcon, value);
    }

    public string ShortcutStatus
    {
        get => _shortcutStatus.ToString();
        set => SetText(ref _shortcutStatus, new(() => value));
    }

    public bool IsSearchFlyoutOpen
    {
        get => _isSearchFlyoutOpen;
        set => SetProperty(ref _isSearchFlyoutOpen, value);
    }

    public OmniSearchContent? SelectedSearchResult
    {
        get => _selectedSearchResult;
        set
        {
            if (SetProperty(ref _selectedSearchResult, value))
                OnSelectedSearchResultChanged(value);
        }
    }

    public ObservableCollection<OmniSearchContent> SearchResults { get; } = [];

    public IAsyncRelayCommand CreateGameShortcutCommand { get; }
    public IAsyncRelayCommand CreateLinkShortcutCommand { get; }
    public IAsyncRelayCommand SearchGamesCommand { get; }
    public IRelayCommand ClearSearchCommand { get; }
    public IRelayCommand LoadMoreSearchResultsCommand { get; }
    #endregion

    public ShortcutsViewModel()
    {
        SetText(ref _previewName, new(() => Strings.Menu_Shortcuts_NoGameSelected), nameof(PreviewName));
        SetText(ref _previewId, new(() => string.Format(CultureInfo.CurrentCulture, Strings.Menu_RegionSelector_ID, 0)), nameof(PreviewId));
        SetText(ref _shortcutStatus, new(() => Strings.Menu_Shortcuts_Ready), nameof(ShortcutStatus));

        SetText(ref _linkPreviewName, new(() => Strings.Menu_Shortcuts_NoGameSelected), nameof(LinkPreviewName));
        SetText(ref _linkPreviewId, new(() => string.Format(CultureInfo.CurrentCulture, Strings.Menu_RegionSelector_ID, 0)), nameof(LinkPreviewId));
        SetText(ref _linkShortcutStatus, new(() => Strings.Menu_Shortcuts_Ready), nameof(LinkShortcutStatus));

        CreateGameShortcutCommand = new AsyncRelayCommand(CreateGameShortcut);
        CreateLinkShortcutCommand = new AsyncRelayCommand(CreateLinkShortcut);
        SearchGamesCommand = new AsyncRelayCommand(SearchGamesAsync);
        ClearSearchCommand = new RelayCommand(ClearSearch);
        LoadMoreSearchResultsCommand = new RelayCommand(LoadMoreSearchResults);
    }

    private async Task CreateGameShortcut()
    {
        if (string.IsNullOrEmpty(PlaceId) || PreviewName == Strings.Menu_Shortcuts_NoGameSelected)
        {
            SetText(ref _shortcutStatus, new(() => Strings.Menu_Shortcuts_SelectGameFirst), nameof(ShortcutStatus));
            return;
        }

        try
        {
            SetText(ref _shortcutStatus, new(() => Strings.Menu_Shortcuts_Processing), nameof(ShortcutStatus));

            await Shortcut.CreateGameShortcut(
                appPath: Paths.Process,
                displayName: PreviewName,
                placeId: PlaceId,
                jobId: JobId,
                accessCode: AccessCode,
                linkCode: null,
                icon: PreviewIcon,
                onStatus: status => ShortcutStatus = status
            );

            string createdName = PreviewName;
            SetText(ref _shortcutStatus, new(() => string.Format(CultureInfo.CurrentCulture, Strings.Menu_Shortcuts_Created, createdName)), nameof(ShortcutStatus));
        }
        catch (Exception ex)
        {
            SetText(ref _shortcutStatus, new(() => Strings.Menu_Shortcuts_Failed), nameof(ShortcutStatus));
            App.Logger.Error(ex, "Failed to create game shortcut");
        }
    }

    private async Task CreateLinkShortcut()
    {
        if (string.IsNullOrEmpty(_linkPlaceId) || LinkPreviewName == Strings.Menu_Shortcuts_NoGameSelected)
        {
            SetText(ref _linkShortcutStatus, new(() => Strings.Menu_Shortcuts_SelectGameFirst), nameof(LinkShortcutStatus));
            return;
        }

        try
        {
            SetText(ref _linkShortcutStatus, new(() => Strings.Menu_Shortcuts_Processing), nameof(LinkShortcutStatus));

            await Shortcut.CreateGameShortcut(
                appPath: Paths.Process,
                displayName: LinkPreviewName,
                placeId: _linkPlaceId,
                jobId: _linkJobId,
                accessCode: _linkAccessCodeIsLinkCode ? null : _linkAccessCode,
                linkCode: _linkAccessCodeIsLinkCode ? _linkAccessCode : null,
                icon: LinkPreviewIcon,
                onStatus: status => LinkShortcutStatus = status
            );

            string createdName = LinkPreviewName;
            SetText(ref _linkShortcutStatus, new(() => string.Format(CultureInfo.CurrentCulture, Strings.Menu_Shortcuts_Created, createdName)), nameof(LinkShortcutStatus));
        }
        catch (Exception ex)
        {
            SetText(ref _linkShortcutStatus, new(() => Strings.Menu_Shortcuts_Failed), nameof(LinkShortcutStatus));
            App.Logger.Error(ex, "Failed to create link shortcut");
        }
    }

    private void ClearSearch()
    {
        _isProcessingSelection = true;
        _linkResolveSeq++;
        _searchDebounceCts?.Cancel();

        SearchQuery = string.Empty;
        SearchResults.Clear();
        IsSearchFlyoutOpen = false;
        SelectedSearchResult = null;
        ResetSelectedGame();
        ResetSearchPaging();
        _isProcessingSelection = false;
    }

    private void ResetSelectedGame()
    {
        PlaceId = string.Empty;
        JobId = string.Empty;
        AccessCode = string.Empty;
        SetText(ref _previewName, new(() => Strings.Menu_Shortcuts_NoGameSelected), nameof(PreviewName));
        SetText(ref _previewId, new(() => string.Format(CultureInfo.CurrentCulture, Strings.Menu_RegionSelector_ID, 0)), nameof(PreviewId));
        PreviewIcon = null;
        SetText(ref _shortcutStatus, new(() => Strings.Menu_Shortcuts_Ready), nameof(ShortcutStatus));
    }

    private void ResetSearchPaging()
    {
        _searchGeneration++;
        _searchBuffer.Clear();
        _searchCursor = null;
        _searchExhausted = true;
    }

    private void OnSearchQueryChanged(string value)
    {
        if (_isProcessingSelection) return;

        if (string.IsNullOrWhiteSpace(value))
        {
            ClearSearch();
            return;
        }

        if (long.TryParse(value, out var id) && id > 0)
        {
            _linkResolveSeq++;
            PlaceId = id.ToString(CultureInfo.InvariantCulture);
            SetPendingGamePreview(id);
            _ = FetchInfoForId(id, CancellationToken.None);
        }
        else if (LooksLikeRobloxLink(value))
        {
            _linkResolveSeq++;
            _searchDebounceCts?.Cancel();
            SearchResults.Clear();
            IsSearchFlyoutOpen = false;
            SelectedSearchResult = null;
            ResetSelectedGame();
            _ = ResolvePastedLinkAsync(value.Trim(), _linkResolveSeq);
            return;
        }

        SelectedSearchResult = null;
        ResetSelectedGame();

        ResetSearchPaging();

        _searchDebounceCts?.Cancel();
        _searchDebounceCts?.Dispose();
        _searchDebounceCts = new CancellationTokenSource();

        _ = DebouncedSearchTriggerAsync(_searchDebounceCts.Token);
    }

    private static bool LooksLikeRobloxLink(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;

        string trimmed = value.Trim();

        return trimmed.StartsWith("roblox://", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("roblox-player:", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("roblox.com", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("ro.blox.com/", StringComparison.OrdinalIgnoreCase);
    }

    private async Task ResolvePastedLinkAsync(string link, int sequence)
    {
        SetText(ref _shortcutStatus, new(() => Strings.Menu_Shortcuts_UpdatingPreview), nameof(ShortcutStatus));

        string? command;

        try
        {
            command = await GameJoin.GetLaunchCommandByLink(link);
        }
        catch (Exception ex)
        {
            if (sequence != _linkResolveSeq)
                return;

            App.Logger.Error($"Failed to resolve pasted game link: {ex.Message}");
            SetText(ref _shortcutStatus, new(() => Strings.Menu_Shortcuts_InvalidLink), nameof(ShortcutStatus));
            return;
        }

        if (sequence != _linkResolveSeq)
            return;

        if (string.IsNullOrEmpty(command))
        {
            SetText(ref _shortcutStatus, new(() => Strings.Menu_Shortcuts_InvalidLink), nameof(ShortcutStatus));
            return;
        }

        GameJoinData joinData = GameJoin.GetJoinDataByLaunchCommand(command);

        if (joinData.PlaceId is not long placeId || placeId <= 0)
        {
            SetText(ref _shortcutStatus, new(() => Strings.Menu_Shortcuts_InvalidLink), nameof(ShortcutStatus));
            return;
        }

        _isProcessingSelection = true;
        PlaceId = placeId.ToString(CultureInfo.InvariantCulture);
        SearchQuery = PlaceId;
        JobId = IsValidJobId(joinData.JobId) ? joinData.JobId! : string.Empty;
        AccessCode = joinData.AccessCode ?? string.Empty;
        SetPendingGamePreview(placeId);
        _isProcessingSelection = false;

        await FetchInfoForId(placeId, CancellationToken.None);
    }

    private void SetPendingGamePreview(long placeId)
    {
        SetText(ref _previewName, new(() => string.Format(CultureInfo.CurrentCulture, Strings.Menu_Shortcuts_Game, placeId)), nameof(PreviewName));
        SetText(ref _previewId, new(() => string.Format(CultureInfo.CurrentCulture, Strings.Menu_RegionSelector_ID, placeId)), nameof(PreviewId));
        PreviewIcon = null;
        SetText(ref _shortcutStatus, new(() => Strings.Menu_Shortcuts_UpdatingPreview), nameof(ShortcutStatus));
    }

    private async Task DebouncedSearchTriggerAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(600, token);
            if (!token.IsCancellationRequested && !IsGameSearchLoading && !string.IsNullOrWhiteSpace(SearchQuery))
            {
                if (!long.TryParse(SearchQuery, out _))
                {
                    await SearchGamesAsync();
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private void OnSelectedSearchResultChanged(OmniSearchContent? value)
    {
        _linkResolveSeq++;
        _searchDebounceCts?.Cancel();

        if (value is null)
        {
            SetText(ref _previewName, new(() => Strings.Menu_Shortcuts_NoGameSelected), nameof(PreviewName));
            SetText(ref _previewId, new(() => string.Format(CultureInfo.CurrentCulture, Strings.Menu_RegionSelector_ID, 0)), nameof(PreviewId));
            PreviewIcon = null;
            SetText(ref _shortcutStatus, new(() => Strings.Menu_Shortcuts_Ready), nameof(ShortcutStatus));
            return;
        }

        _isProcessingSelection = true;
        PlaceId = value.RootPlaceId.ToString(CultureInfo.InvariantCulture);
        SearchQuery = PlaceId;
        PreviewName = value.Name!;
        SetText(ref _previewId, new(() => string.Format(CultureInfo.CurrentCulture, Strings.Menu_RegionSelector_ID, value.RootPlaceId)), nameof(PreviewId));
        PreviewIcon = value.ThumbnailBitmap;
        SetText(ref _shortcutStatus, new(() => Strings.Menu_Shortcuts_ReadyToCreate), nameof(ShortcutStatus));
        _isProcessingSelection = false;
        IsSearchFlyoutOpen = false;
    }

    private void OnGameLinkChanged(string value)
    {
        _gameLinkResolveSeq++;
        _gameLinkDebounceCts?.Cancel();
        _gameLinkDebounceCts?.Dispose();
        _gameLinkDebounceCts = null;

        if (string.IsNullOrWhiteSpace(value))
        {
            ResetLinkSelection();
            return;
        }

        ResetLinkSelection();
        SetText(ref _linkShortcutStatus, new(() => Strings.Menu_Shortcuts_UpdatingPreview), nameof(LinkShortcutStatus));

        _gameLinkDebounceCts = new CancellationTokenSource();
        _ = DebouncedGameLinkResolveAsync(value.Trim(), _gameLinkResolveSeq, _gameLinkDebounceCts.Token);
    }

    private async Task DebouncedGameLinkResolveAsync(string link, int sequence, CancellationToken token)
    {
        try
        {
            await Task.Delay(500, token);

            if (token.IsCancellationRequested || sequence != _gameLinkResolveSeq)
                return;

            if (!LooksLikeRobloxLink(link))
            {
                ResetLinkSelection();
                SetText(ref _linkShortcutStatus, new(() => Strings.Menu_Shortcuts_InvalidLink), nameof(LinkShortcutStatus));
                return;
            }

            await ResolveGameLinkAsync(link, sequence, token);
        }
        catch (OperationCanceledException) { }
    }

    private async Task ResolveGameLinkAsync(string link, int sequence, CancellationToken token)
    {
        ResetLinkSelection();
        SetText(ref _linkShortcutStatus, new(() => Strings.Menu_Shortcuts_UpdatingPreview), nameof(LinkShortcutStatus));

        string? command;

        try
        {
            command = await GameJoin.GetLaunchCommandByLink(link);
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested || sequence != _gameLinkResolveSeq)
                return;

            App.Logger.Error($"Failed to resolve pasted game link: {ex.Message}");
            ResetLinkSelection();
            SetText(ref _linkShortcutStatus, new(() => Strings.Menu_Shortcuts_InvalidLink), nameof(LinkShortcutStatus));
            return;
        }

        if (token.IsCancellationRequested || sequence != _gameLinkResolveSeq)
            return;

        if (string.IsNullOrEmpty(command))
        {
            ResetLinkSelection();
            SetText(ref _linkShortcutStatus, new(() => Strings.Menu_Shortcuts_InvalidLink), nameof(LinkShortcutStatus));
            return;
        }

        long placeId = 0;
        string? jobId = null;
        string? accessCode = null;
        string? linkCode = null;

        if (Uri.TryCreate(command, UriKind.Absolute, out Uri? uri))
        {
            var query = System.Web.HttpUtility.ParseQueryString(uri.Query);

            _ = long.TryParse(query["placeId"], NumberStyles.Integer, CultureInfo.InvariantCulture, out placeId);

            jobId = query["gameInstanceId"];
            accessCode = query["accessCode"];
            linkCode = query["linkCode"];
        }

        if (!IsValidJobId(jobId))
            jobId = null;

        if (placeId <= 0)
        {
            ResetLinkSelection();
            SetText(ref _linkShortcutStatus, new(() => Strings.Menu_Shortcuts_InvalidLink), nameof(LinkShortcutStatus));
            return;
        }

        _linkPlaceId = placeId.ToString(CultureInfo.InvariantCulture);
        _linkJobId = jobId ?? string.Empty;
        _linkAccessCode = accessCode ?? linkCode ?? string.Empty;
        _linkAccessCodeIsLinkCode = string.IsNullOrEmpty(accessCode) && !string.IsNullOrEmpty(linkCode);

        SetPendingLinkPreview(placeId);

        await FetchLinkPreviewAsync(placeId, token);
    }

    private static bool IsValidJobId(string? jobId) =>
        !string.IsNullOrWhiteSpace(jobId) && Guid.TryParse(jobId.Trim(), out _);

    private void ResetLinkSelection()
    {
        _linkPlaceId = string.Empty;
        _linkJobId = string.Empty;
        _linkAccessCode = string.Empty;
        _linkAccessCodeIsLinkCode = false;
        SetText(ref _linkPreviewName, new(() => Strings.Menu_Shortcuts_NoGameSelected), nameof(LinkPreviewName));
        SetText(ref _linkPreviewId, new(() => string.Format(CultureInfo.CurrentCulture, Strings.Menu_RegionSelector_ID, 0)), nameof(LinkPreviewId));
        LinkPreviewIcon = null;
        SetText(ref _linkShortcutStatus, new(() => Strings.Menu_Shortcuts_Ready), nameof(LinkShortcutStatus));
    }

    private void SetPendingLinkPreview(long placeId)
    {
        SetText(ref _linkPreviewName, new(() => string.Format(CultureInfo.CurrentCulture, Strings.Menu_Shortcuts_Game, placeId)), nameof(LinkPreviewName));
        SetText(ref _linkPreviewId, new(() => string.Format(CultureInfo.CurrentCulture, Strings.Menu_RegionSelector_ID, placeId)), nameof(LinkPreviewId));
        LinkPreviewIcon = null;
        SetText(ref _linkShortcutStatus, new(() => Strings.Menu_Shortcuts_UpdatingPreview), nameof(LinkShortcutStatus));
    }

    private async Task FetchLinkPreviewAsync(long placeId, CancellationToken token)
    {
        SetText(ref _linkShortcutStatus, new(() => Strings.Menu_Shortcuts_UpdatingPreview), nameof(LinkShortcutStatus));

        GamePreviewResult? preview = await FetchGamePreviewAsync(placeId, token);

        if (preview is null)
            return;

        if (!preview.PlaceExists)
            _linkPlaceId = string.Empty;

        SetText(ref _linkPreviewName, preview.Name, nameof(LinkPreviewName));
        SetText(ref _linkPreviewId, preview.Id, nameof(LinkPreviewId));
        LinkPreviewIcon = preview.Icon;
        SetText(ref _linkShortcutStatus, preview.Status, nameof(LinkShortcutStatus));
    }

    private async Task FetchInfoForId(long placeId, CancellationToken token)
    {
        SetText(ref _shortcutStatus, new(() => Strings.Menu_Shortcuts_UpdatingPreview), nameof(ShortcutStatus));

        GamePreviewResult? preview = await FetchGamePreviewAsync(placeId, token);

        if (preview is null)
            return;

        if (!preview.PlaceExists)
            PlaceId = string.Empty;

        SetText(ref _previewName, preview.Name, nameof(PreviewName));
        SetText(ref _previewId, preview.Id, nameof(PreviewId));
        PreviewIcon = preview.Icon;
        SetText(ref _shortcutStatus, preview.Status, nameof(ShortcutStatus));
    }

    private static async Task<GamePreviewResult?> FetchGamePreviewAsync(long placeId, CancellationToken token)
    {
        try
        {
            long? universeId;

            try
            {
                universeId = await UniverseDetails.ResolveUniverseId(placeId);
            }
            catch (Exception ex)
            {
                if (token.IsCancellationRequested)
                    return null;

                App.Logger.Error($"Failed to resolve universe ID for place {placeId}: {ex.Message}");

                return new GamePreviewResult(
                    new(() => string.Format(CultureInfo.CurrentCulture, Strings.Menu_Shortcuts_Game, placeId)),
                    new(() => string.Format(CultureInfo.CurrentCulture, Strings.Menu_RegionSelector_ID, placeId)),
                    null,
                    new(() => Strings.Menu_Shortcuts_ReadyWithManualId),
                    true);
            }

            if (token.IsCancellationRequested)
                return null;

            if (universeId is null)
            {
                return new GamePreviewResult(
                    new(() => Strings.Menu_Shortcuts_NoGameSelected),
                    new(() => string.Format(CultureInfo.CurrentCulture, Strings.Menu_RegionSelector_ID, 0)),
                    null,
                    new(() => Strings.Menu_Shortcuts_NotFound),
                    false);
            }

            if (UniverseDetails.LoadFromCache(universeId.Value) is null)
                await UniverseDetails.FetchSingle(universeId.Value);

            if (token.IsCancellationRequested)
                return null;

            var details = UniverseDetails.LoadFromCache(universeId.Value);

            if (details != null)
            {
                Bitmap? icon = await LoadBitmapFromUrl(details.Thumbnail.ImageUrl, token);

                if (token.IsCancellationRequested)
                    return null;

                return new GamePreviewResult(
                    new(() => details.Data.Name),
                    new(() => string.Format(CultureInfo.CurrentCulture, Strings.Menu_RegionSelector_ID, placeId)),
                    icon,
                    new(() => Strings.Menu_Shortcuts_ReadyToCreate),
                    true);
            }

            return new GamePreviewResult(
                new(() => string.Format(CultureInfo.CurrentCulture, Strings.Menu_Shortcuts_Game, placeId)),
                new(() => string.Format(CultureInfo.CurrentCulture, Strings.Menu_RegionSelector_ID, placeId)),
                null,
                new(() => Strings.Menu_Shortcuts_ReadyWithManualId),
                true);
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested)
                return null;

            App.Logger.Error($"Failed to fetch info for place {placeId}: {ex.Message}");

            return new GamePreviewResult(
                new(() => string.Format(CultureInfo.CurrentCulture, Strings.Menu_Shortcuts_Game, placeId)),
                new(() => string.Format(CultureInfo.CurrentCulture, Strings.Menu_RegionSelector_ID, placeId)),
                null,
                new(() => Strings.Menu_Shortcuts_ReadyWithManualId),
                true);
        }
    }

    private async Task SearchGamesAsync()
    {
        if (string.IsNullOrWhiteSpace(SearchQuery) || SearchQuery.Length < 3)
        {
            IsSearchFlyoutOpen = false;
            return;
        }

        int generation = ++_searchGeneration;
        IsGameSearchLoading = true;
        try
        {
            var (results, next) = await Experiences.SuggestPageAsync(SearchQuery);

            if (generation != _searchGeneration)
                return;

            _searchBuffer.Clear();
            _searchBuffer.AddRange(results);
            _searchCursor = next;
            _searchExhausted = String.IsNullOrEmpty(next);

            List<OmniSearchContent> chunk = _searchBuffer.Take(SearchPageSize).ToList();

            await Experiences.LoadSuggestionIconsAsync(chunk);

            if (generation != _searchGeneration)
                return;

            Dispatcher.UIThread.Post(() =>
            {
                if (generation != _searchGeneration)
                    return;

                SearchResults.Clear();
                foreach (var res in chunk) SearchResults.Add(res);
                IsSearchFlyoutOpen = SearchResults.Count > 0 && !string.IsNullOrWhiteSpace(SearchQuery);
            }, DispatcherPriority.Background);
        }
        catch (Exception ex)
        {
            App.Logger.Error($"Search error: {ex.Message}");
        }
        finally
        {
            IsGameSearchLoading = false;
        }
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

        Dispatcher.UIThread.Post(() =>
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

    private sealed record GamePreviewResult(LocalizedText Name, LocalizedText Id, Bitmap? Icon, LocalizedText Status, bool PlaceExists);

    private static async Task<Bitmap?> LoadBitmapFromUrl(string? url, CancellationToken token = default)
    {
        if (string.IsNullOrEmpty(url)) return null;

        try
        {
            var response = await App.HttpClient.GetByteArrayAsync(new Uri(url), token);
            using var ms = new MemoryStream(response);
            return new Bitmap(ms);
        }
        catch (Exception ex)
        {
            App.Logger.Error($"Failed to load preview bitmap: {ex.Message}");
            return null;
        }
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    private void Dispose(bool disposing)
    {
        if (_disposed)
            return;

        if (disposing)
        {
            _searchDebounceCts?.Cancel();
            _searchDebounceCts?.Dispose();
            _searchDebounceCts = null;

            _gameLinkDebounceCts?.Cancel();
            _gameLinkDebounceCts?.Dispose();
            _gameLinkDebounceCts = null;
        }

        _disposed = true;
    }
}
