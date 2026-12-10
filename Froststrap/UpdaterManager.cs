// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

// Testing the updater without it reaching out to GitHub.
//
// The updater only works with a Velopack-managed build- checked with `UpdateManager.IsInstalled`,
// this means `dotnet run` can't actually utilise it.
// To test:
//   1. Install the Velopack CLI via: dotnet tool install -g vpk
//   2. dotnet publish an older version with -p:AppVersion=<old> into publish/<old>
//   3. vpk pack it into Releases/old (--outputDir Releases/old). This is the build
//      you'll run, kept apart so it isn't overwritten by the newer version
//   4. dotnet publish a newer version into publish/<new> and vpk pack it into
//      Releases (--outputDir Releases). This is the update feed
//   5. Run the old installer/build with FROSTSTRAP_UPDATE_SOURCE set to the absolute
//      path of the Releases folder, e.g. in Command Prompt:
//
//      set FROSTSTRAP_UPDATE_SOURCE=C:\path\to\Releases
//      Releases\old\<old installer>.exe
//
//      Or in Bash/Zsh:
//
//      FROSTSTRAP_UPDATE_SOURCE="/path/to/Releases" ./Releases/old/<old installer/AppImage>
//
//   6. Click "Check for Updates" in Deployment settings
//
// Testing a failed update: the updater shows no dialogs of its own. When applying fails it records why and restarts
// this version, and VelopackApp passes that to RecordFailedUpdate, which Froststrap then shows in a message box.
// Set FROSTSTRAP_TEST_UPDATE_FAILURE=1 to trip a failure on startup (see TripTestUpdateFailure):
//   - in an installed build, the real updater is run on a corrupt package, so it fails for real and restarts
//     Froststrap, which then reports it (the variable is inherited, but a recorded failure stops it re-tripping)
//   - in a dev build (no updater), the failure is only faked, to check the dialog

using Velopack;
using Velopack.Locators;
using Velopack.Sources;

namespace Froststrap;

internal sealed class UpdaterManager(bool includePrerelease = false)
{
    // Maybe will change to our own API backend at some point in the future
    private const string UpdateRepository = "https://github.com/Froststrap/packages";

    private readonly UpdateManager manager = CreateManager(includePrerelease);

    private static UpdateManager CreateManager(bool includePrerelease)
    {
        // Dev testing only: point the updater at a local folder of vpk output instead of GitHub
        string? devSource = Environment.GetEnvironmentVariable("FROSTSTRAP_UPDATE_SOURCE");

        if (!string.IsNullOrWhiteSpace(devSource))
            return new UpdateManager(devSource);

        return new UpdateManager(
            new GithubSource(UpdateRepository, null, includePrerelease)
        );
    }

    /// <summary>
    /// Velopack only has locators for Windows, macOS and Linux; anywhere else (e.g. FreeBSD) creating one throws
    /// PlatformNotSupportedException, so nothing Velopack-related may run there.
    /// </summary>
    public static bool IsSupported => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || OperatingSystem.IsLinux();

    public bool IsInstalled => manager.IsInstalled;

    // CI builds (e.g. 0.0.2-ci.106) must never update themselves, otherwise they jump straight to the latest release
    public static bool IsCiBuild => App.Version.Contains("-ci.", StringComparison.OrdinalIgnoreCase);

    public UpdateInfo? LastUpdate { get; private set; }

    public async Task<UpdateInfo?> CheckForUpdatesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        UpdateInfo? update = await manager.CheckForUpdatesAsync();

        LastUpdate = update;

        return update;
    }

    public async Task DownloadUpdatesAsync(
        UpdateInfo update,
        Action<int>? progress = null,
        CancellationToken cancellationToken = default
    ) => await manager.DownloadUpdatesAsync(
        update,
        progress,
        cancellationToken
    );

    public void ApplyUpdatesAndRestart(UpdateInfo update) => manager.ApplyUpdatesAndRestart(update);

    /// <summary>
    /// Why the last update failed to apply, if it did. Set by VelopackApp on the first start after the failure.
    /// </summary>
    public static UpdateFailure? LastFailure { get; private set; }

    public static void RecordFailedUpdate(UpdateFailure failure) => LastFailure = failure;

    public static async Task ShowLastFailureAsync()
    {
        if (LastFailure is not { } failure)
            return;

        App.Logger.Error($"The last update ({failure.Version?.ToString() ?? "unknown version"}) failed to apply: {failure.Message}");

        string message = failure.Version is { } version
            ? string.Format(CultureInfo.CurrentCulture, Strings.Menu_Deployment_UpdateFailed_Message, version, App.Version, failure.Message)
            : string.Format(CultureInfo.CurrentCulture, Strings.Menu_Deployment_UpdateFailed_MessageNoVersion, App.Version, failure.Message);

        await Frontend.ShowMessageBox(message, MessageBoxImage.Error);
    }

    public static bool TestUpdateFailureRequested => Environment.GetEnvironmentVariable("FROSTSTRAP_TEST_UPDATE_FAILURE") == "1";

    /// <summary>
    /// Makes an update fail on purpose (see the comment at the top of this file). In an installed build this exits
    /// the app, like any applied update.
    /// </summary>
    public void TripTestUpdateFailure()
    {
        IVelopackLocator locator = VelopackLocator.Current;

        if (!IsInstalled || locator.PackagesDir is null || locator.AppId is null || locator.CurrentlyInstalledVersion is null)
        {
            App.Logger.Warn("FROSTSTRAP_TEST_UPDATE_FAILURE: not an installed build, faking the update failure");
            RecordFailedUpdate(new UpdateFailure(SemanticVersion.Parse("999.0.0"),
                "Error applying package: simulated failure (FROSTSTRAP_TEST_UPDATE_FAILURE)"));
            return;
        }

        SemanticVersion current = locator.CurrentlyInstalledVersion;
        var version = new SemanticVersion(current.Major, current.Minor, current.Patch + 1, "update-failure-test");
        var asset = new VelopackAsset
        {
            PackageId = locator.AppId,
            Version = version,
            Type = VelopackAssetType.Full,
            FileName = $"{locator.AppId}-{version}-full.nupkg",
        };

        // not a zip: the updater fails to load it before touching the install, deletes it, and restarts this version
        string package = Path.Combine(locator.PackagesDir, asset.FileName);
        Directory.CreateDirectory(locator.PackagesDir);
        File.WriteAllText(package, "FROSTSTRAP_TEST_UPDATE_FAILURE: this is not a valid package");

        App.Logger.Warn($"FROSTSTRAP_TEST_UPDATE_FAILURE: applying a corrupt package ({package}) to trip a real update failure");
        manager.ApplyUpdatesAndRestart(asset);
    }
}
