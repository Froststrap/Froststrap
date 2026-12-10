// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.Formats.Tar;
using System.IO.Compression;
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

    /// <summary>The managed FreeBSD install: the tarball is unpacked here as a whole.</summary>
    private readonly string _managedDirectory = Path.Combine(environment.DataRoot, "Rosemary", "freebsd");

    private readonly string _managedPath = IsFreeBSD
        ? Path.Combine(environment.DataRoot, "Rosemary", "freebsd", "Rosemary", "bin", "rosemary")
        : Path.Combine(environment.DataRoot, "Rosemary", "rosemary.AppImage");

    private string? _executable;

    private RosemaryLauncher? _rosemaryLauncher;

    private static string? OverridePath =>
        Environment.GetEnvironmentVariable("FROSTSTRAP_ROSEMARY_PATH") is { Length: > 0 } path ? Path.GetFullPath(path) : null;

    public override IClientLauncher Launcher => _rosemaryLauncher ??= new RosemaryLauncher(() => _executable ?? OverridePath ?? FindExisting());

    public override string LaunchLabel => Strings.Common_Rosemary;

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

        _executable = File.Exists(_managedPath) ? await UpdateManagedAsync(reporter) : FindOnPath() ?? await UpdateManagedAsync(reporter);

        return _executable is null
            ? new InstallResult { Error = Strings.Rosemary_DownloadFailed }
            : new InstallResult { Success = true };
    }

    public override Task FinalizeInstallAsync(string versionDirectory)
    {
        PrepareBundle(versionDirectory);
        return Task.CompletedTask;
    }

    private string? FindExisting() => File.Exists(_managedPath) ? _managedPath : FindOnPath();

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

    private async Task<string?> UpdateManagedAsync(IInstallReporter reporter)
    {
        string? existing = File.Exists(_managedPath) ? _managedPath : null;
        string tag = App.Settings.Prop.RosemaryVersionTag?.Trim() ?? string.Empty;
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
            App.Logger.Warn($"Could not check for Rosemary updates: {ex.Message}");
            return existing;
        }

        if (release is null)
            return existing;

        if (existing is not null && string.Equals(App.State.Prop.RosemaryVersion, release.TagName, StringComparison.Ordinal))
        {
            App.Logger.Info($"Rosemary {release.TagName} is up to date");
            return existing;
        }

        var download = release.Assets?.FirstOrDefault(asset => asset.Name.EndsWith(AssetSuffix, StringComparison.Ordinal));
        var checksums = (IsFreeBSD ? release.Assets?.FirstOrDefault(asset => asset.Name == $"{ChecksumsAssetName}.{ArchName}-freebsd") : null)
            ?? release.Assets?.FirstOrDefault(asset => asset.Name == ChecksumsAssetName);

        if (download is null || checksums is null)
        {
            App.Logger.Warn($"Rosemary {release.TagName} has no *{AssetSuffix} or {ChecksumsAssetName}");
            return existing;
        }

        string temporary = (IsFreeBSD ? _managedDirectory : _managedPath) + ".tmp";

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(temporary)!);

            reporter.SetStatus(Strings.Bootstrapper_Status_DownloadingRosemary);
            await reporter.DownloadAsync(download.BrowserDownloadUrl, temporary);

            string expected = ExpectedHash(await App.HttpClient.GetStringAsync(new Uri(checksums.BrowserDownloadUrl)), download.Name)
                ?? throw new InvalidOperationException($"{checksums.Name} has no entry for {download.Name}");

            string actual;
            await using (var stream = File.OpenRead(temporary))
                actual = Convert.ToHexString(await SHA256.HashDataAsync(stream));

            if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new ChecksumFailedException($"{download.Name} does not match {checksums.Name} (expected {expected}, got {actual})");

            if (IsFreeBSD)
                await ExtractManagedAsync(temporary);
            else
            {
                File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                    | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                File.Move(temporary, _managedPath, true);
            }

            if (!File.Exists(_managedPath))
                throw new FileNotFoundException($"{download.Name} has no Rosemary/bin/rosemary", _managedPath);

            App.State.Prop.RosemaryVersion = release.TagName;
            App.State.Save();

            App.Logger.Info($"Installed Rosemary {release.TagName} to {_managedPath}");
            return _managedPath;
        }
        catch (Exception ex)
        {
            App.Logger.Error(ex, "Failed to download Rosemary");
            return existing;
        }
        finally
        {
            reporter.ClearProgress();

            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private async Task ExtractManagedAsync(string archive)
    {
        string staging = _managedDirectory + ".new";

        if (Directory.Exists(staging))
            Directory.Delete(staging, true);
        Directory.CreateDirectory(staging);

        await using (var file = File.OpenRead(archive))
        await using (var gzip = new GZipStream(file, CompressionMode.Decompress))
            await TarFile.ExtractToDirectoryAsync(gzip, staging, overwriteFiles: true);

        if (Directory.Exists(_managedDirectory))
            Directory.Delete(_managedDirectory, true);
        Directory.Move(staging, _managedDirectory);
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
}
