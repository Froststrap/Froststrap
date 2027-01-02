// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Froststrap.Clients.Contracts;
using Froststrap.Integrations;
using Froststrap.Integrations.Discord;
#if OVERLAY
using Froststrap.Integrations.Overlay;
#endif

namespace Froststrap;

internal sealed class Session : IDisposable
{
    private readonly InterProcessLock _lock = new("Watcher");

    private readonly SessionData? sessionData;

    private readonly NotifyIconWrapper? _notifyIcon;

    public readonly Integrations.ActivityWatcher.Watcher? ActivityWatcher;

    public readonly IntegrationWatcher? IntegrationWatcher;

    public readonly WindowManipulation? WindowManipulation;

#if OVERLAY
    public readonly IOverlayHost? Overlay;
#endif

    public readonly Softkey? Softkey;

    public readonly PlayerDiscordRichPresence? PlayerRichPresence;
    public readonly StudioDiscordRichPresence? StudioRichPresence;

    private readonly CancellationTokenSource _cancellationTokenSource = new();
    private bool _isDisposed;
    private int _closingRoblox;
    private readonly Lock _closeLock = new();
#pragma warning disable CA2213 // borrowed from CloseRobloxAsync, which disposes it
    private CancellationTokenSource? _closeCancel;
#pragma warning restore CA2213
    private int _gameModePid; // registered with GameMode, 0 if none
    private int _fallbackPid;

    private static readonly TimeSpan CrashHandlerCheckInterval = TimeSpan.FromSeconds(20);

    private const string ShutdownEntry = "[FLog::SingleSurfaceApp] setStage: (stage:None)";

    private readonly TaskCompletionSource _robloxShuttingDown = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public static int? ProcessId { get; private set; }

    public bool IsActive => _lock.IsAcquired;

    private readonly IRobloxClient _client;

    public Session(SessionData sessionData, IRobloxClient client)
    {
        _client = client;

        if (!_lock.IsAcquired)
        {
            App.Logger.Error("Session instance already exists");
            return;
        }

        this.sessionData = sessionData;

        ProcessId = sessionData.ProcessId;

        if (OperatingSystem.IsWindowsVersionAtLeast(5, 0) && (App.Settings.Prop.EnableWindowManipulation || App.Settings.Prop.FullscreenMode == FullscreenMode.Borderless))
            WindowManipulation = new(sessionData.ProcessId);

        if (_client.RuntimeEnvironment is not null && App.Settings.Prop.StudioGameMode && (sessionData.LaunchMode == LaunchMode.Studio || sessionData.LaunchMode == LaunchMode.StudioAuth))
        {
            // read before the task starts, as the source is disposed with the session
            CancellationToken sessionEnded = _cancellationTokenSource.Token;
            _ = Task.Run(async () =>
            {
                await Task.Delay(1000, sessionEnded);

                int pid = sessionData.ProcessId;
                if (!await RegisterGameModeWithDbusSendAsync(pid, sessionEnded))
                    return;

                Volatile.Write(ref _gameModePid, pid);

                // the session can end while registering, after it has already tried to unregister
                if (sessionEnded.IsCancellationRequested)
                    await UnregisterGameModeAsync();
            });
        }

        if (App.Settings.Prop.EnableActivityTracking)
        {
            ActivityWatcher = new(_client, sessionData.LogFile, sessionData.LaunchMode);

            if (!string.IsNullOrEmpty(sessionData.AccessCode))
            {
                ActivityWatcher.Data.AccessCode = sessionData.AccessCode;
                ActivityWatcher.Data.ServerType = ServerType.Private;
                App.Logger.Info($"Set access code from launch data: {sessionData.AccessCode}");
            }

            if (sessionData.LaunchMode == LaunchMode.Player && !OperatingSystem.IsWindows())
                Integrations.ActivityWatcher.Events.OnLogEntry += OnLogEntry;

            if (App.Settings.Prop.UseDisableAppPatch)
            {
                Integrations.ActivityWatcher.Events.OnAppClose += OnAppClose;
                Integrations.ActivityWatcher.Events.OnGameJoining += OnGameJoining;
            }

            if ((sessionData.LaunchMode == LaunchMode.Studio || sessionData.LaunchMode == LaunchMode.StudioAuth) && App.Settings.Prop.StudioRPC)
                StudioRichPresence = new(ActivityWatcher);
            else if (sessionData.LaunchMode == LaunchMode.Player && App.Settings.Prop.UseDiscordRichPresence)
                PlayerRichPresence = new(ActivityWatcher);

            if (sessionData.LaunchMode == LaunchMode.Player && OperatingSystem.IsWindows())
                IntegrationWatcher = new IntegrationWatcher(ActivityWatcher, WindowManipulation);

            if (sessionData.LaunchMode == LaunchMode.Player && App.Settings.Prop.SoftKeyEnabled)
                Softkey = new Softkey(sessionData.ProcessId);

#if OVERLAY
            if (App.Settings.Prop.EnableOverlay && sessionData.ProcessId > 0)
                Overlay = OverlayHostFactory.Create(sessionData.ProcessId, ActivityWatcher);
#endif

            _notifyIcon = new(this);
        }

        if (sessionData.LaunchMode == LaunchMode.Player)
        {
            // read before the task starts, as the source is disposed with the session
            CancellationToken sessionEnded = _cancellationTokenSource.Token;
            _ = Task.Run(() => CloseCrashHandlersWhileRunningAsync(sessionEnded));
        }
    }

    // the crash handler can start at any point, so one check after launching isn't enough
    private async Task CloseCrashHandlersWhileRunningAsync(CancellationToken sessionEnded)
    {
        try
        {
            while (true)
            {
                await Task.Delay(CrashHandlerCheckInterval, sessionEnded);

                if (App.Settings.Prop.AutoCloseCrashHandler)
                    await _client.CloseCrashHandlersAsync(sessionEnded);
            }
        }
        catch (OperationCanceledException) when (sessionEnded.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            App.Logger.Error(ex, "Stopped checking for crash handlers");
        }
    }

    private static async Task<bool> RegisterGameModeWithDbusSendAsync(int pid, CancellationToken cancellationToken)
    {
        const string GameModePortalService = "org.freedesktop.portal.Desktop";
        const string GameModePortalPath = "/org/freedesktop/portal/desktop";
        const string GameModePortalInterface = "org.freedesktop.portal.GameMode";

        if (pid <= 0)
        {
            App.Logger.Error($"Invalid PID: {pid}");
            return false;
        }

        try
        {
            var whichPsi = new ProcessStartInfo
            {
                FileName = "which",
                Arguments = "dbus-send",
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var whichProcess = Process.Start(whichPsi);
            if (whichProcess == null)
            {
                App.Logger.Info("Failed to start 'which' command, GameMode registration skipped");
                return false;
            }

            var exitTask = whichProcess.WaitForExitAsync(cancellationToken);
            var timeoutTask = Task.Delay(1000, cancellationToken);
            var completedTask = await Task.WhenAny(exitTask, timeoutTask);

            if (completedTask == timeoutTask)
            {
                App.Logger.Info("'which' command timed out, GameMode registration skipped");
                return false;
            }

            if (whichProcess.ExitCode != 0)
            {
                App.Logger.Info("dbus-send not found, GameMode registration skipped");
                return false;
            }

            var psi = new ProcessStartInfo
            {
                FileName = "dbus-send",
                Arguments = $"--session --print-reply --dest={GameModePortalService} {GameModePortalPath} {GameModePortalInterface}.RegisterGame int32:{pid}",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = Process.Start(psi);
            if (process == null)
            {
                App.Logger.Info("Failed to start dbus-send");
                return false;
            }

#pragma warning disable CA2016 // not cancelled, as the request has already been sent and its result decides whether to unregister
            string output = await process.StandardOutput.ReadToEndAsync();
            string error = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
#pragma warning restore CA2016

            if (process.ExitCode != 0)
            {
                App.Logger.Error($"dbus-send failed: {error}");
                return false;
            }

            var match = Regex.Match(output, @"int32\s+(-?\d+)");
            if (!match.Success)
            {
                App.Logger.Error($"Failed to parse GameMode response: {output}");
                return false;
            }

            // the reply is a status, not a handle: 0 for success, -1 if rejected
            int status = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);

            if (status != 0)
            {
                App.Logger.Error($"GameMode registration for PID {pid} rejected with status {status}");
                return false;
            }

            App.Logger.Info($"Registered PID {pid} with GameMode via dbus-send");
            return true;
        }
        catch (Exception ex)
        {
            App.Logger.Error($"Failed to register with GameMode: {ex.Message}");
            return false;
        }
    }

    private async Task UnregisterGameModeAsync()
    {
        int pid = Interlocked.Exchange(ref _gameModePid, 0);

        if (pid > 0)
            await UnregisterGameModeWithDbusSendAsync(pid);
    }

    private static async Task UnregisterGameModeWithDbusSendAsync(int pid)
    {
        const string GameModePortalService = "org.freedesktop.portal.Desktop";
        const string GameModePortalPath = "/org/freedesktop/portal/desktop";
        const string GameModePortalInterface = "org.freedesktop.portal.GameMode";

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "dbus-send",
                Arguments = $"--session --print-reply --dest={GameModePortalService} {GameModePortalPath} {GameModePortalInterface}.UnregisterGame int32:{pid}",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = Process.Start(psi);
            if (process != null)
            {
                await process.WaitForExitAsync();
                if (process.ExitCode == 0)
                {
                    App.Logger.Info($"Unregistered PID {pid} from GameMode");
                }
            }
        }
        catch (Exception ex)
        {
            App.Logger.Error($"Failed to unregister from GameMode: {ex.Message}");
        }
    }

    public void KillRobloxProcess() => _client.Kill(sessionData!.ProcessId);

    private static bool IsProcessRunning(int pid)
    {
        if (pid <= 0)
            return false;

        try
        {
            using var process = Process.GetProcessById(pid);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private bool IsRobloxRunning(SessionData sessionData, bool isStudio)
    {
        if (IsProcessRunning(sessionData.ProcessId))
            return true;

        if (_fallbackPid != 0 && IsProcessRunning(_fallbackPid))
            return true;

        _fallbackPid = 0;

        var processes = Utility.Processes.GetProcessList();

        try
        {
            if (isStudio)
            {
                var studioProcesses = processes.Where(_client.Processes.IsStudioProcess).ToList();

                if (studioProcesses.Count == 0)
                    return false;

                int newestStudioPid = _client.Processes.FindNewestStudioPid(studioProcesses);

                if (newestStudioPid != 0)
                {
                    App.Logger.Info($"Studio process {sessionData.ProcessId} is no longer running, now tracking PID {newestStudioPid}");
                    sessionData.ProcessId = newestStudioPid;
                    ProcessId = newestStudioPid;
                }

                return true;
            }

            if (sessionData.LaunchMode != LaunchMode.Player)
                return false;

            if (!_client.Processes.CanFollowRelaunch)
                return false;

            var player = processes.FirstOrDefault(_client.Processes.Owns);

            if (player is null)
                return false;

            App.Logger.Info($"Roblox process {sessionData.ProcessId} is no longer running, watching '{player.ProcessName}' (PID {player.Id}) instead");
            _fallbackPid = player.Id;

            return true;
        }
        finally
        {
            foreach (var process in processes)
                process.Dispose();
        }
    }

    public async Task Run()
    {
        if (!_lock.IsAcquired || sessionData is null)
            return;

        ActivityWatcher?.Start();

        if (OperatingSystem.IsWindowsVersionAtLeast(5, 0))
            WindowManipulation?.Start();

#if OVERLAY
        Overlay?.Start();
#endif

        bool isStudio = sessionData.LaunchMode == LaunchMode.Studio || sessionData.LaunchMode == LaunchMode.StudioAuth;

        try
        {
            while (!_cancellationTokenSource.Token.IsCancellationRequested)
            {
                if (!IsRobloxRunning(sessionData, isStudio))
                    break;

                await Task.WhenAny(Task.Delay(1000, _cancellationTokenSource.Token), _robloxShuttingDown.Task);

                _cancellationTokenSource.Token.ThrowIfCancellationRequested();

                if (_robloxShuttingDown.Task.IsCompleted)
                {
                    App.Logger.Info("Roblox is shutting down, ending the session without waiting for its process to exit");
                    break;
                }
            }
        }
        catch (OperationCanceledException) { return; }

        await UnregisterGameModeAsync();

        AppStorageManager.Apply();

        if (sessionData.AutoclosePids is not null)
        {
            foreach (int pid in sessionData.AutoclosePids)
                Utility.Processes.Close(pid);
        }

        if (App.LaunchSettings.TestModeFlag.Active)
            Process.Start(Paths.Process, "--settings --test-mode");
    }

    private void OnAppClose(object? sender, EventArgs e) => _ = CloseRobloxAsync(sessionData!.ProcessId);

    private void OnLogEntry(object? sender, string entry)
    {
        if (ReferenceEquals(sender, ActivityWatcher) && entry.Contains(ShutdownEntry, StringComparison.Ordinal))
            _robloxShuttingDown.TrySetResult();
    }

    // joining another game during the wait cancels the force-close (the close request was already sent)
    private void OnGameJoining(object? sender, EventArgs e)
    {
        lock (_closeLock)
            _closeCancel?.Cancel();
    }

    // "Close To Desktop": asks Roblox to close, then ends it if it's still running
    // (newer Roblox builds can keep running in the system tray when their window is closed)
    private async Task CloseRobloxAsync(int pid)
    {
        // one attempt at a time; a repeat leave line while closing is ignored
        if (Interlocked.Exchange(ref _closingRoblox, 1) == 1)
        {
            App.Logger.Info("Already closing Roblox, ignoring repeat desktop app exit");
            return;
        }

        App.Logger.Info("Received desktop app exit, closing Roblox");
        using var joined = new CancellationTokenSource();

        lock (_closeLock)
            _closeCancel = joined;

        try
        {
            await _client.CloseAsync(pid, TimeSpan.FromSeconds(5), joined.Token);
        }
        catch (OperationCanceledException) when (joined.IsCancellationRequested)
        {
            App.Logger.Info("Joined another game, leaving Roblox open");
        }
        catch (ArgumentException)
        {
            // already gone
        }
        catch (InvalidOperationException)
        {
            // exited between being found and being asked to close
        }
        catch (Exception ex)
        {
            App.Logger.Error(ex, $"Couldn't close Roblox (PID {pid})");
        }
        finally
        {
            // cleared under the lock so the log reader can't cancel it after it's disposed
            lock (_closeLock)
                _closeCancel = null;

            Interlocked.Exchange(ref _closingRoblox, 0);
        }
    }

    public void Dispose()
    {
        if (_isDisposed)
            return;

        App.Logger.Info("Disposing Session");

        _cancellationTokenSource.Cancel();

        _ = UnregisterGameModeAsync();

#if OVERLAY
        Overlay?.Dispose();
#endif

        if (OperatingSystem.IsWindowsVersionAtLeast(5, 0))
        {
            IntegrationWatcher?.Dispose();
            WindowManipulation?.Dispose();
        }
        Softkey?.Dispose();
        _notifyIcon?.Dispose();
        PlayerRichPresence?.Dispose();
        StudioRichPresence?.Dispose();
        Integrations.ActivityWatcher.Events.OnAppClose -= OnAppClose;
        Integrations.ActivityWatcher.Events.OnLogEntry -= OnLogEntry;
        Integrations.ActivityWatcher.Events.OnGameJoining -= OnGameJoining;
        ActivityWatcher?.Dispose();
        _cancellationTokenSource.Dispose();
        _lock.Dispose();

        _isDisposed = true;
        GC.SuppressFinalize(this);
    }
}
