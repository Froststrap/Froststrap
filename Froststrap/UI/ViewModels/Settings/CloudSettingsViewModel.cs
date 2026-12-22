// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using Froststrap.Integrations.Cloud;
using Froststrap.Integrations.AccountManager;
using Froststrap.Services;
using Froststrap.Localisation;

namespace Froststrap.UI.ViewModels.Settings;

internal sealed record CloudTotalViewModel(long UniverseId, long TotalSeconds, string DisplayTime);

internal sealed class CloudSettingsViewModel : NotifyPropertyChangedViewModel
{
    private readonly CloudEnvironment[] _environments = [CloudEnvironment.Production];
    private CloudServices? _services;
    private CloudEnvironment _selectedEnvironment;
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

    public IReadOnlyList<CloudEnvironment> AvailableEnvironments => _environments;
    public ObservableCollection<CloudAccountRecord> Accounts { get; } = [];
    public ObservableCollection<CloudDeviceResponse> Devices { get; } = [];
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
            App.Settings.Save();
            _ = RefreshAsync();
        }
    }

    public CloudAccountRecord? SelectedAccount
    {
        get => _selectedAccount;
        set
        {
            if (!SetProperty(ref _selectedAccount, value)) return;
            SetActiveAccountSetting(value);
            App.Settings.Save();
            _services?.SetActiveAccount(value);
            OnPropertyChanged(nameof(AccountIdText));
            OnPropertyChanged(nameof(RobloxUserIdText));
            OnPropertyChanged(nameof(DeviceText));
            _ = RefreshSelectedAccountAsync();
        }
    }

    public string DeviceName { get => _deviceName; set => SetProperty(ref _deviceName, value); }
    public string RobloxUserId { get => _robloxUserId; set => SetProperty(ref _robloxUserId, value); }
    public string LinkCode { get => _linkCode; set => SetProperty(ref _linkCode, value); }
    public string GeneratedLinkCode { get => _generatedLinkCode; private set => SetProperty(ref _generatedLinkCode, value); }
    public string? LinkCodeExpiration { get => _linkCodeExpiration; private set => SetProperty(ref _linkCodeExpiration, value); }
    public string? ErrorMessage { get => _errorMessage; private set => SetProperty(ref _errorMessage, value); }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public bool EnableSync { get => _enableSync; set => SetProperty(ref _enableSync, value); }
    public bool IsBusy { get => _isBusy; private set => SetProperty(ref _isBusy, value); }
    public bool IsRefreshing { get => _isRefreshing; private set => SetProperty(ref _isRefreshing, value); }
    public long LocalPlaytimeSeconds { get => _localPlaytimeSeconds; private set { if (SetProperty(ref _localPlaytimeSeconds, value)) OnPropertyChanged(nameof(LocalPlaytimeText)); } }
    public long LocalPendingSeconds { get => _localPendingSeconds; private set { if (SetProperty(ref _localPendingSeconds, value)) OnPropertyChanged(nameof(LocalPendingText)); } }
    public CloudOutboxStats OutboxStats { get => _outboxStats; private set { if (SetProperty(ref _outboxStats, value)) OnPropertyChanged(nameof(OutboxPendingText)); } }
    public CloudSyncStateRecord? SyncState { get => _syncState; private set { if (SetProperty(ref _syncState, value)) OnPropertyChanged(nameof(LastSyncText)); } }

    public string AccountIdText => SelectedAccount?.AccountId ?? Strings.Menu_Integrations_Cloud_NotSignedIn;
    public string RobloxUserIdText => SelectedAccount?.RobloxUserId ?? "—";
    public string DeviceText => SelectedAccount == null ? "—" : $"{SelectedAccount.DeviceName} ({SelectedAccount.Platform})";
    public string LocalPlaytimeText => FormatDuration(LocalPlaytimeSeconds);
    public string LocalPendingText => FormatDuration(LocalPendingSeconds);
    public string OutboxPendingText => $"{OutboxStats.EventCount} events / {FormatDuration(OutboxStats.Seconds)} ({OutboxStats.BlockedEventCount} blocked)";
    public string LastSyncText => SyncState?.LastSuccessfulSyncAt is long timestamp
        ? DateTimeOffset.FromUnixTimeSeconds(timestamp).ToLocalTime().ToString("g", CultureInfo.CurrentCulture)
        : "—";

    public IAsyncRelayCommand RegisterOrLinkCommand { get; }
    public IAsyncRelayCommand CreateLinkCodeCommand { get; }
    public IAsyncRelayCommand RefreshCommand { get; }
    public IAsyncRelayCommand SyncNowCommand { get; }
    public IAsyncRelayCommand LogoutCommand { get; }
    public IAsyncRelayCommand<CloudDeviceResponse> RevokeDeviceCommand { get; }

    public CloudSettingsViewModel()
    {
        _services = App.CloudServices;
        _selectedEnvironment = CloudEnvironment.Production;
        if (App.Settings.Prop.CloudApiEnvironment != CloudEnvironment.Production)
        {
            App.Settings.Prop.CloudApiEnvironment = CloudEnvironment.Production;
            App.Settings.Save();
        }
        _deviceName = Environment.MachineName.Length > 64 ? Environment.MachineName[..64] : Environment.MachineName;
        _robloxUserId = AccountManager.Shared.ActiveAccount?.UserId.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        _enableSync = App.Settings.Prop.EnablePlaytimeTracking;

        RegisterOrLinkCommand = new AsyncRelayCommand(RegisterOrLinkAsync, () => !IsBusy);
        CreateLinkCodeCommand = new AsyncRelayCommand(CreateLinkCodeAsync, () => !IsBusy && SelectedAccount != null);
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => !IsBusy);
        SyncNowCommand = new AsyncRelayCommand(SyncNowAsync, () => !IsBusy && SelectedAccount != null);
        LogoutCommand = new AsyncRelayCommand(LogoutAsync, () => !IsBusy && SelectedAccount != null);
        RevokeDeviceCommand = new AsyncRelayCommand<CloudDeviceResponse>(RevokeDeviceAsync, _ => !IsBusy && SelectedAccount != null);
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
            App.Settings.Save();
            _services.SetActiveAccount(account);
            await _services.PlaytimeEvents.EvaluateAsync();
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
                Devices.Clear();
                CloudTotals.Clear();
                Status = Strings.Menu_Integrations_Cloud_NotSignedIn;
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
        SyncState = await App.PlaytimeDatabase.GetCloudSyncStateAsync(account.Environment, account.AccountId);
        var tokens = await _services.Auth(SelectedEnvironment).GetTokensAsync(account);
        if (tokens == null)
        {
            Status = SyncState?.Status == "reauth-required"
                ? Strings.Menu_Integrations_Cloud_ReauthRequired
                : Strings.Menu_Integrations_Cloud_NotSignedIn;
            Devices.Clear();
        }
        else
        {
            var devices = await _services.Auth(SelectedEnvironment).GetDevicesAsync(account);
            Devices.Clear();
            foreach (var device in devices.Value!.Devices)
                Devices.Add(device);
            await _services.SyncEngine.RefreshTotalsAsync(account);
            SyncState = await App.PlaytimeDatabase.GetCloudSyncStateAsync(account.Environment, account.AccountId);
            Status = SyncState?.Status ?? "Connected";
        }
        var candidates = await App.PlaytimeDatabase.GetCloudSyncCandidatesAsync();
        LocalPendingSeconds = candidates
            .Where(item => item.Environment == account.Environment && item.AccountId == account.AccountId)
            .Sum(item => Math.Max(0, item.EndedAt - item.StartedAt - item.ExportedSeconds));
        OutboxStats = await App.PlaytimeDatabase.GetCloudOutboxStatsAsync(account.Environment, account.AccountId);

        CloudTotals.Clear();
        foreach (var total in await App.PlaytimeDatabase.GetCloudTotalsAsync(account.Environment, account.AccountId))
            CloudTotals.Add(new CloudTotalViewModel(total.UniverseId, total.TotalSeconds, FormatDuration(total.TotalSeconds)));

        if (AccountManager.Shared.ActiveAccount is { } activeRobloxAccount)
        {
            var localTotals = await App.PlaytimeDatabase.GetTotalsPerUniverseAsync(activeRobloxAccount.UserId);
            LocalPlaytimeSeconds = localTotals.Sum(item => item.TotalSeconds);
        }
        else
        {
            LocalPlaytimeSeconds = 0;
        }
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
            Devices.Clear();
        });
    }

    private async Task RevokeDeviceAsync(CloudDeviceResponse? device)
    {
        if (_services == null || SelectedAccount == null || device == null) return;
        string message = string.Format(CultureInfo.CurrentCulture, Strings.Menu_Integrations_Cloud_RevokeConfirm, device.Name);
        var confirm = await Frontend.ShowMessageBox(message, MessageBoxImage.Warning, MessageBoxButton.YesNo);
        if (confirm != MessageBoxResult.Yes) return;

        await RunBusyAsync(async () =>
        {
            await _services.Auth(SelectedEnvironment).RevokeDeviceAsync(SelectedAccount, device.Id);
            await LoadSelectedAccountAsync(SelectedAccount);
        });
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
            ErrorMessage = ex is CloudApiException api
                ? $"{api.ErrorCode}: {api.Message}"
                : ex.Message;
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
        _selectedAccount = account;
        SetActiveAccountSetting(account);
        App.Settings.Save();
        _services?.SetActiveAccount(account);
        OnPropertyChanged(nameof(SelectedAccount));
        OnPropertyChanged(nameof(AccountIdText));
        OnPropertyChanged(nameof(RobloxUserIdText));
        OnPropertyChanged(nameof(DeviceText));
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
    }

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
