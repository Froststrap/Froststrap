// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia.Controls;
using Avalonia.Threading;
using System.Diagnostics.CodeAnalysis;
using Froststrap.Clients.Model;
using Froststrap.Integrations;
using Froststrap.Integrations.Discord;
using Avalonia.Controls.ApplicationLifetimes;
using Froststrap.UI.Elements.Dialogs;
using Froststrap.UI.Elements.Onboarding;
using Avalonia;

namespace Froststrap;

internal static class LaunchHandler
{
    private static int _launchStarted;

    public static void ProcessNextAction(NextAction action)
    {
        switch (action)
        {
            case NextAction.LaunchSettings:
                App.Logger.Info("Opening settings");
                LaunchSettings();
                break;

            case NextAction.LaunchRoblox:
                App.Logger.Info("Opening Roblox");
                Interlocked.Exchange(ref _launchStarted, 1);
                _ = LaunchRoblox(LaunchMode.Player);
                break;

            case NextAction.LaunchRobloxStudio:
                App.Logger.Info("Opening Roblox Studio");
                Interlocked.Exchange(ref _launchStarted, 1);
                _ = LaunchRoblox(LaunchMode.Studio);
                break;

            default:
                if (Volatile.Read(ref _launchStarted) == 1 || App.Bootstrapper is not null || Volatile.Read(ref activeSession) is not null)
                {
                    App.Logger.Info("Not closing, Roblox is still being launched or watched");
                    break;
                }

                App.Logger.Info("Closing");
                App.Terminate(ErrorCode.ERROR_SUCCESS);
                break;
        }
    }

    public static async Task ProcessLaunchArgs()
    {
        if (BackgroundUpdate.IsCurrentProcess)
        {
            App.Logger.Info("Running background update");
            await BackgroundUpdate.RunAsync();
            return;
        }

        if (App.State.Prop.IsFirstLaunch)
        {
            App.Logger.Info("First launch detected, launching onboarding");
            LaunchOnboarding();
            return;
        }

        if (App.LaunchSettings.SettingsFlag.Active)
        {
            App.Logger.Info("Opening settings");
            LaunchSettings(quitIfAlreadyRunning: true);
        }
        else if (App.LaunchSettings.DiscordJoinFlag.Active)
        {
            App.Logger.Info("Joining from Discord");
            await LaunchDiscordJoin();
        }
        else if (App.LaunchSettings.RobloxLaunchMode != LaunchMode.None)
        {
            App.Logger.Info($"Opening bootstrapper ({App.LaunchSettings.RobloxLaunchMode})");
            _ = LaunchRoblox(App.LaunchSettings.RobloxLaunchMode);
        }
        else
        {
            App.Logger.Info($"Opening menu");
            LaunchMenu();
        }
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Deliberate: the inter-process lock and cancellation source are owned by the settings window and disposed in its Closed handler")]
    public static void LaunchSettings(bool quitIfAlreadyRunning = false)
    {
        if (App.SettingsOpen)
        {
            if (UI.Elements.Settings.MainWindow.Instance is not null)
            {
                App.Logger.Info("Settings window is already open, ignoring the request");
                return;
            }

            App.Logger.Warn("Settings was marked as open but no window exists, recovering");
            App.SettingsOpen = false;
        }

        var interlock = new InterProcessLock("Settings");

        if (!interlock.IsAcquired)
        {
            interlock.Dispose();
            App.Logger.Info("Found an already existing settings window");

            RequestSettingsActivation();

            if (quitIfAlreadyRunning)
                App.Terminate();

            return;
        }

        App.SettingsOpen = true;

        CancellationTokenSource? activationCts = null;

        try
        {
            var window = new UI.Elements.Settings.MainWindow();

            window.Loaded += (s, e) =>
            {
                if (!App.PlayerState.Loaded)
                    _ = Task.Run(() => App.PlayerState.Prop);
                if (!App.StudioState.Loaded)
                    _ = Task.Run(() => App.StudioState.Prop);

                if (App.Settings.Prop.ShowUsingFroststrapRPC && App.FrostRPC == null)
                {
                    App.FrostRPC = new FroststrapRichPresence();
                }

                RobloxServerFetcher.WarmUp();
            };

            activationCts = new CancellationTokenSource();
            CancellationToken activationToken = activationCts.Token;

            window.Closed += (s, e) =>
            {
                activationCts.Cancel();
                activationCts.Dispose();
                interlock.Dispose();
                App.FrostRPC = null;
                App.SettingsOpen = false;

                NextAction nextAction = window.CloseAction;

                Dispatcher.UIThread.Post(() => ProcessNextAction(nextAction), DispatcherPriority.Background);
            };

            window.Show();

            _ = Task.Run(() => WaitForActivationRequestsAsync(window, activationToken), activationToken);
        }
        catch
        {
            activationCts?.Dispose();
            interlock.Dispose();
            throw;
        }
    }

    private static string ActivationRequestPath => Path.Combine(
        string.IsNullOrEmpty(Paths.Base) ? Path.GetTempPath() : Paths.Base,
        "Locks",
        "Froststrap-SettingsActivate.request");

    private static void RequestSettingsActivation()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ActivationRequestPath)!);
            File.WriteAllText(ActivationRequestPath, DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture));
        }
        catch (Exception ex)
        {
            App.Logger.Error(ex, "Failed to signal the settings activation request");
        }
    }

    private static async Task WaitForActivationRequestsAsync(Window window, CancellationToken token)
    {
        try
        {
            long? lastSeen = ReadActivationRequest();

            while (!token.IsCancellationRequested)
            {
                await Task.Delay(250, token);

                long? request = ReadActivationRequest();

                if (request is null || request == lastSeen)
                    continue;

                lastSeen = request;
                App.Logger.Info("Settings activation requested by another process");
                await Dispatcher.UIThread.InvokeAsync(() => RaiseWindow(window), DispatcherPriority.Normal, token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.Error(ex, "Settings activation listener stopped unexpectedly");
        }
    }

    private static long? ReadActivationRequest()
    {
        try
        {
            return File.Exists(ActivationRequestPath)
                ? long.Parse(File.ReadAllText(ActivationRequestPath), CultureInfo.InvariantCulture)
                : null;
        }
        catch
        {
            return null;
        }
    }


    private static void RaiseWindow(Window window)
    {
        if (!window.IsVisible)
        {
            App.Logger.Info("Settings window is not visible, showing it again");
            window.Show();
        }

        if (window.WindowState == Avalonia.Controls.WindowState.Minimized)
            window.WindowState = Avalonia.Controls.WindowState.Normal;

        window.Activate();
    }

    private static LaunchMenuDialog? _launchMenu;
    private static bool _suppressMenuCloseAction;

    public static void LaunchMenu()
    {
        var dialog = new LaunchMenuDialog();

        _launchMenu = dialog;

        dialog.Loaded += (s, e) =>
        {
            App.Logger.Info($"Launch menu ready after {Program.StartupTimer.ElapsedMilliseconds} ms");

            if (App.Settings.Prop.ShowUsingFroststrapRPC && App.FrostRPC == null)
            {
                App.FrostRPC = new FroststrapRichPresence();
                App.FrostRPC.SetPage("Launch Menu");
            }
        };

        dialog.Closed += (sender, e) =>
        {
            _launchMenu = null;
            App.FrostRPC = null;

            if (_suppressMenuCloseAction)
                return;

            NextAction nextAction = dialog.CloseAction;

            Dispatcher.UIThread.Post(() => ProcessNextAction(nextAction), DispatcherPriority.Background);
        };

        dialog.Show();
    }

    public static void CloseAutoRaisedMenu()
    {
        var dialog = _launchMenu;

        if (dialog is null)
            return;

        _launchMenu = null;
        _suppressMenuCloseAction = true;

        try
        {
            App.Logger.Info("Closing the auto-raised launch menu for a cold-start activation");
            dialog.Close();
        }
        finally
        {
            _suppressMenuCloseAction = false;
        }
    }

    public static void LaunchOnboarding()
    {
        if (MainWindow.Instance is { } existing)
        {
            existing.Activate();
            return;
        }

        var mainWindow = new MainWindow();

        // it can also be restarted from the settings window, which stays the main one
        if (!App.SettingsOpen && Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop2)
            desktop2.MainWindow = mainWindow;

        mainWindow.Loaded += (s, e) =>
        {
            if (App.Settings.Prop.ShowUsingFroststrapRPC && App.FrostRPC == null)
            {
                App.FrostRPC = new FroststrapRichPresence();
                App.FrostRPC.SetPage("Onboarding");
            }
        };

        mainWindow.Show();

        mainWindow.Closed += (s, ev) =>
        {
            App.State.Prop.IsFirstLaunch = false;
            App.State.Save();

            if (App.SettingsOpen && mainWindow.CloseAction is NextAction.Terminate or NextAction.LaunchSettings
                && UI.Elements.Settings.MainWindow.Instance is { } settingsWindow)
            {
                settingsWindow.Activate();
                return;
            }

            ProcessNextAction(mainWindow.CloseAction);
        };
    }

    private static int launchInProgress;

    public static async Task LaunchRoblox(LaunchMode launchMode)
    {
        if (launchMode == LaunchMode.None)
            throw new InvalidOperationException("No Roblox launch mode set");

        if (Interlocked.Exchange(ref launchInProgress, 1) == 1)
        {
            App.Logger.Warn("A launch is already in progress, ignoring this one");
            return;
        }

        try
        {
            await StartLaunch(launchMode);
        }
        catch
        {
            Volatile.Write(ref launchInProgress, 0);
            Volatile.Write(ref _launchStarted, 0);
            throw;
        }
    }

    private static async Task CloseRunningPlayerAsync()
    {
        App.Logger.Info("Closing the running Roblox before launching");

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        try
        {
            await App.Clients.Player.CloseAllAsync(new KillRequest { Force = true, WaitForExit = true }, timeout.Token);
        }
        catch (OperationCanceledException)
        {
            App.Logger.Warn("Roblox didn't exit within 10 seconds, launching anyway");
        }
    }

    private static async Task StartLaunch(LaunchMode launchMode)
    {

        if (OperatingSystem.IsWindows() && !File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "mfplat.dll")))
        {
            await Frontend.ShowMessageBox(Strings.Bootstrapper_WMFNotFound, MessageBoxImage.Error);

            Utility.Threading.ShellExecute("https://support.microsoft.com/en-us/topic/media-feature-pack-list-for-windows-n-editions-c1c6fffa-d052-8338-7a79-a4bb980a700a");

            App.Terminate(ErrorCode.ERROR_FILE_NOT_FOUND);
        }

        if (launchMode == LaunchMode.Player && App.Clients.Player.Processes.IsRunning())
        {
            if (App.Settings.Prop.ConfirmLaunches)
            {
                var result = await Frontend.ShowMessageBox(
                    Strings.Bootstrapper_ConfirmLaunch,
                    MessageBoxImage.Warning,
                    MessageBoxButton.YesNoCancel,
                    MessageBoxResult.Cancel,
                    buttonLabels: [Strings.Bootstrapper_CloseRoblox, Strings.Bootstrapper_LaunchNewInstance, Strings.Common_Cancel]);

                switch (result)
                {
                    case MessageBoxResult.Yes:
                        await CloseRunningPlayerAsync();
                        break;

                    case MessageBoxResult.No:
                        App.Logger.Info("Launching a new instance alongside the running Roblox");
                        break;

                    default:
                        App.Logger.Info("Launch cancelled, Roblox is still running");
                        Volatile.Write(ref launchInProgress, 0);
                        EndLaunch();
                        return;
                }
            }
            else App.Logger.Info("Roblox is already running- launching a new instance");
        }

        // start bootstrapper and show the bootstrapper modal if we're not running silently
        App.Logger.Info("Initializing bootstrapper");
        var bootstrapper = new Bootstrapper(launchMode);
        App.Bootstrapper = bootstrapper;
        IBootstrapperDialog? dialog = null;

        try
        {
            ThemeCycler.HandleLaunchCycle();
            dialog = await App.Settings.Prop.BootstrapperStyle.GetNew();
            bootstrapper.Dialog = dialog;
            dialog.Bootstrapper = bootstrapper;
        }
        catch (Exception ex)
        {
            App.Logger.Error(ex, "Failed to create the bootstrapper dialog, launching without one");
            bootstrapper.Dialog = null;
            dialog = null;
        }

        _ = Task.Run(bootstrapper.Run).ContinueWith(async t =>
        {
            App.Logger.Info("Bootstrapper task has finished");

            if (t.IsFaulted)
            {
                App.Logger.Error("An exception occurred when running the bootstrapper");

                if (t.Exception is not null)
                    await App.FinalizeExceptionHandling(t.Exception);
            }

            SessionData? sessionData = bootstrapper.PendingSessionData;

            bootstrapper.Dispose();
            if (App.Bootstrapper == bootstrapper)
                App.Bootstrapper = null;

            Volatile.Write(ref launchInProgress, 0);

            if (sessionData is null)
            {
                EndLaunch();
                return;
            }

            App.Logger.Info("Handing off to the session");

            _ = Task.Run(() =>
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            }, CancellationToken.None);

            // the session owns this process from here on, so only bail out of it if it refused to start
            bool handedOff = await Dispatcher.UIThread.InvokeAsync(() => LaunchSession(sessionData));

            if (!handedOff)
                EndLaunch();
        }, TaskScheduler.Default);


        try
        {
            dialog?.ShowBootstrapper();
        }
        catch (Exception ex)
        {
            App.Logger.Error(ex, "Failed to show the bootstrapper dialog, continuing without it");
            bootstrapper.Dialog = null;
        }

        App.Logger.Info("Bootstrapper started, this process may hand off to the session when it finishes");
    }

    private static Session? activeSession;

    public static bool LaunchSession(SessionData data)
    {
        if (Volatile.Read(ref activeSession) is not null)
        {
            App.Logger.Error("A session is already running in this process, ignoring the handoff");
            return true;
        }

        var session = new Session(data, data.LaunchMode == LaunchMode.Player ? App.Clients.Player : App.Clients.Studio);

        if (!session.IsActive)
        {
            App.Logger.Error("Another process is already watching Roblox, not starting another session");
            session.Dispose();
            return false;
        }

        if (Interlocked.CompareExchange(ref activeSession, session, null) is not null)
        {
            App.Logger.Error("A session is already running in this process, ignoring the handoff");
            session.Dispose();
            return true;
        }

        App.Logger.Info("Session started");

        Task sessionTask = Task.Run(session.Run);

        sessionTask.ContinueWith(async t =>
        {
            App.Logger.Info("Session task has finished");

            try
            {
                session.Dispose();
            }
            catch (Exception ex)
            {
                App.Logger.Error($"Failed to dispose the session: {ex}");
            }

            Interlocked.CompareExchange(ref activeSession, null, session);

            if (t.IsFaulted)
            {
                App.Logger.Error("An exception occurred when running the session");

                if (t.Exception is not null)
                    await App.FinalizeExceptionHandling(t.Exception);
            }

            // Shouldn't this be done after client closes?
            if (App.Settings.Prop.CleanerOptions != CleanerOptions.Never)
                Cleaner.DoCleaning();

            EndLaunch();
        }, TaskScheduler.Default);

        return true;
    }

    public static async Task LaunchDiscordJoin()
    {
        try
        {
            // On Linux, the secret is already parsed from the URI in ClassifyTargets
            // On Windows/macOS, we wait for the IPC event via WaitForJoinSecret
            string? secret = OperatingSystem.IsLinux()
                ? App.LaunchSettings.DiscordJoinFlag.Data
                : await DiscordInvites.WaitForJoinSecret();

            if (secret is null || !DiscordInvites.Join(secret))
            {
                App.Logger.Info("No invite to join, opening Roblox");
                Process.Start(Paths.Process, "--player");
            }
        }
        catch (Exception ex)
        {
            App.Logger.Error(ex, "Failed to handle the Discord invite");
        }
        finally
        {
            App.Terminate();
        }
    }

    private static void EndLaunch()
    {
        Volatile.Write(ref _launchStarted, 0);

        if (App.SettingsOpen)
        {
            App.Logger.Info("Settings window is open, keeping the app running");
            return;
        }

        App.Terminate();
    }

    private static int _activationInFlight;

    public static void HandleActivationUri(string uri)
    {
        // Check for Discord join URI first (Linux uses URI activation for Discord invites)
        if (OperatingSystem.IsLinux() && DiscordInvites.ParseJoinSecretFromUri(uri) is { } secret)
        {
            App.Logger.Info("Handling Discord join URI activation");
            _ = Task.Run(async () =>
            {
                try
                {
                    if (DiscordInvites.Join(secret))
                    {
                        App.Logger.Info("Successfully launched game from Discord join URI");
                    }
                    else
                    {
                        App.Logger.Warn("Failed to launch game from Discord join URI");
                    }
                }
                catch (Exception ex)
                {
                    App.Logger.Error(ex, "Error handling Discord join URI");
                }
            });
            return;
        }

        if (!App.LaunchSettings.TryResolveRobloxUri([uri]))
        {
            App.Logger.Info($"Ignoring unrecognized activation URI: {uri}");
            return;
        }

        if (Interlocked.CompareExchange(ref _activationInFlight, 1, 0) != 0)
        {
            App.Logger.Info("A launch is already being handled, ignoring activation");
            return;
        }

        var mode = App.LaunchSettings.RobloxLaunchMode;
        App.Logger.Info($"Handling activation URI as a Roblox launch ({mode})");
        CloseAutoRaisedMenu();
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = LaunchRoblox(mode));
    }
}
