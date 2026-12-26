// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Froststrap.Clients.Contracts;
using Froststrap.Clients.Launchers;
using Froststrap.Clients.Model;
using Froststrap.Clients.Registry;
using Froststrap.Clients.Runtime;

namespace Froststrap.Clients.Runtimes;

internal sealed class RosemaryClient(
    IClientLayout layout,
    ClientCapabilities capabilities,
    string displayName,
    ClientEnvironment environment,
    IClientStateStore stateStore,
    string stateFileName)
    : RobloxClient(layout, capabilities, displayName, environment, stateStore, stateFileName)
{
    private const string ReleasesApiUrl = "https://api.github.com/repos/microlift/rosemary/releases";
    private const string ChecksumsAssetName = "SHA256SUMS";
    private const int ReleasesPerPage = 100;

    private static readonly TimeSpan ReleaseCheckTimeout = TimeSpan.FromSeconds(10);

    internal static async Task<List<string>> GetStableVersionsAsync(CancellationToken cancellationToken)
    {
        var tags = new List<string>();

        for (int page = 1; ; page++)
        {
            var releases = await JsonHelper.GetFromJsonAsync<List<GithubRelease>>(
                App.HttpClient,
                $"{ReleasesApiUrl}?per_page={ReleasesPerPage}&page={page}",
                cancellationToken);

            if (releases is null)
                break;

            tags.AddRange(releases.Where(release => !release.Prerelease).Select(release => release.TagName));

            if (releases.Count < ReleasesPerPage)
                break;
        }

        return tags;
    }

    private static readonly bool IsFreeBSD = OperatingSystem.IsFreeBSD();

    private static string ArchName => RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "aarch64" : "x86_64";

    private static string AssetSuffix => IsFreeBSD ? $"-{ArchName}-freebsd.tar.gz" : $"-{ArchName}.AppImage";

    private string RosemaryRoot => Path.Combine(DataRoot, "Rosemary");

    /// <summary>Directory a specific tag is installed into. Empty tag means "latest", which keeps the
    /// historical flat path so existing installs are not invalidated.</summary>
    private string VersionDirectory(string tag) =>
        IsFreeBSD
            ? Path.Combine(RosemaryRoot, "freebsd", string.IsNullOrEmpty(tag) ? string.Empty : tag)
            : Path.Combine(RosemaryRoot, string.IsNullOrEmpty(tag) ? string.Empty : tag);

    /// <summary>Executable path for a specific tag.</summary>
    public string VersionAppImage(string tag)
    {
        var dir = VersionDirectory(tag);
        return IsFreeBSD
            ? Path.Combine(dir, "Rosemary", "bin", "rosemary")
            : Path.Combine(dir, "rosemary.AppImage");
    }

    /// <summary>Whether a given tag has a binary installed on disk.</summary>
    public bool IsVersionInstalled(string tag) => File.Exists(VersionAppImage(tag));

    public override IClientLauncher Launcher => _rosemaryLauncher ??= new RosemaryLauncher(ResolveExecutable, EnvironmentVariables);

    // the Rosemary binary and version are shared, but the player and Studio each have their own variables
    private Dictionary<string, string> EnvironmentVariables() => Layout.Target == ClientTarget.Studio
        ? App.Settings.Prop.StudioRosemaryEnvironmentVariables
        : App.Settings.Prop.RosemaryEnvironmentVariables;

    private string? ResolveExecutable()
    {
        if (OverridePath is { } overridePath && File.Exists(overridePath))
            return overridePath;

        string tag = App.Settings.Prop.RosemaryVersionTag?.Trim() ?? string.Empty;

        var selected = VersionAppImage(tag);
        if (File.Exists(selected))
            return selected;

        var latest = VersionAppImage("");
        if (File.Exists(latest))
            return latest;

        return FindOnPath();
    }

    public override string DescribeLaunchFailure(string details) =>
        string.Format(CultureInfo.InvariantCulture, Strings.Rosemary_LaunchFailed, details);

    public override async Task<InstallResult> EnsureInstalledAsync(IInstallReporter reporter)
    {
        if (OverridePath is { } overridePath)
        {
            if (!File.Exists(overridePath))
            {
                App.Logger.Error($"FROSTSTRAP_ROSEMARY_PATH points at {overridePath}, which doesn't exist");
                return new InstallResult { Error = string.Format(CultureInfo.InvariantCulture, Strings.Rosemary_LaunchFailed, $"{overridePath} not found") };
            }

            App.Logger.Info($"Using Rosemary from FROSTSTRAP_ROSEMARY_PATH: {overridePath}");
            _executable = overridePath;
            return new InstallResult { Success = true };
        }

        string tag = App.Settings.Prop.RosemaryVersionTag?.Trim() ?? string.Empty;
        _executable = await DownloadVersionAsync(tag, reporter);

        return _executable is null
            ? new InstallResult { Error = Strings.Rosemary_DownloadFailed }
            : new InstallResult { Success = true };
    }

    public override Task FinalizeInstallAsync(string versionDirectory)
    {
        PrepareBundle(versionDirectory);
        return Task.CompletedTask;
    }

    /// <summary>Downloads and verifies a specific tag (or latest when empty) into its versioned
    /// directory. Returns the executable path on success, null on failure.</summary>
    public async Task<string?> DownloadVersionAsync(string tag, IInstallReporter? reporter = null)
    {
        string target = VersionAppImage(tag);

        if (tag.Length != 0 && File.Exists(target))
            return _executable = target;

        string releaseUrl = tag.Length == 0
            ? $"{ReleasesApiUrl}/latest"
            : $"{ReleasesApiUrl}/tags/{Uri.EscapeDataString(tag)}";
        GithubRelease? release;

        try
        {
            using var timeout = new CancellationTokenSource(ReleaseCheckTimeout);
            release = await JsonHelper.GetFromJsonAsync<GithubRelease>(App.HttpClient, releaseUrl, timeout.Token);
        }
        catch (Exception ex)
        {
            App.Logger.Warn($"Could not check for Rosemary {tag}: {ex.Message}");
            return File.Exists(target) ? _executable = target : null;
        }

        if (release is null)
            return File.Exists(target) ? _executable = target : null;

        if (File.Exists(target) && string.Equals(ReadInstalledLatestTag(), release.TagName, StringComparison.Ordinal))
            return _executable = target;

        var download = release.Assets?.FirstOrDefault(asset => asset.Name.EndsWith(AssetSuffix, StringComparison.Ordinal));
        var checksums = (IsFreeBSD ? release.Assets?.FirstOrDefault(asset => asset.Name == $"{ChecksumsAssetName}.{ArchName}-freebsd") : null)
            ?? release.Assets?.FirstOrDefault(asset => asset.Name == ChecksumsAssetName);

        if (download is null || checksums is null)
        {
            App.Logger.Warn($"Rosemary {tag} has no *{AssetSuffix} or {ChecksumsAssetName}");
            return File.Exists(target) ? _executable = target : null;
        }

        string temporary = target + ".tmp";

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(temporary)!);

            reporter?.SetStatus(Strings.Bootstrapper_Status_DownloadingRosemary);
            if (reporter is { })
                await reporter.DownloadAsync(download.BrowserDownloadUrl, temporary);
            else
                await DownloadDirectAsync(download.BrowserDownloadUrl, temporary);

            string expected = ExpectedHash(await App.HttpClient.GetStringAsync(new Uri(checksums.BrowserDownloadUrl)), download.Name)
                ?? throw new InvalidOperationException($"{checksums.Name} has no entry for {download.Name}");

            string actual;
            await using (var stream = File.OpenRead(temporary))
                actual = Convert.ToHexString(await SHA256.HashDataAsync(stream));

            if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new ChecksumFailedException($"{download.Name} does not match {checksums.Name} (expected {expected}, got {actual})");

            if (IsFreeBSD)
                await ExtractManagedIntoAsync(temporary, VersionDirectory(tag));
            else
            {
                File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                    | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                File.Move(temporary, target, true);
            }

            if (!File.Exists(target))
                throw new FileNotFoundException($"{download.Name} has no Rosemary/bin/rosemary", target);

            _executable = target;

            if (tag.Length == 0)
                await File.WriteAllTextAsync(LatestTagFile, release.TagName);

            App.Logger.Info($"Installed Rosemary {release.TagName} to {target}");
            return target;
        }
        catch (Exception ex)
        {
            App.Logger.Error(ex, "Failed to download Rosemary");
            return File.Exists(target) ? _executable = target : null;
        }
        finally
        {
            reporter?.ClearProgress();

            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private string LatestTagFile => Path.Combine(VersionDirectory(""), ".latest-tag");

    private string? ReadInstalledLatestTag()
    {
        try
        {
            return File.Exists(LatestTagFile) ? File.ReadAllText(LatestTagFile).Trim() : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>Removes an installed tag's binary from disk.</summary>
    public bool UninstallVersion(string tag)
    {
        var target = VersionAppImage(tag);
        try
        {
            if (File.Exists(target))
                File.Delete(target);

            var dir = VersionDirectory(tag);
            if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                Directory.Delete(dir);

            if (ReferenceEquals(_executable, target) || string.Equals(_executable, target, StringComparison.Ordinal))
                _executable = null;

            return true;
        }
        catch (Exception ex)
        {
            App.Logger.Error(ex, $"Failed to remove Rosemary {tag}");
            return false;
        }
    }

    private static async Task DownloadDirectAsync(string url, string destination)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using var response = await App.HttpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();

        await using var responseStream = await response.Content.ReadAsStreamAsync();
        await using var fileStream = File.Create(destination);
        await responseStream.CopyToAsync(fileStream);
    }

    private static async Task ExtractManagedIntoAsync(string archive, string stagingRoot)
    {
        string staging = stagingRoot + ".new";

        if (Directory.Exists(staging))
            Directory.Delete(staging, true);
        Directory.CreateDirectory(staging);

        await using (var file = File.OpenRead(archive))
        await using (var gzip = new GZipStream(file, CompressionMode.Decompress))
            await TarFile.ExtractToDirectoryAsync(gzip, staging, overwriteFiles: true);

        string installed = Path.Combine(stagingRoot, "Rosemary");
        Directory.CreateDirectory(stagingRoot);
        if (Directory.Exists(installed))
            Directory.Delete(installed, true);
        Directory.Move(Path.Combine(staging, "Rosemary"), installed);
        Directory.Delete(staging, true);
    }

    private static string? ExpectedHash(string checksums, string fileName)
    {
        foreach (string line in checksums.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] parts = line.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            if (parts.Length == 2 && parts[1].TrimStart('*') == fileName)
                return parts[0];
        }

        return null;
    }

    private string? _executable;
    private RosemaryLauncher? _rosemaryLauncher;

    private static string? OverridePath =>
        Environment.GetEnvironmentVariable("FROSTSTRAP_ROSEMARY_PATH") is { Length: > 0 } path ? Path.GetFullPath(path) : null;

    private static string? FindOnPath()
    {
        foreach (string directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate = Path.Combine(directory, "rosemary");

            if (File.Exists(candidate))
                return candidate;
        }

        return null;
    }
}
