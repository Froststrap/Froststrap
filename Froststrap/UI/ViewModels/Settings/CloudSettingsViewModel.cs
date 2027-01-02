// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.Collections.ObjectModel;
using System.Windows.Input;
using Avalonia;
using Avalonia.Media;
using CommunityToolkit.Mvvm.Input;
using Froststrap.Integrations.AccountManager;
using Froststrap.Integrations.Cloud;
using Froststrap.Localisation;
using LucideAvalonia.Enum;
using Froststrap.Services;

namespace Froststrap.UI.ViewModels.Settings;

internal sealed record CloudTotalViewModel(
    long UniverseId,
    long TotalSeconds,
    string DisplayTime,
    long ObservedSeconds = 0,
    long CreditedSeconds = 0,
    long EligibleSeconds = 0,
    string? TrustState = null,
    bool? LeaderboardEligible = null);

internal sealed class CloudDeviceItem
{
    public CloudDeviceItem(CloudDeviceResponse device, bool isRevoked)
    {
        Device = device;
        IsRevoked = isRevoked;
    }

    public CloudDeviceResponse Device { get; }
    public string Id => Device.Id;
    public string Name => Device.Name;
    public bool IsRevoked { get; }
    public bool IsActive => !IsRevoked;
    public bool CanRevoke => IsActive;
    public string PlatformText => FormatPlatform(Device.Platform);
    public string LastActiveText => string.Format(
        CultureInfo.CurrentCulture,
        Strings.Menu_Integrations_Cloud_LastActive,
        CloudAccountPresentation.RelativeTime(Device.LastSeenAt));
    public string DetailsText => $"{PlatformText} · {LastActiveText}";
    public string StatusText => IsRevoked
        ? Strings.Menu_Integrations_Cloud_DeviceStatus_Revoked
        : Strings.Menu_Integrations_Cloud_DeviceStatus_Active;
    public IBrush StatusForeground => IsRevoked
        ? CloudUiBrushes.StatusForeground(CloudAccountStatus.Unavailable)
        : CloudUiBrushes.StatusForeground(CloudAccountStatus.Active);
    public IBrush StatusBackground => IsRevoked
        ? CloudUiBrushes.StatusBackground(CloudAccountStatus.Unavailable)
        : CloudUiBrushes.StatusBackground(CloudAccountStatus.Active);

    private static string FormatPlatform(string platform)
        => platform.ToUpperInvariant() switch
        {
            "WINDOWS" => "Windows",
            "LINUX" => "Linux",
            "MACOS" => "macOS",
            _ => string.IsNullOrWhiteSpace(platform) ? "Unknown" : char.ToUpperInvariant(platform[0]) + platform[1..]
        };
}

internal static class CloudUiBrushes
{
    public static IBrush StatusForeground(CloudAccountStatus status)
        => status switch
        {
            CloudAccountStatus.Active => Resource("SystemFillColorSuccessBrush", Color.Parse("#0F7B0F")),
            CloudAccountStatus.Suspended or CloudAccountStatus.SessionExpired
                => Resource("SystemFillColorCautionBrush", Color.Parse("#9D5D00")),
            CloudAccountStatus.DeletionPending => Resource("SystemFillColorCriticalBrush", Color.Parse("#C42B1C")),
            _ => Resource("TextFillColorSecondaryBrush", Color.Parse("#8A8A8A"))
        };

    public static IBrush StatusBackground(CloudAccountStatus status)
        => status switch
        {
            CloudAccountStatus.Active => Resource("SystemFillColorSuccessBackgroundBrush", Color.Parse("#200F7B0F")),
            CloudAccountStatus.Suspended or CloudAccountStatus.SessionExpired
                => Resource("SystemFillColorCautionBackgroundBrush", Color.Parse("#209D5D00")),
            CloudAccountStatus.DeletionPending => Resource("SystemFillColorCriticalBackgroundBrush", Color.Parse("#20C42B1C")),
            _ => Resource("ControlFillColorSecondaryBrush", Color.Parse("#20808080"))
        };

    private static IBrush Resource(string key, Color fallback)
        => Application.Current?.TryGetResource(key, null, out object? resource) == true && resource is IBrush brush
            ? brush
            : new SolidColorBrush(fallback);
}

internal sealed class CloudSettingsViewModel : NotifyPropertyChangedViewModel
{
    public const string DiscordInviteUrl = "https://discord.gg/KdR9vpRcUN";

    private readonly List<CloudDeviceResponse> _revokedDevices = [];
    private CloudServices? _services;
    private CloudEnvironment _selectedEnvironment = CloudEnvironment.Production;
    private CloudAccountRecord? _selectedAccount;
    private string _deviceName;
    private string _robloxUserId;
    private string _linkCode = string.Empty;
    private string _generatedLinkCode = string.Empty;
    private string? _linkCodeExpiration;
    private string? _errorMessage;
    private string _status = Strings.Menu_Integrations_Cloud_NotSignedIn;
    private bool _isBusy;
    private bool _isRefreshing;
    private long _localPlaytimeSeconds;
    private long _localPendingSeconds;
    private CloudOutboxStats _outboxStats = new(0, 0, 0);
    private CloudSyncStateRecord? _syncState;
    private bool _enableSync;
    private bool _isExpanded;
    private bool _isDevicesExpanded;
    private CloudAccountStatus _accountStatus = CloudAccountStatus.NotLinked;
    private CloudRobloxOAuthStatusResponse? _robloxLink;
    private bool _isLinkingRoblox;

    public ObservableCollection<CloudAccountRecord> Accounts { get; } = [];
    public ObservableCollection<CloudDeviceItem> Devices { get; } = [];
    public ObservableCollection<CloudTotalViewModel> CloudTotals { get; } = [];

    public CloudEnvironment SelectedEnvironment
    {
        get => _selectedEnvironment;
        set
        {
            if (value != CloudEnvironment.Production) return;
            if (!SetProperty(ref _selectedEnvironment, value)) return;
            if (SelectedAccount != null)
                App.Settings.Prop.CloudActiveAccountIds[CloudAuthService.EnvironmentName(_selectedEnvironment)] = SelectedAccount.AccountId;
            App.Settings.Prop.CloudApiEnvironment = value;
            App.Settings.SaveSetting(nameof(App.Settings.Prop.CloudApiEnvironment));
            App.Settings.SaveSetting(nameof(App.Settings.Prop.CloudActiveAccountIds));
            _ = RefreshAsync();
        }
    }

    public CloudAccountRecord? SelectedAccount
    {
        get => _selectedAccount;
        set
        {
            if (!SetProperty(ref _selectedAccount, value)) return;
            ResetRobloxLink();
            SetActiveAccountSetting(value);
            App.Settings.SaveSetting(nameof(App.Settings.Prop.CloudActiveAccountIds));
            _services?.SetActiveAccount(value);
            OnPropertyChanged(nameof(AccountIdText));
            OnPropertyChanged(nameof(RobloxUserIdText));
            OnPropertyChanged(nameof(DeviceText));
            OnPropertyChanged(nameof(MaskedAccountId));
            OnPropertyChanged(nameof(HasSelectedAccount));
            OnPropertyChanged(nameof(IsNotLinked));
            OnPropertyChanged(nameof(CanLinkDevice));
            _ = RefreshSelectedAccountAsync();
        }
    }

    public string DeviceName { get => _deviceName; set => SetProperty(ref _deviceName, value); }
    public string RobloxUserId { get => _robloxUserId; set => SetProperty(ref _robloxUserId, value); }
    public string LinkCode { get => _linkCode; set => SetProperty(ref _linkCode, value); }
    public string GeneratedLinkCode { get => _generatedLinkCode; private set => SetProperty(ref _generatedLinkCode, value); }
    public string? LinkCodeExpiration { get => _linkCodeExpiration; private set => SetProperty(ref _linkCodeExpiration, value); }
    public string? ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetProperty(ref _errorMessage, value))
                OnPropertyChanged(nameof(HasErrorMessage));
        }
    }
    public bool HasErrorMessage => !string.IsNullOrWhiteSpace(ErrorMessage);
    public string Status { get => _status; private set => SetProperty(ref _status, value); }

    public bool EnableSync
    {
        get => _enableSync;
        set
        {
            if (!SetProperty(ref _enableSync, value)) return;
            App.Settings.Prop.CloudSyncEnabled = value;
            OnPropertyChanged(nameof(AccountStatusMessage));
        }
    }

    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetProperty(ref _isExpanded, value);
    }

    public bool IsDevicesExpanded
    {
        get => _isDevicesExpanded;
        set => SetProperty(ref _isDevicesExpanded, value);
    }

    public bool IsBusy { get => _isBusy; private set => SetProperty(ref _isBusy, value); }
    public bool IsRefreshing { get => _isRefreshing; private set => SetProperty(ref _isRefreshing, value); }
    public long LocalPlaytimeSeconds { get => _localPlaytimeSeconds; private set { if (SetProperty(ref _localPlaytimeSeconds, value)) OnPropertyChanged(nameof(LocalPlaytimeText)); } }
    public long LocalPendingSeconds { get => _localPendingSeconds; private set { if (SetProperty(ref _localPendingSeconds, value)) OnPropertyChanged(nameof(LocalPendingText)); } }
    public CloudOutboxStats OutboxStats { get => _outboxStats; private set { if (SetProperty(ref _outboxStats, value)) OnPropertyChanged(nameof(OutboxPendingText)); } }
    public CloudSyncStateRecord? SyncState
    {
        get => _syncState;
        private set
        {
            if (!SetProperty(ref _syncState, value)) return;
            OnPropertyChanged(nameof(LastSyncText));
            OnPropertyChanged(nameof(LastSuccessfulSyncText));
        }
    }

    public CloudAccountStatus AccountStatus
    {
        get => _accountStatus;
        private set
        {
            if (!SetProperty(ref _accountStatus, value)) return;
            OnPropertyChanged(nameof(AccountStatusText));
            OnPropertyChanged(nameof(AccountStatusMessage));
            OnPropertyChanged(nameof(AccountStatusForeground));
            OnPropertyChanged(nameof(AccountStatusBackground));
            OnPropertyChanged(nameof(CanLinkDevice));
        }
    }

    public string AccountStatusText => CloudAccountPresentation.Title(AccountStatus);
    public string AccountStatusMessage => !EnableSync && AccountStatus == CloudAccountStatus.Active
        ? Strings.Menu_Integrations_Cloud_Message_SyncDisabled
        : CloudAccountPresentation.Message(AccountStatus);
    public IBrush AccountStatusForeground => CloudUiBrushes.StatusForeground(AccountStatus);
    public IBrush AccountStatusBackground => CloudUiBrushes.StatusBackground(AccountStatus);

    // Null until the server has answered, so the page never offers the wrong action.
    private CloudRobloxOAuthStatusResponse? RobloxLink
    {
        get => _robloxLink;
        set
        {
            if (SetProperty(ref _robloxLink, value)) NotifyRobloxLinkChanged();
        }
    }

    public bool IsLinkingRoblox
    {
        get => _isLinkingRoblox;
        private set
        {
            if (SetProperty(ref _isLinkingRoblox, value)) NotifyRobloxLinkChanged();
        }
    }

    public bool ShowRobloxLink => RobloxLink != null || IsLinkingRoblox;
    public bool CanLinkRoblox => !IsLinkingRoblox && RobloxLink is { Linked: false };
    public bool IsRobloxLinked => !IsLinkingRoblox && RobloxLink is { Linked: true };
    public string RobloxLinkText
    {
        get
        {
            if (IsLinkingRoblox) return Strings.Menu_Integrations_Cloud_OAuthInProgress;
            return IsRobloxLinked
                ? string.Format(CultureInfo.CurrentCulture, Strings.Menu_Integrations_Cloud_LinkedRobloxUsername, LinkedRobloxName)
                : Strings.Menu_Integrations_Cloud_RobloxAccount_Description;
        }
    }
    private string? LinkedRobloxName => RobloxLink?.RobloxUsername ?? RobloxLink?.RobloxUserId;

    public string AccountIdText => SelectedAccount?.AccountId ?? Strings.Menu_Integrations_Cloud_NotSignedIn;
    public string RobloxUserIdText => SelectedAccount?.RobloxUserId ?? "—";
    public string DeviceText => SelectedAccount == null ? "—" : $"{SelectedAccount.DeviceName} ({SelectedAccount.Platform})";
    public bool HasSelectedAccount => SelectedAccount != null;
    public bool IsNotLinked => SelectedAccount == null;
    public bool CanLinkDevice => IsNotLinked || AccountStatus == CloudAccountStatus.SessionExpired;
    public string MaskedAccountId => CloudAccountPresentation.MaskAccountId(SelectedAccount?.AccountId);
    public string LinkedDevicesText => CloudAccountPresentation.LinkedDeviceCount(Devices.Count(device => device.IsActive));
    public bool HasDevices => Devices.Count > 0;
    public bool HasNoDevices => Devices.Count == 0;
    public string LocalPlaytimeText => FormatDuration(LocalPlaytimeSeconds);
    public string LocalPendingText => FormatDuration(LocalPendingSeconds);
    public string OutboxPendingText => $"{OutboxStats.EventCount} events / {FormatDuration(OutboxStats.Seconds)} ({OutboxStats.BlockedEventCount} blocked)";
    public string LastSyncText => SyncState?.LastSuccessfulSyncAt is long timestamp
        ? DateTimeOffset.FromUnixTimeSeconds(timestamp).ToLocalTime().ToString("g", CultureInfo.CurrentCulture)
        : "—";
    public string LastSuccessfulSyncText => CloudAccountPresentation.LastSuccessfulSync(SyncState?.LastSuccessfulSyncAt);

    public IAsyncRelayCommand RegisterOrLinkCommand { get; }
    public IAsyncRelayCommand CreateLinkCodeCommand { get; }
    public IAsyncRelayCommand RefreshCommand { get; }
    public IAsyncRelayCommand SyncNowCommand { get; }
    public IAsyncRelayCommand LogoutCommand { get; }
    public IAsyncRelayCommand<CloudDeviceItem> RevokeDeviceCommand { get; }
    public IAsyncRelayCommand LinkRobloxCommand { get; }
    public ICommand CancelLinkRobloxCommand { get; }
    public IAsyncRelayCommand UnlinkRobloxCommand { get; }

    public CloudSettingsViewModel()
    {
        _services = App.CloudServices;
        _selectedEnvironment = CloudEnvironment.Production;
        if (App.Settings.Prop.CloudApiEnvironment != CloudEnvironment.Production)
        {
            App.Settings.Prop.CloudApiEnvironment = CloudEnvironment.Production;
            App.Settings.SaveSetting(nameof(App.Settings.Prop.CloudApiEnvironment));
        }
        _deviceName = Environment.MachineName.Length > 64 ? Environment.MachineName[..64] : Environment.MachineName;
        _robloxUserId = AccountManager.Shared.ActiveAccount?.UserId.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        _enableSync = App.Settings.Prop.CloudSyncEnabled;

        RegisterOrLinkCommand = new AsyncRelayCommand(RegisterOrLinkAsync, () => !IsBusy);
        CreateLinkCodeCommand = new AsyncRelayCommand(CreateLinkCodeAsync, () => !IsBusy && SelectedAccount != null);
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => !IsBusy);
        SyncNowCommand = new AsyncRelayCommand(SyncNowAsync, () => !IsBusy && SelectedAccount != null);
        LogoutCommand = new AsyncRelayCommand(LogoutAsync, () => !IsBusy && SelectedAccount != null);
        RevokeDeviceCommand = new AsyncRelayCommand<CloudDeviceItem>(RevokeDeviceAsync, device => !IsBusy && SelectedAccount != null && device is { CanRevoke: true });
        LinkRobloxCommand = new AsyncRelayCommand(LinkRobloxAsync, () => !IsBusy && SelectedAccount != null);
        CancelLinkRobloxCommand = LinkRobloxCommand.CreateCancelCommand();
        UnlinkRobloxCommand = new AsyncRelayCommand(UnlinkRobloxAsync, () => !IsBusy && SelectedAccount != null);
        _ = RefreshAsync();
    }

    private async Task RegisterOrLinkAsync()
    {
        if (_services == null) return;
        await RunBusyAsync(async () =>
        {
            string? linkCode = string.IsNullOrWhiteSpace(LinkCode) ? null : LinkCode.Trim();
            string? robloxId = linkCode != null || string.IsNullOrWhiteSpace(RobloxUserId) ? null : RobloxUserId.Trim();
            var request = new CloudRegisterRequest(
                DeviceName.Trim(),
                GetPlatformName(),
                App.Version,
                robloxId,
                linkCode);
            var account = await _services.Auth(SelectedEnvironment).RegisterDeviceAsync(SelectedEnvironment, request);
            LinkCode = string.Empty;
            SetActiveAccountSetting(account);
            App.Settings.SaveSetting(nameof(App.Settings.Prop.CloudActiveAccountIds));
            _services.SetActiveAccount(account);
            await _services.PlaytimeEvents.EvaluateAsync();
            if (Accounts.All(item => item.AccountId != account.AccountId || item.Environment != account.Environment))
                Accounts.Add(account);
            SetSelectedAccount(account);
            await LoadSelectedAccountAsync(account);
            await _services.SyncEngine.SyncNowAsync(account);
        });
    }

    private async Task CreateLinkCodeAsync()
    {
        if (_services == null || SelectedAccount == null) return;
        await RunBusyAsync(async () =>
        {
            var response = await _services.Auth(SelectedEnvironment).CreateLinkCodeAsync(SelectedAccount);
            GeneratedLinkCode = response.Value!.LinkCode;
            LinkCodeExpiration = string.Format(CultureInfo.CurrentCulture,
                Strings.Menu_Integrations_Cloud_LinkCodeExpires,
                response.Value.ExpiresAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture));
        });
    }

    private async Task RefreshAsync()
    {
        _services ??= App.CloudServices;
        if (_services == null || App.PlaytimeDatabase == null)
        {
            Status = Strings.Menu_Integrations_Cloud_NotSignedIn;
            AccountStatus = CloudAccountStatus.NotLinked;
            return;
        }

        await RunBusyAsync(async () =>
        {
            IsRefreshing = true;
            var allAccounts = await App.PlaytimeDatabase.GetCloudAccountsAsync();
            Accounts.Clear();
            foreach (var account in allAccounts.Where(item => item.Environment == CloudAuthService.EnvironmentName(SelectedEnvironment)))
                Accounts.Add(account);

            var selectedAccountId = App.Settings.Prop.CloudActiveAccountIds.GetValueOrDefault(CloudAuthService.EnvironmentName(SelectedEnvironment));
            var selected = Accounts.FirstOrDefault(item => item.AccountId == selectedAccountId)
                ?? (Accounts.Count == 1 ? Accounts[0] : null);
            SetSelectedAccount(selected);
            if (selected == null)
            {
                ClearDevices();
                CloudTotals.Clear();
                Status = Strings.Menu_Integrations_Cloud_NotSignedIn;
                AccountStatus = CloudAccountStatus.NotLinked;
                LocalPendingSeconds = 0;
                OutboxStats = new CloudOutboxStats(0, 0, 0);
                return;
            }
            await LoadSelectedAccountAsync(selected);
        }, refresh: true);
    }

    private async Task RefreshSelectedAccountAsync()
    {
        _services ??= App.CloudServices;
        if (IsBusy || _isRefreshing || _services == null || SelectedAccount == null) return;
        await RunBusyAsync(() => LoadSelectedAccountAsync(SelectedAccount));
    }

    private async Task LoadSelectedAccountAsync(CloudAccountRecord account)
    {
        if (_services == null || App.PlaytimeDatabase == null) return;
        _services.SetActiveAccount(account);
        var db = App.PlaytimeDatabase;
        var auth = _services.Auth(SelectedEnvironment);
        SyncState = await db.GetCloudSyncStateAsync(account.Environment, account.AccountId);
        CloudAccountStatus status;

        try
        {
            var tokens = await auth.GetTokensAsync(account);
            if (tokens == null)
            {
                status = SyncState?.Status switch
                {
                    CloudAccountStatuses.Suspended => CloudAccountStatus.Suspended,
                    CloudAccountStatuses.DeletionPending => CloudAccountStatus.DeletionPending,
                    _ => CloudAccountStatus.SessionExpired
                };
                if (status == CloudAccountStatus.SessionExpired
                    && !string.Equals(SyncState?.Status, CloudAccountStatuses.ReauthenticationRequired, StringComparison.Ordinal))
                {
                    await PersistSyncStateAsync(account, CloudAccountStatuses.ReauthenticationRequired, "authentication_required");
                }
                MergeDevices([]);
            }
            else
            {
                var devices = await auth.GetDevicesAsync(account);
                MergeDevices(devices.Value?.Devices ?? []);
                status = CloudAccountStatus.Active;
                try
                {
                    await _services.SyncEngine.RefreshTotalsAsync(account);
                }
                catch (Exception ex) when (IsCloudAvailabilityError(ex))
                {
                    status = CloudAccountStatus.Unavailable;
                }
                SyncState = await db.GetCloudSyncStateAsync(account.Environment, account.AccountId);
                if (CloudAccountStatuses.IsTerminalSyncStatus(SyncState?.Status))
                {
                    await PersistSyncStateAsync(account, "idle", null);
                }
            }
        }
        catch (Exception ex) when (IsCloudAvailabilityError(ex) || ex is CloudApiException or CloudAuthenticationException)
        {
            status = CloudAccountStatuses.FromException(ex);
            if (CloudAccountStatuses.TryGetPersistedStatusForException(ex, out string persistedStatus))
                await PersistSyncStateAsync(account, persistedStatus, CloudAccountStatuses.ErrorCodeForException(ex));
            if (status is CloudAccountStatus.Suspended or CloudAccountStatus.DeletionPending or CloudAccountStatus.SessionExpired)
                MergeDevices([]);
            App.Logger.Warn($"Cloud account state refresh failed: {ex.Message}");
        }

        AccountStatus = status;
        Status = CloudAccountPresentation.Title(status);
        if (status == CloudAccountStatus.Active)
            await LoadRobloxLinkAsync(account);
        else
            RobloxLink = null;
        await LoadLocalPlaytimeAsync(account);
    }

    private async Task LoadRobloxLinkAsync(CloudAccountRecord account)
    {
        if (_services == null) return;
        try
        {
            var link = await _services.Auth(SelectedEnvironment).GetRobloxLinkAsync(account);
            if (Equals(SelectedAccount, account))
                RobloxLink = link;
        }
        catch (Exception ex)
        {
            // Syncing works without this, so it isn't shown as an error.
            App.Logger.Warn($"Roblox link status refresh failed: {ex.Message}");
        }
    }

    // Waits for the user's browser, so it doesn't use RunBusyAsync, which would lock the page.
    private async Task LinkRobloxAsync(CancellationToken ct)
    {
        if (_services == null || SelectedAccount is not { } account) return;
        ErrorMessage = null;
        IsLinkingRoblox = true;
        try
        {
            var link = await _services.Auth(SelectedEnvironment).LinkRobloxAsync(
                account, url => Froststrap.Utility.Threading.ShellExecute(url.AbsoluteUri), ct);
            if (Equals(SelectedAccount, account))
                RobloxLink = link;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The user may have finished in the browser just before cancelling.
            await LoadRobloxLinkAsync(account);
        }
        catch (Exception ex)
        {
            App.Logger.Error(ex, "Roblox linking failed");
            await LoadRobloxLinkAsync(account);
            if (Equals(SelectedAccount, account) && RobloxLink is not { Linked: true })
                ErrorMessage = CloudErrorMessages.Describe(ex);
        }
        finally
        {
            IsLinkingRoblox = false;
        }
    }

    private async Task UnlinkRobloxAsync()
    {
        if (_services == null || SelectedAccount is not { } account) return;
        var answer = await Frontend.ShowMessageBox(
            string.Format(CultureInfo.CurrentCulture, Strings.Menu_Integrations_Cloud_UnlinkRobloxConfirm, LinkedRobloxName),
            MessageBoxImage.Warning,
            MessageBoxButton.YesNo);
        if (answer != MessageBoxResult.Yes) return;

        await RunBusyAsync(async () =>
        {
            await _services.Auth(SelectedEnvironment).UnlinkRobloxAsync(account);
            await LoadRobloxLinkAsync(account);
        });
    }

    private void ResetRobloxLink()
    {
        LinkRobloxCommand.Cancel();
        RobloxLink = null;
    }

    private void NotifyRobloxLinkChanged()
    {
        OnPropertyChanged(nameof(ShowRobloxLink));
        OnPropertyChanged(nameof(CanLinkRoblox));
        OnPropertyChanged(nameof(IsRobloxLinked));
        OnPropertyChanged(nameof(RobloxLinkText));
    }

    private async Task LoadLocalPlaytimeAsync(CloudAccountRecord account)
    {
        if (App.PlaytimeDatabase == null) return;
        var db = App.PlaytimeDatabase;
        var candidates = await db.GetCloudSyncCandidatesAsync();
        LocalPendingSeconds = candidates
            .Where(item => item.Environment == account.Environment && item.AccountId == account.AccountId)
            .Sum(item => Math.Max(0, item.EndedAt - item.StartedAt - item.ExportedSeconds));
        OutboxStats = await db.GetCloudOutboxStatsAsync(account.Environment, account.AccountId);

        CloudTotals.Clear();
        foreach (var total in await db.GetCloudTotalsAsync(account.Environment, account.AccountId))
            CloudTotals.Add(new CloudTotalViewModel(
                total.UniverseId,
                total.TotalSeconds,
                FormatDuration(total.TotalSeconds),
                total.ObservedSeconds,
                total.CreditedSeconds,
                total.EligibleSeconds,
                total.TrustState,
                total.LeaderboardEligible));

        if (AccountManager.Shared.ActiveAccount is { } activeRobloxAccount)
        {
            var localTotals = await db.GetTotalsPerUniverseAsync(activeRobloxAccount.UserId);
            LocalPlaytimeSeconds = localTotals.Sum(item => item.TotalSeconds);
        }
        else
        {
            LocalPlaytimeSeconds = 0;
        }
    }

    private async Task PersistSyncStateAsync(CloudAccountRecord account, string status, string? errorCode)
    {
        if (App.PlaytimeDatabase == null) return;
        var db = App.PlaytimeDatabase;
        var previous = await db.GetCloudSyncStateAsync(account.Environment, account.AccountId);
        if (string.Equals(previous?.Status, status, StringComparison.Ordinal)
            && string.Equals(previous?.LastErrorCode, errorCode, StringComparison.Ordinal))
            return;

        await db.SetCloudSyncStateAsync(new CloudSyncStateRecord(
            account.Environment,
            account.AccountId,
            previous?.LastSuccessfulSyncAt,
            DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            status,
            errorCode));
        SyncState = await db.GetCloudSyncStateAsync(account.Environment, account.AccountId);
    }

    internal void MergeDevices(IReadOnlyList<CloudDeviceResponse> activeDevices)
    {
        var activeIds = activeDevices.Select(device => device.Id).ToHashSet(StringComparer.Ordinal);
        Devices.Clear();
        foreach (var device in activeDevices)
            Devices.Add(new CloudDeviceItem(device, isRevoked: false));
        foreach (var device in _revokedDevices.Where(item => !activeIds.Contains(item.Id)))
            Devices.Add(new CloudDeviceItem(device, isRevoked: true));
        NotifyDevicesChanged();
    }

    internal void MarkDeviceRevoked(CloudDeviceResponse device)
    {
        _revokedDevices.RemoveAll(item => string.Equals(item.Id, device.Id, StringComparison.Ordinal));
        _revokedDevices.Add(device);
        MergeDevices(Devices.Where(item => item.IsActive && item.Id != device.Id).Select(item => item.Device).ToList());
    }

    private void ClearDevices()
    {
        _revokedDevices.Clear();
        Devices.Clear();
        NotifyDevicesChanged();
    }

    private void NotifyDevicesChanged()
    {
        OnPropertyChanged(nameof(LinkedDevicesText));
        OnPropertyChanged(nameof(HasDevices));
        OnPropertyChanged(nameof(HasNoDevices));
    }

    private async Task SyncNowAsync()
    {
        if (_services == null || SelectedAccount == null) return;
        await RunBusyAsync(async () =>
        {
            await _services.PlaytimeEvents.EvaluateAsync();
            var result = await _services.SyncEngine.SyncNowAsync(SelectedAccount);
            if (result.Busy)
                Status = "Synchronization is already running.";
            else
                await LoadSelectedAccountAsync(SelectedAccount);
        });
    }

    private async Task LogoutAsync()
    {
        if (_services == null || SelectedAccount == null) return;
        await RunBusyAsync(async () =>
        {
            await _services.Auth(SelectedEnvironment).LogoutAsync(SelectedAccount);
            Status = Strings.Menu_Integrations_Cloud_NotSignedIn;
            ClearDevices();
        });
    }

    private async Task RevokeDeviceAsync(CloudDeviceItem? device)
    {
        if (_services == null || SelectedAccount == null || device == null || !device.CanRevoke) return;
        var owner = Froststrap.UI.Elements.Settings.MainWindow.Instance;
        if (owner == null) return;

        var account = SelectedAccount;
        var auth = _services.Auth(SelectedEnvironment);
        CloudAccountStatus? failedStatus = null;
        var dialog = new Froststrap.UI.Elements.Dialogs.RevokeDeviceDialog(
            device.Device,
            async ct =>
            {
                try
                {
                    await auth.RevokeDeviceAsync(account, device.Id, ct);
                }
                catch (Exception ex)
                {
                    if (CloudAccountStatuses.TryGetPersistedStatusForException(ex, out string persistedStatus))
                    {
                        await PersistSyncStateAsync(account, persistedStatus, CloudAccountStatuses.ErrorCodeForException(ex));
                        failedStatus = CloudAccountStatuses.FromException(ex);
                    }
                    throw;
                }
            });

        bool confirmed = await dialog.ShowDialog<bool>(owner);
        if (confirmed)
        {
            MarkDeviceRevoked(device.Device);
            await LoadSelectedAccountAsync(account);
        }
        else if (failedStatus is CloudAccountStatus status)
        {
            AccountStatus = status;
            Status = CloudAccountPresentation.Title(status);
            if (status is CloudAccountStatus.Suspended or CloudAccountStatus.DeletionPending)
                MergeDevices([]);
        }
    }

    private async Task RunBusyAsync(Func<Task> action, bool refresh = false)
    {
        ErrorMessage = null;
        IsBusy = true;
        if (refresh) IsRefreshing = true;
        NotifyCommands();
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            ErrorMessage = CloudErrorMessages.Describe(ex);
            App.Logger.Error(ex, "Cloud settings action failed");
        }
        finally
        {
            if (refresh) IsRefreshing = false;
            IsBusy = false;
            NotifyCommands();
        }
    }

    private void SetActiveAccountSetting(CloudAccountRecord? account)
    {
        string environment = CloudAuthService.EnvironmentName(SelectedEnvironment);
        if (account == null)
            App.Settings.Prop.CloudActiveAccountIds.Remove(environment);
        else
            App.Settings.Prop.CloudActiveAccountIds[environment] = account.AccountId;
    }

    private void SetSelectedAccount(CloudAccountRecord? account)
    {
        bool changed = !Equals(_selectedAccount, account);
        if (changed)
        {
            _revokedDevices.Clear();
            ResetRobloxLink();
        }
        _selectedAccount = account;
        SetActiveAccountSetting(account);
        App.Settings.SaveSetting(nameof(App.Settings.Prop.CloudActiveAccountIds));
        _services?.SetActiveAccount(account);
        OnPropertyChanged(nameof(SelectedAccount));
        OnPropertyChanged(nameof(AccountIdText));
        OnPropertyChanged(nameof(RobloxUserIdText));
        OnPropertyChanged(nameof(DeviceText));
        OnPropertyChanged(nameof(MaskedAccountId));
        OnPropertyChanged(nameof(HasSelectedAccount));
        OnPropertyChanged(nameof(IsNotLinked));
        OnPropertyChanged(nameof(CanLinkDevice));
        NotifyCommands();
    }

    private void NotifyCommands()
    {
        RegisterOrLinkCommand.NotifyCanExecuteChanged();
        CreateLinkCodeCommand.NotifyCanExecuteChanged();
        RefreshCommand.NotifyCanExecuteChanged();
        SyncNowCommand.NotifyCanExecuteChanged();
        LogoutCommand.NotifyCanExecuteChanged();
        RevokeDeviceCommand.NotifyCanExecuteChanged();
        LinkRobloxCommand.NotifyCanExecuteChanged();
        UnlinkRobloxCommand.NotifyCanExecuteChanged();
    }

    private static bool IsCloudAvailabilityError(Exception exception)
        => exception is HttpRequestException or TaskCanceledException or TimeoutException or IOException or JsonException
            || exception is CloudApiException { StatusCode: HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests }
            || exception is CloudApiException { StatusCode: HttpStatusCode statusCode } && (int)statusCode >= 500;

    private static string GetPlatformName()
        => OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux";

    private static string FormatDuration(long seconds)
    {
        TimeSpan duration = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return duration.TotalDays >= 1
            ? $"{(long)duration.TotalDays}d {duration.Hours}h"
            : $"{(long)duration.TotalHours}h {duration.Minutes}m";
    }
}
