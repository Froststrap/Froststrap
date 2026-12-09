// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using Froststrap.Integrations;
using Froststrap.Utility;
using System.Collections.ObjectModel;
using System.Windows.Input;

namespace Froststrap.UI.ViewModels.Dialogs;

internal enum ServerSortOrder
{
    Default,
    Newest,
    Oldest
}

internal sealed class ServerSortOption
{
    public string Content { get; init; } = "";
    public ServerSortOrder Order { get; init; }
}

internal sealed class RobloxServersDialogViewModel : NotifyPropertyChangedViewModel, IDisposable
{
    private const int PageSize = 100;

    private readonly long _placeId;
    private readonly long _universeId;
    private readonly bool _isTracked;

    private static readonly JsonSerializerOptions _historyLoadOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly CancellationTokenSource _disposeCts = new();
    private readonly HashSet<string> _displayedServerIds = [];

    private CancellationTokenSource? _fetchCts;
    private RobloxServerFetcher? _fetcher;

    private bool _isLoading;
    private bool _isLoadingMore;
    private bool _hasMoreServers;
    private bool _regionsLoaded;
    private bool _isCurrentGameApi;
    private bool _disposed;
    private int? _nextCursor;

    private List<ServerInfo> _allServers = [];
    private ObservableCollection<ServerInfo> _servers = [];
    private readonly ObservableCollection<string> _regions = [Strings.Common_All];
    private string _selectedRegion = Strings.Common_All;
    private ServerSortOption? _selectedSortOption;

    public RobloxServersDialogViewModel(
        long placeId,
        long universeId,
        UniverseDetails? details,
        bool isTracked)
    {
        _placeId = placeId;
        _universeId = universeId;
        _isTracked = isTracked;

        UniverseDetails = details;
        GameName = details?.Data?.Name ?? Strings.Menu_QuickPlay_UnknownGame;
        GameThumbnailUrl = details?.Thumbnail?.ImageUrl;
        IsCurrentGameApi = !isTracked;

        _selectedSortOption = SortOptions[0];

        RejoinServerCommand = new RelayCommand<object>(OnRejoinServer);
        RefreshCommand = new AsyncRelayCommand(LoadAsync, AsyncRelayCommandOptions.AllowConcurrentExecutions);
        LoadMoreCommand = new AsyncRelayCommand(LoadMoreAsync, () => HasMoreServers && !IsLoading && !IsLoadingMore);

        _ = LoadAsync();
    }

    public UniverseDetails? UniverseDetails { get; }

    public string GameName { get; }

    private string? _gameThumbnailUrl;
    public string? GameThumbnailUrl
    {
        get => _gameThumbnailUrl;
        set
        {
            if (!SetProperty(ref _gameThumbnailUrl, value))
                return;

            _ = LoadGameThumbnailBitmapAsync();
        }
    }

    private Bitmap? _gameThumbnailBitmap;
    public Bitmap? GameThumbnailBitmap
    {
        get => _gameThumbnailBitmap;
        private set => SetProperty(ref _gameThumbnailBitmap, value);
    }

    private bool _loadingGameThumbnail;
    private string? _loadedGameThumbnailUrl;

    private async Task LoadGameThumbnailBitmapAsync()
    {
        string? url = _gameThumbnailUrl;

        if (_loadingGameThumbnail || String.IsNullOrEmpty(url) || _loadedGameThumbnailUrl == url)
            return;

        _loadingGameThumbnail = true;

        try
        {
            Bitmap? bitmap = await ImageLoader.LoadAsync(url, 80);

            if (bitmap is null)
                return;

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_gameThumbnailUrl == url)
                {
                    GameThumbnailBitmap = bitmap;
                    _loadedGameThumbnailUrl = url;
                }
            });
        }
        finally
        {
            _loadingGameThumbnail = false;
        }
    }

    public bool IsCurrentGameApi
    {
        get => _isCurrentGameApi;
        private set
        {
            if (SetProperty(ref _isCurrentGameApi, value))
                OnPropertyChanged(nameof(IsTrackedGame));
        }
    }

    public bool IsTrackedGame => !IsCurrentGameApi;

    public ObservableCollection<ServerInfo> Servers
    {
        get => _servers;
        private set => SetProperty(ref _servers, value);
    }

    public ObservableCollection<string> Regions => _regions;

    public string SelectedRegion
    {
        get => _selectedRegion;
        set
        {
            if (SetProperty(ref _selectedRegion, value ?? Strings.Common_All) && !_isTracked)
                _ = ReloadServersAsync();
        }
    }

    public List<ServerSortOption> SortOptions { get; } =
    [
        new() { Content = Strings.Common_Default, Order = ServerSortOrder.Default },
        new() { Content = Strings.Menu_QuickPlay_Sort_Newest, Order = ServerSortOrder.Newest },
        new() { Content = Strings.Menu_QuickPlay_Sort_Oldest, Order = ServerSortOrder.Oldest }
    ];

    public ServerSortOption? SelectedSortOption
    {
        get => _selectedSortOption;
        set
        {
            if (SetProperty(ref _selectedSortOption, value))
                ApplySort();
        }
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
                LoadMoreCommand.NotifyCanExecuteChanged();
        }
    }

    public bool IsLoadingMore
    {
        get => _isLoadingMore;
        private set
        {
            if (SetProperty(ref _isLoadingMore, value))
                LoadMoreCommand.NotifyCanExecuteChanged();
        }
    }

    public bool HasMoreServers
    {
        get => _hasMoreServers;
        private set
        {
            if (SetProperty(ref _hasMoreServers, value))
                LoadMoreCommand.NotifyCanExecuteChanged();
        }
    }

    public ICommand RejoinServerCommand { get; }

    public IAsyncRelayCommand RefreshCommand { get; }

    public IAsyncRelayCommand LoadMoreCommand { get; }

    private async Task LoadAsync()
    {
        if (_disposed) return;

        if (!_isTracked)
        {
            await ReloadServersAsync();
            return;
        }

        if (IsLoading) return;

        IsLoading = true;
        try
        {
            await LoadTrackedServersAsync();
        }
        catch (Exception ex)
        {
            App.Logger.Error($"Failed to load servers: {ex.Message}");
        }
        finally
        {
            if (!_disposed)
                IsLoading = false;
        }
    }

    private async Task LoadTrackedServersAsync()
    {
        string cachePath = Path.Combine(Paths.Cache, "GameHistory.json");
        if (!File.Exists(cachePath))
            return;

        var entries = await Task.Run(() =>
        {
            try
            {
                string json = File.ReadAllText(cachePath);
                return JsonHelper.Deserialize<List<GameHistoryEntry>>(json, _historyLoadOptions) ?? [];
            }
            catch
            {
                return [];
            }
        });

        var entry = entries.FirstOrDefault(x => x.UniverseId == _universeId);
        if (entry == null)
            return;

        var sorted = entry.Servers.OrderByDescending(x => x.JoinedAt).ToList();
        foreach (var s in sorted) s.IsLatest = false;
        if (sorted.Count > 0) sorted[0].IsLatest = true;

        await Dispatcher.UIThread.InvokeAsync(() => ReplaceServers(sorted));
    }

    private async Task ReloadServersAsync()
    {
        if (_disposed) return;

        if (_fetchCts is { } previousCts)
        {
            await previousCts.CancelAsync();
            previousCts.Dispose();
        }

        _fetchCts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
        var token = _fetchCts.Token;

        IsLoading = true;
        _nextCursor = null;
        HasMoreServers = false;

        try
        {
            _fetcher ??= new RobloxServerFetcher();
            await EnsureRegionsAsync(token);

            var (servers, next) = await _fetcher.FetchServersAsync(_placeId, _selectedRegion, null, PageSize, token);
            if (token.IsCancellationRequested) return;

            _nextCursor = next;
            HasMoreServers = next.HasValue;

            ReplaceServers(MapServers(servers));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.Error($"Failed to load servers: {ex.Message}");
        }
        finally
        {
            if (!token.IsCancellationRequested)
                IsLoading = false;
        }
    }

    private async Task LoadMoreAsync()
    {
        if (_disposed || _isTracked || _fetcher == null || IsLoading || IsLoadingMore || !HasMoreServers)
            return;

        var token = _fetchCts?.Token ?? _disposeCts.Token;
        IsLoadingMore = true;

        try
        {
            var (servers, next) = await _fetcher.FetchServersAsync(_placeId, _selectedRegion, _nextCursor, PageSize, token);
            if (token.IsCancellationRequested) return;

            _nextCursor = next;
            HasMoreServers = next.HasValue;

            AppendServers(MapServers(servers));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.Error($"Failed to load more servers: {ex.Message}");
        }
        finally
        {
            if (!_disposed)
                IsLoadingMore = false;
        }
    }

    private async Task EnsureRegionsAsync(CancellationToken token)
    {
        if (_regionsLoaded || _fetcher == null)
            return;

        _regionsLoaded = true;

        var result = await _fetcher.GetDatacentersAsync(token);
        if (result == null)
            return;

        SetRegionOptions(result.Value.regions);
    }

    private void SetRegionOptions(IEnumerable<string> regions)
    {
        foreach (var region in regions)
        {
            if (!_regions.Contains(region, StringComparer.OrdinalIgnoreCase))
                _regions.Add(region);
        }
    }

    private static List<ServerInfo> MapServers(IEnumerable<ServerInstance> servers)
    {
        var list = new List<ServerInfo>();

        foreach (var s in servers)
        {
            if (string.IsNullOrEmpty(s.Id))
                continue;

            list.Add(new ServerInfo
            {
                JobId = s.Id,
                Region = string.IsNullOrEmpty(s.Region) ? "Unknown" : s.Region,
                JoinedAt = s.FirstSeen ?? default,
                Uptime = s.UptimeDisplay
            });
        }

        return list;
    }

    private void ReplaceServers(IEnumerable<ServerInfo> servers)
    {
        _displayedServerIds.Clear();
        _allServers = [];

        foreach (var s in servers)
        {
            if (_displayedServerIds.Add(s.JobId))
                _allServers.Add(s);
        }

        ApplySort();
    }

    private void AppendServers(IEnumerable<ServerInfo> servers)
    {
        bool added = false;

        foreach (var s in servers)
        {
            if (_displayedServerIds.Add(s.JobId))
            {
                _allServers.Add(s);
                added = true;
            }
        }

        if (added)
            ApplySort();
    }

    private void ApplySort()
    {
        IEnumerable<ServerInfo> view = _allServers;

        view = _selectedSortOption?.Order switch
        {
            ServerSortOrder.Newest => view.OrderByDescending(s => s.JoinedAt),
            ServerSortOrder.Oldest => view.OrderBy(s => s.JoinedAt),
            _ => view
        };

        Servers = new ObservableCollection<ServerInfo>(view);
    }

    private void OnRejoinServer(object? param)
    {
        if (param is ServerInfo server)
            Launch(_placeId, server.JobId);
    }

    private static void Launch(long placeId, string? jobId = null, string? accessCode = null)
    {
        if (placeId == 0) return;

        string deeplink = $"roblox://experiences/start?placeId={placeId}";

        if (!string.IsNullOrEmpty(accessCode))
            deeplink += "&accessCode=" + Uri.EscapeDataString(accessCode);
        else if (!string.IsNullOrEmpty(jobId))
            deeplink += "&gameInstanceId=" + Uri.EscapeDataString(jobId);

        Process.Start(new ProcessStartInfo(deeplink) { UseShellExecute = true });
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
            _disposeCts.Cancel();
            _disposeCts.Dispose();

            _fetchCts?.Cancel();
            _fetchCts?.Dispose();
            _fetchCts = null;

            _fetcher?.Dispose();
            _fetcher = null;
        }

        _disposed = true;
    }
}