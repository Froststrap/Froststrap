// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Froststrap.AppData;
using Froststrap.Clients;
using Froststrap.Clients.Model;
using Froststrap.Clients.Registry;
using Froststrap.Clients.Runtime;
using Froststrap.Integrations;
using Froststrap.Integrations.Cloud;
using Froststrap.Integrations.Discord;
using Froststrap.Integrations.Playtime;
using AccManager = Froststrap.Integrations.AccountManager.AccountManager;
using AccAccount = Froststrap.Models.AccountManagerAccount;
using Froststrap.UI.Elements.Base;
using Froststrap.UI.Utility;
using Microsoft.Win32;
using System.Reflection;
using System.Runtime.InteropServices;
using Velopack;

namespace Froststrap;

internal sealed partial class App : Application
{
    public static bool AboutOpen;
    private void About_OnClick(object? sender, EventArgs e)
    {
        if (AboutOpen) return;

        new Froststrap.UI.Elements.About.MainWindow().Show();
        AboutOpen = true;
    }

    public static bool SettingsOpen;
    private void Settings_OnClick(object? sender, EventArgs e)
    {
        if (SettingsOpen) return;

        LaunchHandler.LaunchSettings();
    }

    public static bool DiagnosticsOpen;
    private void Diagnostics_OnClick(object? sender, EventArgs e)
    {
        if (DiagnosticsOpen) return;

        new Froststrap.UI.Elements.Diagnostics.MainWindow().Show();
        DiagnosticsOpen = true;
    }

    public static LaunchSettings LaunchSettings { get; internal set; } = null!;

    public static readonly string Version = (Assembly.GetExecutingAssembly()
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? "unknown+asteo").Split("+")[0];

    public static readonly string InternalVersion = Assembly.GetExecutingAssembly()
        .GetName().Version!.ToString()[..^2];

    public static Bootstrapper? Bootstrapper { get; set; } = null!;

    public FroststrapRichPresence? RichPresence { get; private set; }

    public static bool IsPlayerInstalled => Clients.Player.IsInstalled();

    public static bool IsStudioInstalled => Clients.Studio.IsInstalled();

    private static ClientRegistry? _clients;
    private static LinuxPlayerRuntime _builtPlayerRuntime;
    private static LinuxStudioRuntime _builtStudioRuntime;

    public static ClientRegistry Clients => _clients ?? throw new InvalidOperationException("Clients are resolved after Paths.Initialize()");

    /// <summary>Raised on the UI thread after a Linux player or Studio runtime changes and the client registry is rebuilt.</summary>
    public static event Action? ClientRuntimesChanged;

    public static void LoadClients()
    {
        ClientEnvironment environment = ClientEnvironment.FromHost();
        _clients = ClientCatalog.Build(environment);
        _builtPlayerRuntime = environment.LinuxPlayerRuntime;
        _builtStudioRuntime = environment.LinuxStudioRuntime;

        foreach (ClientTarget target in Enum.GetValues<ClientTarget>())
        {
            ClientResolution resolution = _clients.Describe(target);
            Logger.Info($"Client for {target}: {resolution.ClientId} ({resolution.DisplayName}) on {resolution.Host}");
        }

        ClientRuntimesChanged?.Invoke();
    }

    /// <summary>Rebuilds the client registry if the selected Linux player or Studio runtime differs from the active one.</summary>
    public static void SyncClientRuntimes()
    {
        if (_clients is null)
            return;

        LinuxPlayerRuntime player = ClientEnvironment.EffectivePlayerRuntime;
        LinuxStudioRuntime studio = ClientEnvironment.EffectiveStudioRuntime;
        if (_builtPlayerRuntime == player && _builtStudioRuntime == studio)
            return;

        if (_builtPlayerRuntime != player)
            Logger.Info($"Switching Linux player runtime from {_builtPlayerRuntime} to {player}");
        if (_builtStudioRuntime != studio)
            Logger.Info($"Switching Linux Studio runtime from {_builtStudioRuntime} to {studio}");

        LoadClients();
    }

    public static readonly FroststrapLogger Logger = FroststrapLogger.For(typeof(App).FullName!);

    public static readonly Dictionary<string, BaseTask> PendingSettingTasks = [];

    // Disambiguate Settings so we use the persistable Settings (Froststrap.Models.Persistable.Settings),
    // not the auto-generated Properties.Settings which doesn't contain the clicker fields.
    public static readonly JsonManager<Settings> Settings = new();

    public static readonly JsonManager<State> State = new();

    public static readonly JsonManager<OverlayNotes> OverlayNotes = new();

    public static event Action? ForceReinstallChanged;

    public static void SetForceReinstall(bool value)
    {
        if (State.Prop.ForceReinstall == value)
            return;

        State.Prop.ForceReinstall = value;
        State.SaveSetting(nameof(State.Prop.ForceReinstall));
        Dispatcher.UIThread.Post(() => ForceReinstallChanged?.Invoke());
    }

    public static void SyncForceReinstallFromDisk()
    {
        if (!State.HasFileOnDiskChanged())
            return;

        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(State.FileLocation));
            if (!doc.RootElement.TryGetProperty(nameof(State.Prop.ForceReinstall), out var element)
                || element.ValueKind is not (System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False))
                return;

            bool onDisk = element.GetBoolean();
            if (State.Prop.ForceReinstall == onDisk)
                return;

            Logger.Info($"ForceReinstall was changed by another process ({State.Prop.ForceReinstall} -> {onDisk})");
            State.Prop.ForceReinstall = onDisk;
            Dispatcher.UIThread.Post(() => ForceReinstallChanged?.Invoke());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Logger.Warn($"Couldn't read ForceReinstall from disk: {ex.Message}");
        }
    }

    public static readonly LazyJsonManager<DistributionState> PlayerState = new(nameof(PlayerState));

    public static readonly LazyJsonManager<DistributionState> StudioState = new(nameof(StudioState));

    public static readonly RemoteDataManager RemoteData = new();

    public static readonly FastFlagManager FastFlags = new();

    public static readonly GBSEditor GlobalSettings = new();

    public static readonly CookiesManager Cookies = new();

    public static PlaytimePoller? PlaytimePoller { get; private set; }

    public static PlaytimeGameMetadataFetcher? PlaytimeGameMetadataFetcher { get; private set; }

    public static Froststrap.Services.PlaytimeDb? PlaytimeDatabase { get; private set; }

    public static CloudServices? CloudServices { get; private set; }

    public static IDistribution Distribution => Distributions.Get();

    public static readonly HttpClient HttpClient = new(new HttpClientLoggingHandler(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All }));

    public static void SavePendingUpdateNotes(UpdateInfo update)
    {
        string notes = update.TargetFullRelease.NotesMarkdown ?? string.Empty;
        State.Prop.PendingUpdateVersion = notes.Length == 0 ? null : update.TargetFullRelease.Version.ToString();
        State.Prop.PendingUpdateReleaseNotes = notes.Length == 0 ? null : notes;
        State.Save();
    }

    private static async Task ShowPendingUpdateNotesAsync()
    {
        string? version = State.Prop.PendingUpdateVersion;
        string? notes = State.Prop.PendingUpdateReleaseNotes;

        if (version is null || string.IsNullOrWhiteSpace(notes))
            return;

        if (LaunchSettings.RobloxLaunchMode != LaunchMode.None || !string.Equals(version, Version, StringComparison.OrdinalIgnoreCase))
        {
            State.Prop.PendingUpdateVersion = null;
            State.Prop.PendingUpdateReleaseNotes = null;
            State.Save();
            return;
        }

        State.Prop.PendingUpdateVersion = null;
        State.Prop.PendingUpdateReleaseNotes = null;
        State.Save();

        await Frontend.ShowReleaseNotesDialog(
            string.Format(CultureInfo.CurrentCulture, Strings.Menu_Deployment_ReleaseNotes_Title, version),
            notes);
    }

    private static async Task InitializePlaytimeTrackingAsync()
    {
        var db = new Froststrap.Services.PlaytimeDb();
        PlaytimeDatabase = db;
        var cloudServices = new CloudServices(db, HttpClient, syncEnabled: () => Settings.Prop.CloudSyncEnabled);
        CloudServices = cloudServices;

        string environment = Froststrap.Services.CloudAuthService.EnvironmentName(Settings.Prop.CloudApiEnvironment);
        var cloudAccounts = await db.GetCloudAccountsAsync();
        var activeCloudAccount = cloudAccounts.FirstOrDefault(account =>
            account.Environment == environment && account.AccountId == Settings.Prop.CloudActiveAccountIds.GetValueOrDefault(environment));
        if (activeCloudAccount == null)
        {
            var environmentAccounts = cloudAccounts.Where(account => account.Environment == environment).ToList();
            if (environmentAccounts.Count == 1)
                activeCloudAccount = environmentAccounts[0];
        }
        if (activeCloudAccount != null)
        {
            Settings.Prop.CloudActiveAccountIds[environment] = activeCloudAccount.AccountId;
            Settings.Save();
            cloudServices.SetActiveAccount(activeCloudAccount);
        }

        if (!TryAcquirePlaytimeLock())
        {
            Logger.Info("Another Froststrap process is tracking playtime; waiting for it to exit");
            _ = WaitForPlaytimeLockAsync(db, cloudServices);
            return;
        }

        await StartPlaytimeTrackingAsync(db, cloudServices);
    }

    private static FileStream? _playtimeLock;

    private static bool TryAcquirePlaytimeLock()
    {
        try
        {
            _playtimeLock = new FileStream(Path.Combine(Paths.DataRoot, "playtime.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static async Task WaitForPlaytimeLockAsync(Froststrap.Services.PlaytimeDb db, CloudServices cloudServices)
    {
        try
        {
            while (!TryAcquirePlaytimeLock())
            {
                await Task.Delay(TimeSpan.FromSeconds(30));
                if (!ReferenceEquals(CloudServices, cloudServices))
                    return;
            }

            Logger.Info("Playtime lock acquired; starting tracking");
            await StartPlaytimeTrackingAsync(db, cloudServices);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Failed to start playtime tracking after acquiring lock");
        }
    }

    private static async Task StartPlaytimeTrackingAsync(Froststrap.Services.PlaytimeDb db, CloudServices cloudServices)
    {
        await cloudServices.PlaytimeEvents.EvaluateAsync();
        cloudServices.SyncEngine.Start();

        if (!Settings.Prop.EnablePlaytimeTracking)
        {
            Logger.Info("Playtime tracking disabled in settings");
            return;
        }

        if (!Settings.Prop.AllowCookieAccess)
        {
            Logger.Info("Playtime tracking requires account access (cookie), which is disabled");
            return;
        }

        var stateMachine = new Froststrap.Services.PlaytimeStateMachine();
        var accountManager = AccManager.Shared;
        var poller = new Froststrap.Integrations.Playtime.PlaytimePoller(db, stateMachine, accountManager, cloudServices.PlaytimeEvents);
        await poller.RestoreOpenSessionsAsync();

        PlaytimePoller = poller;

        // Initialize game metadata fetcher
        var metadataFetcher = new Froststrap.Integrations.Playtime.PlaytimeGameMetadataFetcher(db);
        PlaytimeGameMetadataFetcher = metadataFetcher;
        metadataFetcher.Start();
        Logger.Info("Playtime game metadata fetcher started");

        // Start poller if we have linked accounts with cookies
        var hasCookie = accountManager.Accounts.Any(a => !string.IsNullOrEmpty(accountManager.GetRoblosecurityForUser(a.UserId)));
        if (hasCookie)
        {
            poller.Start();
            Logger.Info("Playtime poller started");
        }
        else
        {
            Logger.Info("Playtime poller not started: no linked accounts with valid cookies");
        }

        // Subscribe to account manager events
        accountManager.ActiveAccountChanged += OnActiveAccountChanged;

        // Subscribe to cookie state changes
        Cookies.StateChanged += OnCookieStateChanged;
    }

    private static void OnActiveAccountChanged(AccAccount? account)
    {
        if (PlaytimePoller == null)
            return;

        var hasCookie = account != null && !string.IsNullOrEmpty(AccManager.Shared.GetRoblosecurityForUser(account.UserId));
        
        if (hasCookie && Settings.Prop.EnablePlaytimeTracking && Settings.Prop.AllowCookieAccess)
        {
            PlaytimePoller.Start();
        }
        else
        {
            // No active account or no cookie - end all sessions and stop
            _ = EndAllPlaytimeSessionsAsync("account switched/removed");
            _ = PlaytimePoller.StopAsync();
        }
    }

    private static void OnCookieStateChanged(object? sender, Froststrap.Enums.CookieState state)
    {
        if (PlaytimePoller == null)
            return;

        if (state == Froststrap.Enums.CookieState.Success && Settings.Prop.EnablePlaytimeTracking && Settings.Prop.AllowCookieAccess)
        {
            PlaytimePoller.Start();
        }
        else if (state == Froststrap.Enums.CookieState.Invalid || state == Froststrap.Enums.CookieState.NotFound || state == Froststrap.Enums.CookieState.NotAllowed)
        {
            _ = EndAllPlaytimeSessionsAsync($"cookie state changed to {state}");
            _ = PlaytimePoller.StopAsync();
        }
    }

    private static async Task EndAllPlaytimeSessionsAsync(string reason)
    {
        try
        {
            var accountManager = AccManager.Shared;
            foreach (var account in accountManager.Accounts)
            {
                await PlaytimePoller!.EndAllSessionsAsync(account.UserId, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            }
            Logger.Info($"Ended all playtime sessions: {reason}");
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Failed to end playtime sessions on {reason}");
        }
    }

    private static bool _showingExceptionDialog;
    private static readonly Lock ActivationLock = new();
    private static readonly ManualResetEventSlim ActivationReceived = new(false);
    private static readonly TimeSpan ColdStartActivationTimeout = TimeSpan.FromMilliseconds(250);
    private static string? _pendingActivationUri;
    private static bool _launchArgsProcessed;
    private static DateTime _waitStart;
    private static List<Style>? _disableAnimationStyles;

    private async void OnUnhandledException(object? sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex) await FinalizeExceptionHandling(ex);
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        e.SetObserved();

        if (e.Exception.Flatten().InnerExceptions.All(IsExpectedCancellationException))
            return;

        Logger.Error(
            e.Exception,
            "An unobserved background task exception occurred."
        );
    }

    private static bool IsExpectedCancellationException(Exception exception)
        => exception is OperationCanceledException
            || exception is IOException
                && exception.InnerException is System.Net.Sockets.SocketException { ErrorCode: 125 };

    public static void Terminate(ErrorCode exitCode = ErrorCode.ERROR_SUCCESS)
    {
        int exitCodeNum = (int)exitCode;

        Logger.Debug($"Terminating with exit code {exitCodeNum} ({exitCode})");

#if __APPLE__
        Froststrap.Backend.VirtualDisplay.End();
#endif
        Environment.Exit(exitCodeNum);
    }

    async void GlobalExceptionHandler(object? sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;

        if (IsWebViewInitializationAbort(e.Exception))
        {
            Logger.Info("Ignored WebView2 initialization abort.");
            return;
        }

        Logger.Error($"An exception occurred: {e.Exception.Message}");

        await FinalizeExceptionHandling(e.Exception);
    }

    private static bool IsWebViewInitializationAbort(Exception ex)
    {
        for (Exception? current = ex; current != null; current = current.InnerException)
        {
            if (current is COMException { HResult: unchecked((int)0x80004004) })
                return true;
        }

        return false;
    }

    public static async Task FinalizeExceptionHandling(AggregateException ex)
    {
        foreach (var innerEx in ex.InnerExceptions)
            Logger.Error(innerEx, "Unhandled exception (inner)");

        await FinalizeExceptionHandling(ex.GetBaseException(), false);
    }

    public static async Task FinalizeExceptionHandling(Exception ex, bool log = true)
    {
        if (log) Logger.Error(ex, "Unhandled exception");

        // IOException wrapping SocketException(125 = ECANCELED). This is normal shutdown, not an error.
        if (ex is IOException && ex.InnerException is System.Net.Sockets.SocketException se && se.ErrorCode == 125)
        {
            Logger.Error("Ignoring expected cancellation IOException on shutdown (ECANCELED).");
            return;
        }

        // Also swallow bare OperationCanceledException — these are always intentional cancellations.
        if (ex is OperationCanceledException)
        {
            Logger.Error("Ignoring OperationCanceledException on shutdown.");
            return;
        }

        if (_showingExceptionDialog)
            return;

        _showingExceptionDialog = true;

        if (Bootstrapper?.Dialog != null)
        {
            if (Bootstrapper.Dialog.TaskbarProgressValue == 0)
                Bootstrapper.Dialog.TaskbarProgressValue = 1; // make sure it's visible

            Bootstrapper.Dialog.TaskbarProgressState = TaskbarItemProgressState.Error;
        }

        if (IsNetworkException(ex))
        {
            await Frontend.ShowConnectivityDialog(
                Strings.Dialog_Connectivity_UnableToConnect,
                "Network Error",
                MessageBoxImage.Warning,
                ex
            );

            using var checkLock = new InterProcessLock("Bootstrapper", TimeSpan.Zero);
            if (!checkLock.IsAcquired)
            {
                Logger.Error("Bootstrapper is running, closing.");
                Terminate(ErrorCode.ERROR_INSTALL_FAILURE);
            }
        }
        else
        {
            await Frontend.ShowExceptionDialog(ex);
            Terminate(ErrorCode.ERROR_INSTALL_FAILURE);
        }
    }

    private static bool IsNetworkException(Exception? ex)
    {
        while (ex is not null)
        {
            if (ex is HttpRequestException ||
                ex is System.Net.Sockets.SocketException ||
                ex is WebException ||
                ex is TaskCanceledException)
            {
                return true;
            }
            ex = ex.InnerException;
        }
        return false;
    }

    public static Task AssertWindowsAUMIDAsync()
    {
#if DEBUG
        /// Return early just because of if this runs in debug this might fuck shit up
        /// Would be good to though make it more robust so this doesn't need to happen
        return Task.CompletedTask;
#else
        return AssertWindowsAUMIDImplAsync();
#endif
    }

    private static async Task AssertWindowsAUMIDImplAsync()
    {
        if (!OperatingSystem.IsWindows())
            return;

        Logger.Debug("Verifying AUMID creation");

        string iconPath = Path.Combine(AppContext.BaseDirectory, "AppIcon.ico");

        const string aumidKeyPath = $@"Software\Classes\AppUserModelId\{ProjectInfo.BundleId}";
        using var baseKey = Registry.CurrentUser;

        if (
            baseKey.GetSubKeyNames().Contains("AppUserModelId")
            && baseKey.OpenSubKey("AppUserModelId")?.GetSubKeyNames().Contains(ProjectInfo.BundleId) == true
        )
        {
            using var aumidKeys = baseKey.OpenSubKey(aumidKeyPath, writable: true);
            if (aumidKeys is null)
            {
                Logger.Warn("Could not open existing AUMID key for writing.");
                return;
            }

            string? currentIconUri = aumidKeys.GetValue("IconUri") as string;
            if (currentIconUri == null || !string.Equals(currentIconUri, iconPath, StringComparison.OrdinalIgnoreCase))
            {
                aumidKeys.SetValue("IconUri", iconPath);
                Logger.Info($"Updated IconUri from '{currentIconUri}' to '{iconPath}'.");
            }
            return;
        }

        using var aumidKey = baseKey.CreateSubKey(aumidKeyPath);
        aumidKey.SetValue("DisplayName", "Froststrap");
        aumidKey.SetValue("IconBackgroundColor", "FFDDDDDD");
        aumidKey.SetValue("IconUri", iconPath);
        Logger.Info("Created AUMID registry key.");
    }

    private static void OnSystemColorValuesChanged(object? sender, PlatformColorValues e)
    {
        if (Settings.Prop.Theme != Theme.Default)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            if (Settings.Prop.Theme == Theme.Default)
                AvaloniaWindow.ApplyTheme();
        });
    }

    public static void LoadRemoteTranslations()
    {
        string cacheDirectory = Path.Combine(Paths.Cache, "Translations");

        try
        {
            int cached = RemoteTranslations.LoadCached(cacheDirectory);
            if (cached > 0)
                Logger.Debug($"Loaded {cached} cached remote translations for {Localizer.CultureName}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Logger.Warn(ex, "Failed to load cached remote translations");
        }

        _ = Task.Run(async () =>
        {
            try
            {
                int updated = await RemoteTranslations.RefreshAsync(HttpClient, cacheDirectory);
                if (updated > 0)
                    Logger.Info($"Updated {updated} remote translations for {Localizer.CultureName}");
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, "Failed to refresh remote translations");
            }
        });
    }

    public static void ApplyAnimationSettings()
    {
        var app = Application.Current;
        if (app == null)
            return;

        RemoveAnimationSettings();

        _disableAnimationStyles = [];

        var styleTransitions = new Style(x => x.OfType<Control>());
        styleTransitions.Setters.Add(new Setter(Control.TransitionsProperty, null));
        _disableAnimationStyles.Add(styleTransitions);
        app.Styles.Add(styleTransitions);

        app.Resources["FadeDuration"] = TimeSpan.Zero;
        app.Resources["SlideDuration"] = TimeSpan.Zero;

        Logger.Debug("Animations disabled globally.");
    }

    public static void RemoveAnimationSettings()
    {
        var app = Application.Current;
        if (app == null) return;

        if (_disableAnimationStyles != null)
        {
            foreach (var style in _disableAnimationStyles)
                app.Styles.Remove(style);
            _disableAnimationStyles = null;
        }

        app.Resources.Remove("FadeDuration");
        app.Resources.Remove("SlideDuration");

        Logger.Debug("Animations re‑enabled.");
    }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);

        Resources["ContentControlThemeFontFamily"] = new Avalonia.Media.FontFamily("fonts:Inter#Inter");
        Resources["ComboBoxPadding"] = new Thickness(12, 7, 0, 5);
        Resources["ComboBoxItemThemePadding"] = new Thickness(11, 7, 11, 5);
        Resources["ComboBoxEditableTextPadding"] = new Thickness(11, 7, 32, 4);
        Resources["TextControlThemePadding"] = new Thickness(10, 7, 6, 4);
        Resources["ButtonPadding"] = new Thickness(11, 5, 11, 5);
        Resources["MenuFlyoutItemThemePadding"] = new Thickness(11, 10, 11, 7);

        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        Dispatcher.UIThread.UnhandledException += GlobalExceptionHandler;

        if (OperatingSystem.IsMacOS() && TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatableLifetime)
            activatableLifetime.Activated += OnAppActivated;

        MacOSDock.Initialize();
    }

    private static void OnAppActivated(object? sender, ActivatedEventArgs e)
    {
        if (!OperatingSystem.IsMacOS())
            return;

        if (e is not ProtocolActivatedEventArgs { Kind: ActivationKind.OpenUri } protocolArgs)
            return;

        string uri = protocolArgs.Uri.OriginalString;

        ActivationReceived.Set();

        lock (ActivationLock)
        {
            if (!_launchArgsProcessed)
            {
                if (LaunchSettings is not null && LaunchSettings.RobloxLaunchMode == LaunchMode.None)
                    LaunchSettings.TryResolveRobloxUri([uri]);
                else if (LaunchSettings is null)
                    _pendingActivationUri = uri;

                return;
            }
        }

        Logger.Info($"Received activation URI: {uri}");
        LaunchHandler.HandleActivationUri(uri);
    }

    public static FroststrapRichPresence? FrostRPC
    {
        get => (Current as App)?.RichPresence;
        set
        {
            if (Current is not App app)
                return;

            if (ReferenceEquals(app.RichPresence, value))
                return;

            app.RichPresence?.Dispose();
            app.RichPresence = value;
        }
    }

    public override async void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            return;

#if __APPLE__
        Logger.Debug("Forcing Mobile App URI to be handled by us");
        Backend.MobileAppReg.Init();
#endif

        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

        desktop.Exit += (_, _) =>
        {
            FrostRPC = null;
            
            // Stop polling without closing sessions. The next Presence poll will confirm whether Roblox exited.
            if (PlaytimePoller != null)
            {
                try
                {
                    PlaytimePoller.StopAsync().Wait(2000);
                    Logger.Info("Playtime poller stopped on app exit; open sessions remain recoverable");
                }
                catch (Exception ex)
                {
                    Logger.Error(ex, "Failed to stop playtime poller on exit");
                }
            }

            // Stop game metadata fetcher
            if (PlaytimeGameMetadataFetcher != null)
            {
                try
                {
                    PlaytimeGameMetadataFetcher.StopAsync().Wait(2000);
                    Logger.Info("Playtime game metadata fetcher stopped");
                }
                catch (Exception ex)
                {
                    Logger.Error(ex, "Failed to stop playtime game metadata fetcher");
                }
            }

            CloudServices?.Dispose();
            CloudServices = null;
            PlaytimeDatabase?.Dispose();
            PlaytimeDatabase = null;
        };

#if __APPLE__
        desktop.ShutdownRequested += (_, _) =>
        {
            Froststrap.Backend.VirtualDisplay.End();
        };
#endif

        Paths.Initialize();

        // must happen before anything below loads Settings/State from the new data root
        if (OperatingSystem.IsWindows())
            Migrations.MigrateOutOfInstallRoot();

        NLog.GlobalDiagnosticsContext.Set("logRoot", Paths.Logs);
        NLog.GlobalDiagnosticsContext.Set("startTime", DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture));

        Logger.Debug($"Starting {ProjectInfo.Name} {Version} ({Paths.Process})");
        Logger.Debug($"OS Description: {BuildInformation.BuildIdentifiers.Description}");
        Logger.Debug($"Compiled for arch: {BuildInformation.BuildInfoExtensions.ToDescription(BuildInformation.BuildIdentifiers.Arch)}");

        Settings.Load();
        State.Load();

        Logger.Info($"Distributor: {Settings.Prop.DistributorType}");

        LoadClients();

        var userAgent = new StringBuilder($"{ProjectInfo.Name}/{Version}");

        HttpClient.Timeout = TimeSpan.FromSeconds(60);
        if (HttpClient.DefaultRequestHeaders.UserAgent.Count == 0)
            HttpClient.DefaultRequestHeaders.Add("User-Agent", userAgent.ToString());

        lock (ActivationLock)
        {
            if (LaunchSettings.RobloxLaunchMode == LaunchMode.None && _pendingActivationUri is not null)
                LaunchSettings.TryResolveRobloxUri([_pendingActivationUri]);
        }

        _ = Task.Run(RemoteData.LoadData);

        if (Settings.Prop.Theme == Theme.Custom && Settings.Prop.BackgroundType == BackgroundMode.Image)
        {
            Settings.Prop.Theme = Theme.Image;
            Settings.Save();
        }

        if (Settings.Prop.CloudApiEnvironment != Froststrap.Services.CloudEnvironment.Production)
        {
            Logger.Info($"Migrating Cloud API environment '{Settings.Prop.CloudApiEnvironment}' to Production");
            Settings.Prop.CloudApiEnvironment = Froststrap.Services.CloudEnvironment.Production;
            Settings.Save();
        }

        string locale = Locale.Normalise(Settings.Prop.Locale);
        if (locale != Settings.Prop.Locale)
        {
            Logger.Info($"Migrating locale setting '{Settings.Prop.Locale}' to '{locale}'");
            Settings.Prop.Locale = locale;
            Settings.Save();
        }

        AvaloniaWindow.ApplyTheme();

        if (PlatformSettings is { } platformSettings)
            platformSettings.ColorValuesChanged += OnSystemColorValuesChanged;

        Locale.Set(locale);
        UI.Localisation.LanguageState.Initialise();
        LoadRemoteTranslations();

        if (Settings.Prop.DisableAnimations)
            ApplyAnimationSettings();

        _ = Task.Run(async () =>
        {
            try
            {
                UriHandler.EnsureRegistered();
                _ = Integrations.AccountManager.AccountManager.Shared;

                FastFlags.Load();
                GlobalSettings.Load();

                if (ClientEnvironment.SoberSupported)
                    Froststrap.Clients.Providers.SoberSettingsSync.Shared.Load();

                _ = AssertWindowsAUMIDAsync();

                await Migrations.RunMigrations();

                if (Settings.Prop.AllowCookieAccess)
                    await Cookies.LoadCookies();

                if (OperatingSystem.IsLinux())
                    LinuxRegistry.RegisterAll();

                // Initialize playtime tracking
                await InitializePlaytimeTrackingAsync();
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Background initialisation failed");
            }
        });

        if (UpdaterManager.IsSupported && UpdaterManager.TestUpdateFailureRequested && UpdaterManager.LastFailure is null)
            new UpdaterManager().TripTestUpdateFailure();

        _ = Task.Run(async () =>
        {
            if (
                Settings.Prop.UpdateChecks == UpdateCheck.Disabled
                || !UpdaterManager.IsSupported
                || UpdaterManager.IsCiBuild
                || LaunchSettings.BypassUpdateCheck
            ) return;

            if (UpdaterManager.LastFailure is not null)
            {
                Logger.Info("Skipping the automatic update check, the last update failed to apply");
                return;
            }

            try
            {
                bool includePrerelease = Settings.Prop.UpdateChecks is UpdateCheck.Test or UpdateCheck.Both;
                var updater = new UpdaterManager(includePrerelease);

                // package-manager installs and dev builds aren't Velopack-managed
                if (!updater.IsInstalled)
                    return;

                // never restart the app in the middle of a Roblox launch
                if (LaunchSettings.RobloxLaunchMode != LaunchMode.None)
                    return;

                var update = await updater.CheckForUpdatesAsync();

                if (update is null)
                    return;

                await updater.DownloadUpdatesAsync(update);
                SavePendingUpdateNotes(update);
                updater.ApplyUpdatesAndRestart(update);
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Automatic update check failed");
            }
        });

        lock (ActivationLock)
        {
            if (LaunchSettings.RobloxLaunchMode == LaunchMode.None && _pendingActivationUri is not null)
                LaunchSettings.TryResolveRobloxUri([_pendingActivationUri]);
        }

        await WaitForColdStartActivationAsync();

        lock (ActivationLock)
            _launchArgsProcessed = true;

        await LaunchHandler.ProcessLaunchArgs();
        await ShowPendingUpdateNotesAsync();
        await UpdaterManager.ShowLastFailureAsync();

#if DEBUG
        ThrowTestExceptionIfRequested();
#endif

        base.OnFrameworkInitializationCompleted();
    }

#if DEBUG
    private static void ThrowTestExceptionIfRequested()
    {
        string? text = Environment.GetEnvironmentVariable("FROSTSTRAP_TEST_EXCEPTION");
        if (string.IsNullOrWhiteSpace(text))
            return;

        int dash = text.IndexOf('-', StringComparison.Ordinal);
        string title = (dash < 0 ? text : text[..dash]).Trim();
        string? description = dash < 0 ? null : text[(dash + 1)..].Trim();

        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                if (!string.IsNullOrEmpty(description))
                    throw new InvalidOperationException(description);
            }
            catch (InvalidOperationException inner)
            {
                throw new InvalidOperationException(title, inner);
            }

            throw new InvalidOperationException(title);
        }, DispatcherPriority.Background);
    }
#endif

    private static async Task WaitForColdStartActivationAsync()
    {
        if (!OperatingSystem.IsMacOS())
            return;

        if (LaunchSettings.RobloxLaunchMode != LaunchMode.None
            || State.Prop.IsFirstLaunch
            || LaunchSettings.SettingsFlag.Active
            || BackgroundUpdate.IsCurrentProcess)
            return;

        Logger.Debug("Waiting for a possible cold-start URL activation");

        _waitStart = DateTime.Now;

        bool signalled = await Task.Run(() => ActivationReceived.Wait(ColdStartActivationTimeout));

        if (LaunchSettings.RobloxLaunchMode != LaunchMode.None)
            Logger.Debug($"Cold-start activation resolved to {LaunchSettings.RobloxLaunchMode} in {(DateTime.Now - _waitStart).TotalMilliseconds:F0}ms, skipping the launch menu");
        else if (!signalled)
            Logger.Debug($"No cold-start activation within {ColdStartActivationTimeout.TotalMilliseconds:F0}ms, opening the launch menu");
    }
}
