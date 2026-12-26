// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.Collections.ObjectModel;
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

    public static IBrush MessageForeground(CloudAccountStatus status)
        => status == CloudAccountStatus.Active
            ? StatusForeground(status)
            : status == CloudAccountStatus.Unavailable
                ? Resource("TextFillColorSecondaryBrush", Color.Parse("#8A8A8A"))
                : StatusForeground(status);

    public static LucideIconNames StatusIcon(CloudAccountStatus status)
        => status switch
        {
            CloudAccountStatus.Active => LucideIconNames.CircleCheck,
            CloudAccountStatus.Suspended => LucideIconNames.TriangleAlert,
            CloudAccountStatus.DeletionPending => LucideIconNames.TriangleAlert,
            CloudAccountStatus.SessionExpired => LucideIconNames.CircleAlert,
            CloudAccountStatus.Unavailable => LucideIconNames.WifiOff,
            _ => LucideIconNames.CloudOff
        };

    private static IBrush Resource(string key, Color fallback)
        => Application.Current?.TryGetResource(key, null, out object? resource) == true && resource is IBrush brush
            ? brush
            : new SolidColorBrush(fallback);
}

internal sealed class CloudSettingsViewModel : NotifyPropertyChangedViewModel
{
    public const string DiscordInviteUrl = "https://discord.gg/KdR9vpRcUN";

    private readonly CloudEnvironment[] _environments = [CloudEnvironment.Production];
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

    // Roblox OAuth flow state.
    private string? _oauthState;
    private bool _isLinkingRoblox;
    private string? _linkedRobloxUsername;
    private bool _isOAuthCompleted;
    private string? _oauthErrorCode;
    private bool _hasOAuthError;

    public bool IsRobloxOAuthUnlinked
        => _oauthState == null && _linkedRobloxUsername == null && !_isLinkingRoblox && !_isOAuthCompleted;

    public bool IsRobloxOAuthLinking
        => _isLinkingRoblox && _oauthState != null;

    public bool IsRobloxOAuthLinked
        => _linkedRobloxUsername != null && _isOAuthCompleted;

    public IReadOnlyList<CloudEnvironment> AvailableEnvironments => _environments;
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
            OnPropertyChanged(nameof(AccountStatusIcon));
            OnPropertyChanged(nameof(CanLinkDevice));
        }
    }

    public string AccountStatusText => CloudAccountPresentation.Title(AccountStatus);
    public string AccountStatusMessage => !EnableSync && AccountStatus == CloudAccountStatus.Active
        ? Strings.Menu_Integrations_Cloud_Message_SyncDisabled
        : CloudAccountPresentation.Message(AccountStatus);
    public IBrush AccountStatusForeground => CloudUiBrushes.StatusForeground(AccountStatus);
    public IBrush AccountStatusBackground => CloudUiBrushes.StatusBackground(AccountStatus);
    public IBrush AccountStatusMessageForeground => CloudUiBrushes.MessageForeground(AccountStatus);
    public LucideIconNames AccountStatusIcon => CloudUiBrushes.StatusIcon(AccountStatus);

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

    // OAuth command - starts the Roblox OAuth linking flow.
    public IAsyncRelayCommand StartRobloxOAuthCommand { get; }
    // OAuth completion polling command - polls until completion or cancellation.
    public IAsyncRelayCommand PollRobloxOAuthCommand { get; }
    // OAuth status command - retrieves verified linked identity.
    public IAsyncRelayCommand GetRobloxOAuthStatusCommand { get; }
    // Unlink Roblox command.
    public IAsyncRelayCommand UnlinkRobloxCommand { get; }
    // Cancel OAuth command.
    public IRelayCommand CancelOAuthCommand { get; }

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
        _enableSync = App.Settings.Prop.CloudSyncEnabled;

        // OAuth commands
        StartRobloxOAuthCommand = new AsyncRelayCommand(StartRobloxOAuthAsync, () => !IsBusy && SelectedAccount != null && _oauthState == null);
        PollRobloxOAuthCommand = new AsyncRelayCommand(PollRobloxOAuthAsync, () => !IsBusy && !string.IsNullOrEmpty(_oauthState));
        GetRobloxOAuthStatusCommand = new AsyncRelayCommand(GetRobloxOAuthStatusAsync, () => !IsBusy && !string.IsNullOrEmpty(_oauthState));
        UnlinkRobloxCommand = new AsyncRelayCommand(UnlinkRobloxAsync, () => !IsBusy && _linkedRobloxUsername != null);
        CancelOAuthCommand = new RelayCommand(CancelOAuth, () => !IsBusy);

        _ = RefreshAsync();
    }

    private async Task StartRobloxOAuthAsync()
    {
        if (_services == null) return;
        await RunBusyAsync(async () =>
        {
            try
            {
                var oauthState = await _services.Auth(SelectedEnvironment).StartRobloxOAuthAsync();
                _oauthState = oauthState.State;
                _isLinkingRoblox = true;
                _isOAuthCompleted = false;
                OnPropertyChanged(nameof(IsLinkingRoblox));
                OnPropertyChanged(nameof(HasOAuthError));

                // Open the handoff URL in the system browser.
                var handoffUrl = oauthState.HandoffUrl;
                await Launcher.LaunchUriAsync(new Uri(handoffUrl));
            }
            catch (Exception ex) when (ex is not CloudApiException)
            {
                ErrorMessage = CloudErrorMessages.Describe(ex);
                App.Logger.Error(ex, "Roblox OAuth start failed");
            }
        });
    }

    private async Task PollRobloxOAuthAsync()
    {
        if (string.IsNullOrEmpty(_oauthState) || _services == null) return;
        await RunBusyAsync(async () =>
        {
            try
            {
                var completion = await _services.Auth(SelectedEnvironment).PollRobloxOAuthCompletionAsync(_oauthState, CancellationToken.None);
                if (completion is null)
                {
                    ErrorMessage = "Roblox OAuth completion could not be determined.";
                    return;
                }

                if (completion.ErrorCode is not null)
                {
                    // Terminal error.
                    _oauthErrorCode = completion.ErrorCode;
                    _hasOAuthError = true;
                    _isLinkingRoblox = false;
                    OnPropertyChanged(nameof(IsLinkingRoblox));
                    OnPropertyChanged(nameof(HasOAuthError));
                    ErrorMessage = completion.ErrorCode switch
                    {
                        "state_expired" => Strings.Menu_Integrations_Cloud_OAuthStateExpired,
                        "forbidden" => Strings.Menu_Integrations_Cloud_OAuthForbidden,
                        "invalid_state" => Strings.Menu_Integrations_Cloud_OAuthInvalidState,
                        "rate_limited" => Strings.Menu_Integrations_Cloud_OAuthRateLimited,
                        _ => ErrorMessage ?? "Roblox OAuth failed.",
                    };
                    return;
                }

                if (completion.Status == "linked" && completion.Identity is not null)
                {
                    // Successfully linked - retrieve verified status.
                    _linkedRobloxUsername = completion.Identity;
                    _isLinkingRoblox = false;
                    _isOAuthCompleted = true;
                    _oauthState = null;
                    OnPropertyChanged(nameof(IsLinkingRoblox));
                    OnPropertyChanged(nameof(HasOAuthError));
                    OnPropertyChanged(nameof(LinkedRobloxUsername));
                    OnPropertyChanged(nameof(IsOAuthCompleted));

                    // Refresh the linked status via the status endpoint.
                    await GetRobloxOAuthStatusAsync();
                    return;
                }

                // Non-terminal status - keep polling or show error.
                ErrorMessage = "Roblox OAuth returned an unexpected status.";
            }
            catch (Exception ex) when (ex is not CloudApiException)
            {
                ErrorMessage = CloudErrorMessages.Describe(ex);
                App.Logger.Error(ex, "Roblox OAuth poll failed");
            }
        });
    }

    private async Task GetRobloxOAuthStatusAsync()
    {
        if (string.IsNullOrEmpty(_oauthState) || _services == null) return;
        await RunBusyAsync(async () =>
        {
            try
            {
                var status = await _services.Auth(SelectedEnvironment).GetRobloxOAuthStatusAsync(_oauthState);
                _linkedRobloxUsername = status.Username;
                _isOAuthCompleted = true;
                OnPropertyChanged(nameof(LinkedRobloxUsername));
                OnPropertyChanged(nameof(IsOAuthCompleted));
                ErrorMessage = null;
            }
            catch (Exception ex) when (ex is not CloudApiException)
            {
                ErrorMessage = CloudErrorMessages.Describe(ex);
                App.Logger.Error(ex, "Roblox OAuth status fetch failed");
            }
        });
    }

    private async Task UnlinkRobloxAsync()
    {
        if (_services == null || _linkedRobloxUsername == null) return;
        var result = await App.UIHelper.ShowConfirmation(
            $"Are you sure you want to unlink Roblox account \"{_linkedRobloxUsername}\"?",
            "Unlink Roblox");
        if (!result) return;

        if (_services == null) return;
        try
        {
            await _services.Auth(SelectedEnvironment).RevokeRobloxLinkAsync(_oauthState!);
            _linkedRobloxUsername = null;
            _isOAuthCompleted = false;
            _oauthState = null;
            OnPropertyChanged(nameof(LinkedRobloxUsername));
            OnPropertyChanged(nameof(IsOAuthCompleted));
            OnPropertyChanged(nameof(CanLinkDevice));
            ErrorMessage = null;
        }
        catch (Exception ex) when (ex is not CloudApiException)
        {
            ErrorMessage = CloudErrorMessages.Describe(ex);
            App.Logger.Error(ex, "Roblox unlink failed");
        }
    }

    private void CancelOAuth()
    {
        _oauthState = null;
        _isLinkingRoblox = false;
        _isOAuthCompleted = false;
        _linkedRobloxUsername = null;
        _oauthErrorCode = null;
        _hasOAuthError = false;
        OnPropertyChanged(nameof(IsLinkingRoblox));
        OnPropertyChanged(nameof(HasOAuthError));
        OnPropertyChanged(nameof(LinkedRobloxUsername));
        OnPropertyChanged(nameof(IsOAuthCompleted));
        OnPropertyChanged(nameof(CanLinkDevice));
        ErrorMessage = null;
    }
}