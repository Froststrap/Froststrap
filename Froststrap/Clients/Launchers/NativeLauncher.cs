// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.ComponentModel;
using Froststrap.Clients.Contracts;
using Froststrap.Clients.Model;

namespace Froststrap.Clients.Launchers;

internal sealed class NativeLauncher(IClientLayout layout) : IClientLauncher
{
    private const int ErrorCancelled = 1223;

    private static readonly TimeSpan BundlePidTimeout = TimeSpan.FromSeconds(5);

    public async Task<LaunchResult> LaunchAsync(
        ClientInstall install,
        LaunchRequest request,
        CancellationToken cancellationToken = default)
    {
        string executablePath = install.ExecutablePath!;
        string commandLine = request.CommandLine ?? string.Empty;

        var startInfo = new ProcessStartInfo
        {
            FileName = install.IsBundle ? "open" : executablePath,
            Arguments = install.IsBundle ? BundleArguments(executablePath, commandLine, request.Mode) : commandLine,
            WorkingDirectory = install.InstallRoot,
            UseShellExecute = install.IsBundle
        };

        if (request.RunAsAdmin)
        {
            startInfo.Verb = "runas";
            startInfo.UseShellExecute = true;
        }
        else if (request.Mode == LaunchMode.StudioAuth)
        {
            Process.Start(startInfo);
            return new LaunchResult { Started = true };
        }

        int pid;

        // v2.2.0 - byfron will trip if we keep a process handle open for over a minute, so we're doing this now
        try
        {
            // taken before launching, so a Roblox that was already open isn't mistaken for the new one
            HashSet<int> existingPids = install.IsBundle ? FindProcesses(layout.ProcessNames[0]).Select(x => x.Pid).ToHashSet() : [];

            using var process = Process.Start(startInfo)!;

            pid = process.Id;

            if (install.IsBundle)
            {
                int bundlePid = await FindLaunchedProcessAsync(layout.ProcessNames[0], existingPids, BundlePidTimeout);

                if (bundlePid == 0)
                {
                    App.Logger.Warn("Could not locate Roblox process, falling back to open PID.");
                }
                else
                {
                    pid = bundlePid;
                    App.Logger.Info($"Detected Roblox process PID: {pid}");
                }
            }
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            throw new OperationCanceledException(ex.Message, ex);
        }
        catch (Exception ex)
        {
            // attempt a reinstall on next launch
            App.Logger.Warn($"Failed to start the client ({ex.Message}); removing {executablePath} so it is reinstalled on next launch");

            try
            {
                if (install.IsBundle)
                    Directory.Delete(executablePath, true);
                else
                    File.Delete(executablePath);
            }
            catch (Exception cleanupEx)
            {
                App.Logger.Warn($"Failed to remove client to force a reinstall: {cleanupEx.Message}");
            }

            throw;
        }

        return new LaunchResult
        {
            Started = true,
            Pid = pid
        };
    }

    private static string BundleArguments(string bundlePath, string commandLine, LaunchMode mode)
    {
        string launch = commandLine.Trim();

        if (launch.Length == 0 && mode == LaunchMode.Player)
            launch = "roblox-player:";

        if (launch.Length == 0)
            return $"-n \"{bundlePath}\"";

        if (launch.StartsWith('-', StringComparison.Ordinal))
            return $"-n \"{bundlePath}\" --args {launch}";

        App.Logger.Info("Delivering the launch url to Roblox through Launch Services");
        string safeUrl = launch.Replace("\"", "%22", StringComparison.Ordinal);
        return $"-n -a \"{bundlePath}\" \"{safeUrl}\"";
    }

    private static async Task<int> FindLaunchedProcessAsync(string processName, HashSet<int> existingPids, TimeSpan timeout)
    {
        var stopwatch = Stopwatch.StartNew();

        while (stopwatch.Elapsed < timeout)
        {
            var launched = FindProcesses(processName).Where(x => !existingPids.Contains(x.Pid)).ToList();

            if (launched.Count > 0)
                return launched.MaxBy(x => x.StartTime).Pid;

            await Task.Delay(100);
        }

        // the launch may have been handed to a Roblox that was already open
        var existing = FindProcesses(processName);

        if (existing.Count == 0)
            return 0;

        App.Logger.Warn("No new Roblox process appeared, using the newest one that was already running");
        return existing.MaxBy(x => x.StartTime).Pid;
    }

    private static List<(int Pid, DateTime StartTime)> FindProcesses(string processName)
    {
        List<(int Pid, DateTime StartTime)> found = [];

        foreach (var process in Process.GetProcessesByName(processName))
        {
            using (process)
            {
                try
                {
                    found.Add((process.Id, process.StartTime));
                }
                catch (Exception)
                {
                    // process might have exited between enumeration and accessing StartTime
                }
            }
        }

        return found;
    }
}
