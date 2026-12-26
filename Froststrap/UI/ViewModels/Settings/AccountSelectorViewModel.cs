// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using FluentAvalonia.UI.Controls;
using Froststrap.Enums;
using Froststrap.Integrations;
using Froststrap.Integrations.AccountManager;
using Froststrap.UI.Elements.Dialogs;
using Froststrap.UI.Elements.Settings;
using LucideAvalonia.Enum;
using System.Collections.ObjectModel;

namespace Froststrap.UI.ViewModels.Settings
{
    internal sealed partial class AccountSelectorViewModel : NotifyPropertyChangedViewModel, IDisposable
    {
        private readonly AccountManager _accountManager = null!;
        private readonly Dictionary<long, string?> _accountAvatarUrls = [];

        private DispatcherTimer? _presenceTimer;
        private UserPresence? _currentPresence;
        private const int PRESENCE_REFRESH_INTERVAL_MS = 20000;

        private AccountManagerAccount? _currentAccount;
        public AccountManagerAccount? CurrentAccount
        {
            get => _currentAccount;
            set
            {
                if (SetProperty(ref _currentAccount, value))
                    OnPropertyChanged(nameof(CurrentAccountName));
            }
        }

        public string? CurrentAccountName => CurrentAccount?.DisplayName;

        private string? _currentAccountAvatarUrl;
        public string? CurrentAccountAvatarUrl
        {
            get => _currentAccountAvatarUrl;
            set => SetProperty(ref _currentAccountAvatarUrl, value);
        }

        private ObservableCollection<AccountRowViewModel> _accounts = [];
        public ObservableCollection<AccountRowViewModel> Accounts
        {
            get => _accounts;
            set => SetProperty(ref _accounts, value);
        }

        private bool _isFlyoutOpen;
        public bool IsFlyoutOpen
        {
            get => _isFlyoutOpen;
            set
            {
                if (!SetProperty(ref _isFlyoutOpen, value))
                    return;

                if (value)
                {
                    _ = RefreshAllPresencesAsync();
                    _ = LoadAvatarsAsync();
                }

                UpdateQuickSignIn();
            }
        }

        private bool _largeLayout;
        public bool LargeLayout
        {
            get => _largeLayout;
            set => SetProperty(ref _largeLayout, value);
        }

        // Section expansion states
        private bool _isSwitchExpanded = true;
        public bool IsSwitchExpanded
        {
            get => _isSwitchExpanded;
            set => SetProperty(ref _isSwitchExpanded, value);
        }

        private bool _isAddExpanded;
        public bool IsAddExpanded
        {
            get => _isAddExpanded;
            set
            {
                if (SetProperty(ref _isAddExpanded, value))
                    UpdateQuickSignIn();
            }
        }

        private bool _isMoreExpanded;
        public bool IsMoreExpanded
        {
            get => _isMoreExpanded;
            set => SetProperty(ref _isMoreExpanded, value);
        }

        // Add account flow
#pragma warning disable CA1515 // Nested types in sealed internal class are already effectively internal
        public enum AddMethod
        {
            QuickSignIn,
            Browser,
            ManualCookie,
            LocalCookie
        }

        private AddMethodItem? _selectedAddMethod;
        public AddMethodItem? SelectedAddMethod
        {
            get => _selectedAddMethod;
            set
            {
                if (SetProperty(ref _selectedAddMethod, value))
                {
                    OnPropertyChanged(nameof(IsQuickSignInSelected));
                    OnPropertyChanged(nameof(IsBrowserSelected));
                    OnPropertyChanged(nameof(IsManualCookieSelected));
                    OnPropertyChanged(nameof(IsLocalCookieSelected));
                    ResetAddFlow();
                    UpdateQuickSignIn();
                }
            }
        }

        public sealed class AddMethodItem
        {
            public AddMethod Method { get; }
            public string Label { get; }

            public AddMethodItem(AddMethod method, string label)
            {
                Method = method;
                Label = label;
            }
        }
#pragma warning restore CA1515

        public List<AddMethodItem> AddMethods { get; } = new()
        {
            new AddMethodItem(AddMethod.QuickSignIn, Strings.Menu_AccountSelector_QuickSignIn),
            new AddMethodItem(AddMethod.Browser, Strings.Menu_AccountSelector_Browser),
            new AddMethodItem(AddMethod.ManualCookie, Strings.Menu_AccountSelector_ManualCookie),
            new AddMethodItem(AddMethod.LocalCookie, Strings.Menu_AccountSelector_Login_LocalCookie)
        };

        // Computed properties for visibility bindings (replacing converters)
        public bool IsQuickSignInSelected => SelectedAddMethod?.Method == AddMethod.QuickSignIn;
        public bool IsBrowserSelected => SelectedAddMethod?.Method == AddMethod.Browser;
        public bool IsManualCookieSelected => SelectedAddMethod?.Method == AddMethod.ManualCookie;
        public bool IsLocalCookieSelected => SelectedAddMethod?.Method == AddMethod.LocalCookie;
        public bool HasQuickSignCode => !string.IsNullOrEmpty(QuickSignCode);
        public bool NoQuickSignCode => string.IsNullOrEmpty(QuickSignCode);
        public bool HasManualCookieValidationResult => !string.IsNullOrEmpty(ManualCookieValidationResult);
        public bool IsValidationSuccess => ManualCookieValidationResult == "success";
        public bool HasManualCookiePreview => ManualCookiePreviewAccount != null;
        public bool HasLocalCookieStatus => !string.IsNullOrEmpty(LocalCookieStatus);
        public bool IsAccountActive(long userId) => CurrentAccount?.UserId == userId;

        // Active account border styling
        public static double ActiveBorderThickness => 3;
        public static IBrush ActiveBorderBrush => Application.Current!.FindResource("SystemAccentColor") as IBrush ?? Brushes.DodgerBlue;

        // Validation result styling
        public IBrush ValidationResultBackground => IsValidationSuccess
            ? Application.Current!.FindResource("SystemFillColorSuccessBackgroundBrush") as IBrush ?? Brushes.Green
            : Application.Current!.FindResource("SystemFillColorAttentionBackgroundBrush") as IBrush ?? Brushes.Orange;

        public IBrush ValidationResultBorderBrush => IsValidationSuccess
            ? Application.Current!.FindResource("SystemFillColorSuccessBrush") as IBrush ?? Brushes.Green
            : Application.Current!.FindResource("SystemFillColorAttentionBrush") as IBrush ?? Brushes.Orange;

        public LucideIconNames ValidationResultIcon => IsValidationSuccess ? LucideIconNames.CircleCheck : LucideIconNames.CircleX;

        public IBrush ValidationResultIconForeground => IsValidationSuccess
            ? Application.Current!.FindResource("SystemFillColorSuccessBrush") as IBrush ?? Brushes.Green
            : Application.Current!.FindResource("SystemFillColorAttentionBrush") as IBrush ?? Brushes.Orange;

        public string ValidationResultText => IsValidationSuccess ? "Account validated successfully" : ManualCookieValidationResult ?? string.Empty;

        private bool _isAddingAccount;
        public bool IsAddingAccount
        {
            get => _isAddingAccount;
            set => SetProperty(ref _isAddingAccount, value);
        }

        // Quick Sign-In state
        private string? _quickSignCode;
        public string? QuickSignCode
        {
            get => _quickSignCode;
            private set
            {
                if (SetProperty(ref _quickSignCode, value))
                {
                    OnPropertyChanged(nameof(HasQuickSignCode));
                    OnPropertyChanged(nameof(NoQuickSignCode));
                }
            }
        }

        private string _quickSignStatus = Strings.Menu_QuickSignIn_Waiting;
        public string QuickSignStatus
        {
            get => _quickSignStatus;
            private set => SetProperty(ref _quickSignStatus, value);
        }

#pragma warning disable CA1508, CA2213 // _quickSignCts is null-checked; RunQuickSignInAsync owns and disposes it
        private CancellationTokenSource? _quickSignCts;
#pragma warning restore CA1508, CA2213

        // Browser state
        private string _browserStatus = string.Empty;
        public string BrowserStatus
        {
            get => _browserStatus;
            private set => SetProperty(ref _browserStatus, value);
        }

        // Manual Cookie state
        private string _manualCookieInput = string.Empty;
        public string ManualCookieInput
        {
            get => _manualCookieInput;
            set => SetProperty(ref _manualCookieInput, value);
        }

        private bool _isValidatingManualCookie;
        public bool IsValidatingManualCookie
        {
            get => _isValidatingManualCookie;
            private set => SetProperty(ref _isValidatingManualCookie, value);
        }

        private string? _manualCookieValidationResult;
        public string? ManualCookieValidationResult
        {
            get => _manualCookieValidationResult;
            private set => SetProperty(ref _manualCookieValidationResult, value);
        }

        private AccountManagerAccount? _manualCookiePreviewAccount;
        public AccountManagerAccount? ManualCookiePreviewAccount
        {
            get => _manualCookiePreviewAccount;
            private set
            {
                if (SetProperty(ref _manualCookiePreviewAccount, value))
                {
                    OnPropertyChanged(nameof(ManualCookiePreviewAvatarUrl));
                    OnPropertyChanged(nameof(ManualCookiePreviewName));
                    OnPropertyChanged(nameof(ManualCookiePreviewUsername));
                }
            }
        }

        public string? ManualCookiePreviewName => ManualCookiePreviewAccount?.DisplayName;
        public string? ManualCookiePreviewUsername => ManualCookiePreviewAccount?.Username;

        public string? ManualCookiePreviewAvatarUrl => ManualCookiePreviewAccount != null
            ? $"https://thumbnails.roblox.com/v1/users/avatar-headshot?userIds={ManualCookiePreviewAccount.UserId}&size=75x75&format=Png&isCircular=true"
            : null;

        private bool _showManualCookiePassword;
        public bool ShowManualCookiePassword
        {
            get => _showManualCookiePassword;
            set
            {
                if (SetProperty(ref _showManualCookiePassword, value))
                {
                    OnPropertyChanged(nameof(ManualCookiePasswordChar));
                    OnPropertyChanged(nameof(ManualCookieVisibilityIcon));
                }
            }
        }

        public char ManualCookiePasswordChar => ShowManualCookiePassword ? '\0' : '\u25CF';
        public LucideIconNames ManualCookieVisibilityIcon => ShowManualCookiePassword ? LucideIconNames.EyeOff : LucideIconNames.Eye;

        // Local Cookie state
        private string _localCookieStatus = string.Empty;
        public string LocalCookieStatus
        {
            get => _localCookieStatus;
            private set => SetProperty(ref _localCookieStatus, value);
        }

        private bool _isLoadingLocalCookie;
        public bool IsLoadingLocalCookie
        {
            get => _isLoadingLocalCookie;
            private set => SetProperty(ref _isLoadingLocalCookie, value);
        }

        // Presence for current account
        private UserPresence? CurrentPresence
        {
            get => _currentPresence;
            set
            {
                if (SetProperty(ref _currentPresence, value))
                {
                    OnPropertyChanged(nameof(PresenceTooltip));
                    UpdatePresenceBrush();
                }
            }
        }

        private IBrush _presenceBrush = Brushes.Gray;
        public IBrush PresenceBrush
        {
            get => _presenceBrush;
            private set => SetProperty(ref _presenceBrush, value);
        }

        private void UpdatePresenceBrush()
        {
            if (CurrentPresence == null)
            {
                PresenceBrush = Brushes.Gray;
                return;
            }

            PresenceBrush = CurrentPresence.UserPresenceType switch
            {
                UserPresenceType.Offline => Brushes.Gray,
                UserPresenceType.Online => Brushes.DodgerBlue,
                UserPresenceType.InGame => Brushes.LimeGreen,
                UserPresenceType.InStudio => Brushes.Orange,
                _ => Brushes.Gray
            };
        }

        public string PresenceTooltip
        {
            get
            {
                if (CurrentPresence == null) return Strings.Menu_AccountSelector_Presence_Offline;
                return CurrentPresence.UserPresenceType switch
                {
                    UserPresenceType.Offline => Strings.Menu_AccountSelector_Presence_Offline,
                    UserPresenceType.Online => Strings.Menu_AccountSelector_Presence_Online,
                    UserPresenceType.InGame => Strings.Menu_AccountSelector_Presence_InGame,
                    UserPresenceType.InStudio => Strings.Menu_AccountSelector_Presence_InStudio,
                    _ => Strings.Common_Unknown
                };
            }
        }

        public string CurrentAccountDisplayName => CurrentAccount == null ? Strings.Menu_AccountSelector_NotLoggedIn : $"@{CurrentAccount.Username}";

        public AccountSelectorViewModel()
        {
            if (Design.IsDesignMode)
                return;

            _accountManager = AccountManager.Shared;
            _accountManager.ActiveAccountChanged += OnActiveAccountChanged;

            // Initialize selected add method
            SelectedAddMethod = AddMethods.FirstOrDefault(m => m.Method == AddMethod.QuickSignIn);

            Task.Run(async () =>
            {
                try
                {
                    await InitializeDataAsync();
                }
                catch (Exception ex)
                {
                    App.Logger.Error($"Safe catch: {ex.Message}");
                }
            });
        }

        private async Task InitializeDataAsync()
        {
            try
            {
                await LoadDataAsync();
                await ValidateAndRemoveInvalidAccountsAsync();
                App.Logger.Info("Initialised");
            }
            catch (Exception ex)
            {
                App.Logger.Error($"Exception: {ex.Message}");
            }
        }

        private async Task ValidateAndRemoveInvalidAccountsAsync()
        {
            var invalidAccounts = new List<AccountManagerAccount>();

            foreach (var account in _accountManager.Accounts)
            {
                bool? isValid = await AccountManager.ValidateAccountAsync(account);
                if (isValid == false)
                    invalidAccounts.Add(account);
                else if (isValid == null)
                    App.Logger.Warn($"Could not validate account {account.Username} (network/server issue) – keeping it.");
            }

            foreach (var account in invalidAccounts)
            {
                _accountManager.RemoveAccount(account);
                App.Logger.Info($"Removed expired/invalid account: {account.Username}");

                await Dispatcher.UIThread.InvokeAsync(() =>
                    Frontend.ShowMessageBox(string.Format(CultureInfo.InvariantCulture, Strings.Menu_AccountSelector_AccountRemoved, account.Username)));
            }

            if (invalidAccounts.Count > 0)
            {
                await LoadDataAsync();
            }
        }

        private async Task LoadDataAsync()
        {
            try
            {
                var mgr = _accountManager;
                var accountIds = mgr.Accounts.Select(acc => acc.UserId).ToList();

                if (accountIds.Count > 0)
                {
                    var avatarUrls = await mgr.GetAvatarUrlsBulkAsync(accountIds);
                    foreach (var kvp in avatarUrls)
                    {
                        _accountAvatarUrls[kvp.Key] = kvp.Value;
                    }
                }

                CurrentAccount = mgr.ActiveAccount;
                if (CurrentAccount != null)
                {
                    CurrentAccountAvatarUrl = GetAccountAvatarUrl(CurrentAccount.UserId);
                }
                OnPropertyChanged(nameof(CurrentAccountDisplayName));

                Accounts.Clear();
                foreach (var account in mgr.Accounts)
                {
                    var url = _accountAvatarUrls.TryGetValue(account.UserId, out var u) ? u : null;
                    var row = new AccountRowViewModel(account, url, this);
                    Accounts.Add(row);
                }

                await RefreshAllPresencesAsync();
            }
            catch (Exception ex)
            {
                App.Logger.Error($"Failed to load account data: {ex.Message}");
            }
        }

        private void OnActiveAccountChanged(AccountManagerAccount? account)
        {
            Dispatcher.UIThread.Post(() =>
            {
                CurrentAccount = account;
                CurrentAccountAvatarUrl = account != null ? GetAccountAvatarUrl(account.UserId) : null;
                OnPropertyChanged(nameof(CurrentAccountDisplayName));

                StopPresencePolling();
                if (account != null)
                {
                    StartPresencePolling();
                    _ = RefreshPresenceAsync();
                }
                else
                {
                    CurrentPresence = null;
                }

                // Update row active states
                foreach (var row in Accounts)
                {
                    row.UpdateIsActive();
                }
            });
        }

        private void StartPresencePolling()
        {
            if (_presenceTimer != null) return;

            _presenceTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(PRESENCE_REFRESH_INTERVAL_MS)
            };
            _presenceTimer.Tick += async (s, e) => await RefreshPresenceAsync();
            _presenceTimer.Start();
        }

        private void StopPresencePolling()
        {
            _presenceTimer?.Stop();
            _presenceTimer = null;
        }

        private async Task RefreshPresenceAsync()
        {
            if (CurrentAccount == null) return;

            try
            {
                var presence = await AccountManager.GetUserPresenceAsync(CurrentAccount.UserId);
                if (presence != null)
                {
                    CurrentPresence = presence;
                }
            }
            catch (Exception ex)
            {
                App.Logger.Error($"Failed to refresh presence: {ex.Message}");
            }
        }

        private async Task RefreshAllPresencesAsync()
        {
            var tasks = Accounts.Select(async row =>
            {
                try
                {
                    var presence = await AccountManager.GetUserPresenceAsync(row.UserId);
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        row.UpdatePresence(presence);
                    });
                }
                catch (Exception ex)
                {
                    App.Logger.Error($"Failed to fetch presence for user {row.UserId}: {ex.Message}");
                }
            });
            await Task.WhenAll(tasks);
        }

        private async Task LoadAvatarsAsync()
        {
            var accountIds = Accounts.Select(a => a.UserId).ToList();
            if (accountIds.Count == 0) return;

            try
            {
                var avatarUrls = await _accountManager.GetAvatarUrlsBulkAsync(accountIds);
                foreach (var kvp in avatarUrls)
                {
                    _accountAvatarUrls[kvp.Key] = kvp.Value;
                    var row = Accounts.FirstOrDefault(a => a.UserId == kvp.Key);
                    if (row != null)
                    {
                        row.AvatarUrl = kvp.Value;
                    }
                }

                if (CurrentAccount != null)
                {
                    CurrentAccountAvatarUrl = GetAccountAvatarUrl(CurrentAccount.UserId);
                }
            }
            catch (Exception ex)
            {
                App.Logger.Error($"Failed to load avatars: {ex.Message}");
            }
        }

        [RelayCommand]
        private void ToggleFlyout() => IsFlyoutOpen = !IsFlyoutOpen;

        [RelayCommand]
        private void CloseFlyout() => IsFlyoutOpen = false;

        public void MoveAccount(int fromIndex, int toIndex, bool persist = true)
        {
            if (fromIndex < 0 || fromIndex >= Accounts.Count) return;
            if (toIndex < 0 || toIndex >= Accounts.Count) return;
            if (fromIndex == toIndex) return;

            Accounts.Move(fromIndex, toIndex);

            if (persist)
                SaveAccountOrder();
        }

        public void SaveAccountOrder()
        {
            _accountManager.ReorderAccounts([.. Accounts.Select(a => a.Account)]);
        }

        [RelayCommand]
        private void SwitchAccount(AccountRowViewModel row)
        {
            if (row == null || row.UserId == CurrentAccount?.UserId) return;

            _accountManager.SetActiveAccount(row.UserId);
            CloseFlyout();
        }

        [RelayCommand]
        private async Task RemoveAccountAsync(AccountRowViewModel row)
        {
            if (row == null) return;

            var result = await Frontend.ShowMessageBox(
                string.Format(CultureInfo.InvariantCulture, Strings.Menu_AccountSelector_RemoveConfirm, row.Username),
                MessageBoxImage.Warning,
                MessageBoxButton.YesNo);

            if (result == MessageBoxResult.Yes)
            {
                _accountManager.RemoveAccount(row.Account);
                Accounts.Remove(row);
            }
        }

        [RelayCommand]
        private void ReauthenticateAccount(AccountRowViewModel row)
        {
            if (row == null) return;

            // Expand add section and select appropriate method
            IsAddExpanded = true;
            IsSwitchExpanded = false;

            // Try to match the method based on how the account was added
            // For now, default to Quick Sign-In
            SelectedAddMethod = AddMethods.FirstOrDefault(m => m.Method == AddMethod.QuickSignIn);
        }

        #pragma warning disable CA1822 // RelayCommand methods must be instance methods for source generator
        [RelayCommand]
        private async Task CopyUserIdAsync(AccountRowViewModel row)
        {
            if (row == null) return;

            var topLevel = TopLevel.GetTopLevel((Visual?)null);
            if (topLevel?.Clipboard != null)
            {
                await topLevel.Clipboard.SetTextAsync(row.UserId.ToString(CultureInfo.InvariantCulture));
                MainWindow.ShowGlobalNotification(
                    Strings.Common_Copy,
                    string.Format(CultureInfo.InvariantCulture, "User ID {0} copied", row.UserId),
                    FAInfoBarSeverity.Success,
                    2000,
                    LucideIconNames.Check);
            }
        }
#pragma warning restore CA1822

        #region Add Account Flow

        [RelayCommand]
        private void CollapseAddSection()
        {
            IsAddExpanded = false;
            CancelAddFlow();
        }

        private void ResetAddFlow()
        {
            CancelAddFlow();

            QuickSignCode = null;
            QuickSignStatus = Strings.Menu_QuickSignIn_Waiting;
            BrowserStatus = string.Empty;
            ManualCookieInput = string.Empty;
            ManualCookieValidationResult = null;
            ManualCookiePreviewAccount = null;
            LocalCookieStatus = string.Empty;
        }

        private void CancelAddFlow()
        {
            IsAddingAccount = false;

            StopQuickSignIn();
        }

        private void UpdateQuickSignIn()
        {
            bool wanted = IsFlyoutOpen && IsAddExpanded && IsQuickSignInSelected;

            if (!wanted)
                StopQuickSignIn();
            else if (_quickSignCts is null)
                _ = RunQuickSignInAsync();
        }

        private void StopQuickSignIn()
        {
            var cts = _quickSignCts;
            if (cts is null)
                return;

            _quickSignCts = null;

            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }

            QuickSignCode = null;
            QuickSignStatus = Strings.Menu_QuickSignIn_Waiting;
        }

        private async Task RunQuickSignInAsync()
        {
            using var cts = new CancellationTokenSource();
            _quickSignCts = cts;
            var listener = new QuickSignInListener(this);

            try
            {
                while (!cts.IsCancellationRequested)
                {
                    QuickSignCode = null;
                    QuickSignStatus = Strings.Menu_QuickSignIn_Waiting;

                    var account = await AccountManager.AddAccountByQuickSignInAsync(listener, cts.Token);
                    if (cts.IsCancellationRequested)
                        break;

                    if (account != null)
                    {
                        await HandleNewAccountAsync(account);
                        break;
                    }

                    await Task.Delay(TimeSpan.FromSeconds(3), cts.Token);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                App.Logger.Error($"Quick sign-in error: {ex.Message}");
                QuickSignStatus = $"Error: {ex.Message}";
            }
            finally
            {
                if (_quickSignCts == cts)
                    _quickSignCts = null;
            }
        }

        private sealed class QuickSignInListener(AccountSelectorViewModel owner) : IQuickSignInListener
        {
            public void StartNewSignIn(string code)
            {
                owner.QuickSignCode = code;
                owner.QuickSignStatus = Strings.Menu_QuickSignIn_Waiting;
            }

            public void CompleteSignIn() => owner.QuickSignStatus = Strings.Menu_QuickSignIn_Complete;

            public void UpdateStatus(string status, string? accountName = null)
            {
                owner.QuickSignStatus = status switch
                {
                    "Validated" => Strings.Menu_QuickSignIn_Complete,
                    "Cancelled" => Strings.Menu_QuickSignIn_Cancelled,
                    "TimedOut" => Strings.Menu_QuickSignIn_TimedOut,
                    "UserLinked" => Strings.Menu_QuickSignIn_Linked,
                    _ when !string.IsNullOrEmpty(accountName) => $"{status} - {accountName}",
                    _ when !string.IsNullOrEmpty(status) && status != "Created" => status,
                    _ => owner.QuickSignStatus,
                };
            }
        }

        [RelayCommand]
        private async Task StartBrowserLoginAsync()
        {
            if (IsAddingAccount) return;

            IsAddingAccount = true;
            BrowserStatus = "Opening browser...";

            try
            {
                var account = await AccountManager.AddAccountByBrowserAsync();

                if (account != null)
                {
                    await HandleNewAccountAsync(account);
                }
                else
                {
                    BrowserStatus = "Cancelled or timed out";
                }
            }
            catch (Exception ex)
            {
                App.Logger.Error($"Browser login error: {ex.Message}");
                BrowserStatus = $"Error: {ex.Message}";
            }
            finally
            {
                IsAddingAccount = false;
            }
        }

        [RelayCommand]
        private async Task ValidateManualCookieAsync()
        {
            if (IsValidatingManualCookie || string.IsNullOrWhiteSpace(ManualCookieInput)) return;

            IsValidatingManualCookie = true;
            ManualCookieValidationResult = null;
            ManualCookiePreviewAccount = null;

            try
            {
                var account = await ValidateCookieAsync(ManualCookieInput);

                if (account != null)
                {
                    ManualCookiePreviewAccount = account;
                    ManualCookieValidationResult = "success";
                }
                else
                {
                    ManualCookieValidationResult = Strings.Menu_ManualLogin_InvalidCookie;
                }
            }
            catch (Exception ex)
            {
                App.Logger.Error($"Manual cookie validation error: {ex.Message}");
                ManualCookieValidationResult = $"Error: {ex.Message}";
            }
            finally
            {
                IsValidatingManualCookie = false;
            }
        }

        private static async Task<AccountManagerAccount?> ValidateCookieAsync(string cookie)
        {
            try
            {
                var cookieContainer = new CookieContainer();
                using HttpClientHandler handler = new() { CookieContainer = cookieContainer, CheckCertificateRevocationList = true };
                using HttpClient client = new(handler);

                string rawValue = cookie.Contains(".ROBLOSECURITY=", StringComparison.Ordinal)
                                    ? cookie.Split(".ROBLOSECURITY=")[1].Split(';')[0].Trim()
                                    : cookie.Trim();

                cookieContainer.Add(new Uri("https://roblox.com"), new Cookie(".ROBLOSECURITY", rawValue, "/", ".roblox.com"));

                var response = await client.GetAsync(UrlBuilder.BuildApiUrl("users", "v1/users/authenticated", secure: true));

                if (!response.IsSuccessStatusCode)
                    return null;

                var user = await JsonHelper.ReadFromJsonAsync<AuthenticatedUser>(response.Content);

                if (user is not { Id: > 0 })
                    return null;

                return new AccountManagerAccount(rawValue, user.Id, user.Username, user.DisplayName);
            }
            catch (Exception ex)
            {
                App.Logger.Error($"HTTP Error: {ex.Message}");
                return null;
            }
        }

        [RelayCommand]
        private async Task AddManualCookieAsync()
        {
            if (IsAddingAccount || ManualCookiePreviewAccount == null) return;

            IsAddingAccount = true;

            try
            {
                await HandleNewAccountAsync(ManualCookiePreviewAccount);
            }
            finally
            {
                IsAddingAccount = false;
            }
        }

        [RelayCommand]
        private async Task LoadLocalCookieAsync()
        {
            if (IsLoadingLocalCookie) return;

            IsLoadingLocalCookie = true;
            LocalCookieStatus = "Loading cookies...";

            try
            {
                using var cookieManager = new CookiesManager();
                await cookieManager.LoadCookies();

                if (!cookieManager.Loaded)
                {
                    string error = cookieManager.State switch
                    {
                        CookieState.NotAllowed => Strings.Menu_CookieState_NotAllowed,
                        CookieState.NotFound => Strings.Menu_CookieState_NotFound,
                        CookieState.Invalid => Strings.Menu_CookieState_Invalid,
                        CookieState.Failed => Strings.Menu_CookieState_Failed,
                        _ => Strings.Menu_CookieState_CouldNotLoad
                    };
                    LocalCookieStatus = error;
                    return;
                }

                var authUser = await cookieManager.GetAuthenticated();
                if (authUser == null || authUser.Id == 0)
                {
                    LocalCookieStatus = "Could not get authenticated user";
                    return;
                }

                string cookieValue = cookieManager.GetAuthCookie();
                if (string.IsNullOrEmpty(cookieValue))
                {
                    LocalCookieStatus = "Auth cookie is empty";
                    return;
                }

                var account = new AccountManagerAccount(
                    securityToken: cookieValue,
                    userId: authUser.Id,
                    username: authUser.Username,
                    displayName: authUser.DisplayName
                );

                await HandleNewAccountAsync(account);
            }
            catch (Exception ex)
            {
                App.Logger.Error($"Local cookie error: {ex.Message}");
                LocalCookieStatus = $"Error: {ex.Message}";
            }
            finally
            {
                IsLoadingLocalCookie = false;
            }
        }

        [RelayCommand]
        private async Task CopyQuickSignCodeAsync()
        {
            if (string.IsNullOrEmpty(QuickSignCode)) return;

            var topLevel = TopLevel.GetTopLevel((Visual?)null);
            if (topLevel?.Clipboard != null)
            {
                await topLevel.Clipboard.SetTextAsync(QuickSignCode);
                MainWindow.ShowGlobalNotification(
                    Strings.Common_Copy,
                    Strings.Menu_AccountSelector_CodeCopied,
                    FAInfoBarSeverity.Success,
                    2000,
                    LucideIconNames.Check);
            }
        }

        [RelayCommand]
        private void ToggleManualCookieVisibility() => ShowManualCookiePassword = !ShowManualCookiePassword;

#pragma warning disable CA1822 // RelayCommand methods must be instance methods for source generator
        [RelayCommand]
        private void PasteManualCookie()
        {
            // TextBox supports Ctrl+V natively; just focus it
            MainWindow.ShowGlobalNotification(
                "Paste",
                "Focus the text box and press Ctrl+V to paste",
                FAInfoBarSeverity.Informational,
                2000,
                LucideIconNames.Clipboard);
        }
#pragma warning restore CA1822

        private async Task HandleNewAccountAsync(AccountManagerAccount account)
        {
            if (await HandleDuplicateAccountAsync(account))
                return;

            _accountManager.AddAccount(account);

            var avatarUrlMap = await _accountManager.GetAvatarUrlsBulkAsync([account.UserId]);
            var url = avatarUrlMap.GetValueOrDefault(account.UserId);
            _accountAvatarUrls[account.UserId] = url;

            Accounts.Add(new AccountRowViewModel(account, url, this));
            _accountManager.SetActiveAccount(account.UserId);
            CloseFlyout();
        }

        private async Task<bool> HandleDuplicateAccountAsync(AccountManagerAccount account)
        {
            var existing = _accountManager.Accounts.FirstOrDefault(a => a.UserId == account.UserId);
            if (existing == null)
                return false;

            var updated = _accountManager.AddOrUpdateAccount(account, out _);
            ReplaceAccountEntry(updated);

            _accountManager.SetActiveAccount(updated.UserId);
            CloseFlyout();

            await Frontend.ShowMessageBox(
                string.Format(CultureInfo.InvariantCulture, Strings.Menu_AccountSelector_AlreadyLoggedIn, updated.Username),
                MessageBoxImage.Information);

            return true;
        }

        private void ReplaceAccountEntry(AccountManagerAccount updated)
        {
            int index = -1;
            for (int i = 0; i < Accounts.Count; i++)
            {
                if (Accounts[i].UserId == updated.UserId)
                {
                    index = i;
                    break;
                }
            }

            if (index < 0)
                return;

            var old = Accounts[index];
            _accountAvatarUrls.TryGetValue(updated.UserId, out var url);

            Accounts[index] = new AccountRowViewModel(updated, url ?? old.AvatarUrl, this)
            {
                PresenceStatus = old.PresenceStatus,
                PresenceBrush = old.PresenceBrush
            };
        }

        #endregion

        #region More from Froststrap

        [RelayCommand]
        private void OpenPlaytimeStatistics()
        {
            // Navigate to Integrations page where Playtime Counter is configured
            MainWindow.NavigateToIntegrations();
            CloseFlyout();
        }

        [RelayCommand]
        private void OpenCloudSync()
        {
            // Navigate to Integrations page where Cloud Sync / Verification would be
            MainWindow.NavigateToIntegrations();
            CloseFlyout();
        }

        #endregion

        internal sealed class AccountRowViewModel : NotifyPropertyChangedViewModel
        {
            private readonly AccountSelectorViewModel _parent;

            public AccountManagerAccount Account { get; }
            public string Username => Account.Username;
            public string DisplayName => Account.DisplayName;
            public long UserId => Account.UserId;

            private string? _avatarUrl;
            public string? AvatarUrl
            {
                get => _avatarUrl;
                set => SetProperty(ref _avatarUrl, value);
            }

            private string _presenceStatus = Strings.Menu_AccountSelector_Status_Unknown;
            public string PresenceStatus
            {
                get => _presenceStatus;
                set => SetProperty(ref _presenceStatus, value);
            }

            private IBrush _presenceBrush = Brushes.Gray;
            public IBrush PresenceBrush
            {
                get => _presenceBrush;
                set => SetProperty(ref _presenceBrush, value);
            }

            private bool _isActive;
            public bool IsActive
            {
                get => _isActive;
                private set => SetProperty(ref _isActive, value);
            }

            public string StatusText
            {
                get
                {
                    if (IsActive) return Strings.Menu_AccountSelector_Status_Active;

                    // Match against localized presence status strings
                    if (PresenceStatus == Strings.Menu_AccountSelector_Presence_Online ||
                        PresenceStatus == Strings.Menu_AccountSelector_Presence_InGame ||
                        PresenceStatus == Strings.Menu_AccountSelector_Presence_InStudio)
                        return Strings.Menu_AccountSelector_Status_Valid;

                    if (PresenceStatus == Strings.Menu_AccountSelector_Presence_Offline)
                        return Strings.Menu_AccountSelector_Status_Offline;

                    return Strings.Menu_AccountSelector_Status_Unknown;
                }
            }

            public IBrush StatusBrush
            {
                get
                {
                    if (IsActive)
                        return Application.Current!.FindResource("SystemAccentColor") as IBrush ?? Brushes.DodgerBlue;

                    return PresenceStatus switch
                    {
                        "Online" or "In Game" or "In Studio" => Brushes.LimeGreen,
                        "Offline" => Brushes.Gray,
                        _ => Brushes.Orange
                    };
                }
            }

            public bool IsExpired => PresenceStatus == "Offline" && !IsActive;

            public AccountRowViewModel(AccountManagerAccount account, string? avatarUrl, AccountSelectorViewModel parent)
            {
                Account = account;
                _avatarUrl = avatarUrl;
                _parent = parent;
                UpdateIsActive();
            }

            public void UpdateIsActive()
            {
                IsActive = _parent.CurrentAccount?.UserId == UserId;
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(StatusBrush));
                OnPropertyChanged(nameof(IsExpired));
            }

            public void UpdatePresence(UserPresence? presence)
            {
                if (presence == null)
                {
                    PresenceStatus = Strings.Menu_AccountSelector_Status_Unknown;
                    PresenceBrush = Brushes.Gray;
                }
                else
                {
                    PresenceStatus = presence.UserPresenceType switch
                    {
                        UserPresenceType.Offline => Strings.Menu_AccountSelector_Presence_Offline,
                        UserPresenceType.Online => Strings.Menu_AccountSelector_Presence_Online,
                        UserPresenceType.InGame => Strings.Menu_AccountSelector_Presence_InGame,
                        UserPresenceType.InStudio => Strings.Menu_AccountSelector_Presence_InStudio,
                        _ => Strings.Common_Unknown
                    };

                    PresenceBrush = presence.UserPresenceType switch
                    {
                        UserPresenceType.Offline => Brushes.Gray,
                        UserPresenceType.Online => Brushes.DodgerBlue,
                        UserPresenceType.InGame => Brushes.LimeGreen,
                        UserPresenceType.InStudio => Brushes.Orange,
                        _ => Brushes.Gray
                    };
                }

                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(StatusBrush));
                OnPropertyChanged(nameof(IsExpired));
            }
        }

        public string? GetAccountAvatarUrl(long userId)
        {
            return _accountAvatarUrls.TryGetValue(userId, out var url)
                ? url
                : _accountManager.GetCachedAvatarUrl(userId);
        }

        public void Dispose()
        {
            StopPresencePolling();
            CancelAddFlow();
            _accountManager.ActiveAccountChanged -= OnActiveAccountChanged;
            GC.SuppressFinalize(this);
        }
    }
}