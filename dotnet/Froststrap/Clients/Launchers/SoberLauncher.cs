// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Froststrap.Clients.Contracts;
using Froststrap.Clients.Model;
using Froststrap.Clients.Providers;

namespace Froststrap.Clients.Launchers;

internal sealed class SoberLauncher(IClientLayout layout, FlatpakProcessService processes, SoberSettingsSync settings) : IClientLauncher
{
    private const string LatestLogName = "latest.log";
    private const int ReadyPollIntervalMs = 50;

    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan ServiceStartTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ServiceProcessTimeout = ReadyTimeout;

    private static readonly string[] DisplayVariables = ["DISPLAY", "WAYLAND_DISPLAY", "XAUTHORITY"];

    public async Task<LaunchResult> LaunchAsync(
        ClientInstall install,
        LaunchRequest request,
        CancellationToken cancellationToken = default)
    {
        ApplyLaunchSettings();

        processes.KillApp();

        string commandLine = request.CommandLine ?? string.Empty;

        if (request.JoinData is not null && BuildSoberUri(request.JoinData) is { } soberUri)
        {
            App.Logger.Info($"Translating launch command for Sober: {soberUri}");
            commandLine = soberUri;
        }
        App.Logger.Debug($"Launching Sober via flatpak with args: {commandLine}");

        var launchTime = DateTime.UtcNow;

        int pid = await TryLaunchAsServiceAsync(commandLine, launchTime, cancellationToken) ?? LaunchDirectly(commandLine);

        App.Logger.Info($"Sober launched with PID {pid}");

        string latestLog = Path.Combine(install.LogsRoot!, LatestLogName);

        return new LaunchResult
        {
            Started = true,
            Pid = pid,
            WaitUntilReadyAsync = token => WaitForReadySignalAsync(latestLog, launchTime, token)
        };
    }

    private int LaunchDirectly(string commandLine)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "flatpak",
            Arguments = $"run {processes.FlatpakId} {commandLine}",
            UseShellExecute = false,
        };

        using var process = Process.Start(startInfo)!;
        return process.Id;
    }

    private async Task<int?> TryLaunchAsServiceAsync(string commandLine, DateTime launchTime, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsLinux()
            || ResolveOnPath("systemd-run") is not { } systemdRun
            || ResolveOnPath("flatpak") is not { } flatpak)
            return null;

        string passthrough = string.Concat(DisplayVariables
            .Where(name => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name)))
            .Select(name => $" --setenv={name}"));

        string unit = $"froststrap-sober-{DateTime.UtcNow:yyyyMMddHHmmssfff}";

        var startInfo = new ProcessStartInfo
        {
            FileName = systemdRun,
            Arguments = $"--user --collect --quiet --expand-environment=no --unit={unit} "
                + $"\"--description=Roblox (Sober), launched by Froststrap\"{passthrough} "
                + $"\"{flatpak}\" run {processes.FlatpakId} {commandLine}",
            UseShellExecute = false,
            RedirectStandardError = true,
        };

        try
        {
            using var runner = Process.Start(startInfo);
            if (runner is null)
                return null;

            Task<string> stderr = runner.StandardError.ReadToEndAsync(cancellationToken);

            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                timeout.CancelAfter(ServiceStartTimeout);

                try
                {
                    await runner.WaitForExitAsync(timeout.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    runner.Kill();
                    App.Logger.Warn($"systemd-run didn't start Sober within {ServiceStartTimeout.TotalSeconds:F0}s, launching it directly");
                    return null;
                }
            }

            if (runner.ExitCode != 0)
            {
                App.Logger.Warn($"systemd-run couldn't start Sober (exit {runner.ExitCode}): {(await stderr).Trim()}. Launching it directly");
                return null;
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            App.Logger.Warn($"systemd-run couldn't be started ({ex.Message}), launching Sober directly");
            return null;
        }

        App.Logger.Info($"Started Sober as systemd user service {unit}.service");

        var deadline = DateTime.UtcNow + ServiceProcessTimeout;
        while (DateTime.UtcNow < deadline)
        {
            if (FindSoberProcess(launchTime) is { } pid)
                return pid;

            await Task.Delay(ReadyPollIntervalMs, cancellationToken);
        }

        App.Logger.Warn($"Sober's service started but its process didn't appear within {ServiceProcessTimeout.TotalSeconds:F0}s, so it won't be tracked");
        return 0;
    }

    private int? FindSoberProcess(DateTime launchTime)
    {
        var running = processes.FindAllPlayer();
        try
        {
            return running
                .Select(process => (process.Id, Started: TryGetStartTime(process)))
                .Where(p => p.Started is null || p.Started >= launchTime.AddSeconds(-2))
                .OrderBy(p => p.Started ?? DateTime.MaxValue)
                .Select(p => (int?)p.Id)
                .FirstOrDefault();
        }
        finally
        {
            foreach (var process in running)
                process.Dispose();
        }
    }

    private static DateTime? TryGetStartTime(Process process)
    {
        try
        {
            return process.StartTime.ToUniversalTime();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return null;
        }
    }

    private static string? ResolveOnPath(string executable)
        => (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(Path.IsPathFullyQualified)
            .Select(directory => Path.Combine(directory, executable))
            .FirstOrDefault(File.Exists);

    /// Rebuilds parsed launch data into a <c>roblox://experiences/start</c> deeplink,
    /// the only launch format Sober understands. Returns null when there is nothing
    /// to join, so the original launch command is left untouched.
    private static string? BuildSoberUri(GameJoinData joinData)
    {
        if (joinData.PlaceId is not long placeId || placeId <= 0)
            return null;

        bool isPlayTogether = joinData.JoinType == GameJoinType.RequestPlayTogetherGame;
        string uri = $"roblox://experiences/start?placeId={placeId}";

        if (joinData.AccessCode is not null)
            uri += $"&accessCode={joinData.AccessCode}";
        else if (!isPlayTogether && joinData.JobId is not null)
            uri += $"&gameInstanceId={joinData.JobId}";
        return uri;
    }

    private void ApplyLaunchSettings()
    {
        var appSettings = App.Settings.Prop;

        settings.Edit(config =>
        {
            if (appSettings.EnableActivityTracking && appSettings.ShowServerDetails)
                config.ServerLocationIndicatorEnabled = false;

            if (appSettings.EnableActivityTracking && appSettings.UseDiscordRichPresence)
            {
                config.DiscordRpcEnabled = false;
                config.DiscordRpcShowJoinButton = false;
            }

            if (appSettings.EnableActivityTracking && appSettings.UseDisableAppPatch)
                config.CloseOnLeave = false;
        });

        settings.Save();
    }

    private async Task WaitForReadySignalAsync(string latestLog, DateTime launchTime, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + ReadyTimeout;

        try
        {
            while (DateTime.UtcNow < deadline)
            {
                if (File.Exists(latestLog) && File.GetLastWriteTimeUtc(latestLog) >= launchTime)
                    break;

                await Task.Delay(ReadyPollIntervalMs, cancellationToken);
            }

            if (!File.Exists(latestLog))
            {
                App.Logger.Info($"{LatestLogName} not found at {latestLog}, closing dialog.");
                return;
            }

            App.Logger.Info($"Tailing {latestLog} for ready signal...");

            using var stream = new FileStream(latestLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);

            while (DateTime.UtcNow < deadline)
            {
                string? line = await reader.ReadLineAsync(cancellationToken);

                if (line is null)
                {
                    await Task.Delay(ReadyPollIntervalMs, cancellationToken);
                    continue;
                }

                if (layout.ReadySignals.Any(signal => line.Contains(signal, StringComparison.Ordinal)))
                {
                    App.Logger.Debug("Sober window ready, closing bootstrapper dialog.");
                    return;
                }
            }

            App.Logger.Warn("Timed out waiting for Sober ready signal, closing dialog.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Logger.Error($"Log watcher error: {ex.Message} — closing dialog.");
        }
    }
}
