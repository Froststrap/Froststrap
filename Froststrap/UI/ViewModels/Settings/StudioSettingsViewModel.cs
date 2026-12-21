// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using CommunityToolkit.Mvvm.Input;
using System.Windows.Input;

namespace Froststrap.UI.ViewModels.Settings;

/// <summary>Studio deployment, Wine and Rosemary settings in one place.</summary>
internal sealed class StudioSettingsViewModel : ChannelViewModel
{
    public StudioSettingsViewModel() : base(loadPlayer: false, loadStudio: true)
    {
        EnvironmentVariables = new EnvEntryList(App.Settings.Prop.StudioEnvironmentVariables);
        RosemaryEnvironmentVariables = new EnvEntryList(
            App.Settings.Prop.StudioRosemaryEnvironmentVariables,
            RosemarySettings.ManagedEnvironmentVariables);
        OpenWineCfgCommand = new RelayCommand(OpenWineCfg);
        OpenRosemaryVersionManagementCommand = new RelayCommand(RosemarySettings.OpenVersionManagement);
    }

#pragma warning disable CA1822 // instance properties so compiled bindings can observe platform availability
    /// <summary>Wine and Rosemary are both Studio runtimes on Linux and FreeBSD, whichever one is selected.</summary>
    public bool LinuxStudioRuntimesSupported => GlobalViewModel.IsLinuxOrFreeBSD;
#pragma warning restore CA1822

    public static IReadOnlyList<LinuxStudioRuntime> LinuxStudioRuntimeOptions { get; } = Enum.GetValues<LinuxStudioRuntime>();

    public static LinuxStudioRuntime SelectedLinuxStudioRuntime
    {
        get => App.Settings.Prop.LinuxStudioRuntime;
        set
        {
            if (App.Settings.Prop.LinuxStudioRuntime == value)
                return;

            App.Settings.Prop.LinuxStudioRuntime = value;
            App.SyncClientRuntimes();
        }
    }

    public EnvEntryList EnvironmentVariables { get; }

    public EnvEntryList RosemaryEnvironmentVariables { get; }

    public ICommand OpenRosemaryVersionManagementCommand { get; }

    public bool RosemaryDisableVSync
    {
        get => RosemarySettings.GetDisableVSync(App.Settings.Prop.StudioRosemaryEnvironmentVariables);
        set
        {
            RosemarySettings.SetDisableVSync(App.Settings.Prop.StudioRosemaryEnvironmentVariables, value);
            OnPropertyChanged();
        }
    }

    public bool RosemaryServerDrawnWindowDecoration
    {
        get => RosemarySettings.GetServerDrawnWindowDecoration(App.Settings.Prop.StudioRosemaryEnvironmentVariables);
        set
        {
            RosemarySettings.SetServerDrawnWindowDecoration(App.Settings.Prop.StudioRosemaryEnvironmentVariables, value);
            OnPropertyChanged();
        }
    }

    public ICommand OpenWineCfgCommand { get; }

    private void OpenWineCfg()
    {
        string baseWineDir = Path.Combine(Paths.Base, "Wine");
        var wineMgr = new WineManager(baseWineDir);

        string wineBinary = Path.Combine(baseWineDir, "kombucha", "bin", "wine");
        if (!File.Exists(wineBinary))
        {
            _ = Frontend.ShowMessageBox(Strings.Menu_LinuxSettings_WineBinaryNotFound, MessageBoxImage.Error);
            return;
        }

        string winePrefix = wineMgr.PrefixDir;
        var psi = new ProcessStartInfo
        {
            FileName = wineBinary,
            Arguments = "winecfg",
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.EnvironmentVariables["WINEPREFIX"] = winePrefix;
        psi.EnvironmentVariables["WINEDLLOVERRIDES"] = "winemenubuilder.exe=d";

        try
        {
            Process.Start(psi);
        }
        catch (Exception ex)
        {
            _ = Frontend.ShowMessageBox(string.Format(CultureInfo.InvariantCulture, Strings.Menu_LinuxSettings_FailedToStartWineCfg, ex.Message), MessageBoxImage.Error);
        }
    }

    public static bool IsWineAvailable
    {
        get
        {
            // not tied to the selected runtime, so Wine can still be configured while Studio runs through Rosemary
            string baseWineDir = Clients.Launchers.WineLauncher.WineRoot;
            string wineBinary = Clients.Launchers.WineLauncher.WineExecutable;
            if (!File.Exists(wineBinary)) return false;

            var wineMgr = new WineManager(baseWineDir);
            string winePrefix = wineMgr.PrefixDir;
            return Directory.Exists(winePrefix);
        }
    }

    public IEnumerable<StudioRenderer> StudioRendererOptions { get; } = Enum.GetValues<StudioRenderer>();

    public static StudioRenderer SelectedStudioRenderer
    {
        get => App.Settings.Prop.StudioRenderer;
        set => App.Settings.Prop.StudioRenderer = value;
    }

    public static bool StudioGameMode
    {
        get => App.Settings.Prop.StudioGameMode;
        set => App.Settings.Prop.StudioGameMode = value;
    }

    public static bool StudioDebug
    {
        get => App.Settings.Prop.StudioDebug;
        set => App.Settings.Prop.StudioDebug = value;
    }

    public bool VirtualDesktopEnabled
    {
        get => !string.IsNullOrEmpty(App.Settings.Prop.StudioVirtualDesktop);
        set
        {
            if (!value)
                VirtualDesktopResolution = "";
            else if (string.IsNullOrEmpty(VirtualDesktopResolution))
                VirtualDesktopResolution = "1920x1080";
            OnPropertyChanged(nameof(VirtualDesktopEnabled));
            OnPropertyChanged(nameof(VirtualDesktopResolution));
        }
    }

    public static string VirtualDesktopResolution
    {
        get => App.Settings.Prop.StudioVirtualDesktop ?? string.Empty;
        set => App.Settings.Prop.StudioVirtualDesktop = value;
    }

    public static string StudioLauncher
    {
        get => App.Settings.Prop.StudioLauncher ?? string.Empty;
        set => App.Settings.Prop.StudioLauncher = value;
    }

    public static bool EnableWebView2
    {
        get => App.Settings.Prop.EnableWebView2;
        set => App.Settings.Prop.EnableWebView2 = value;
    }
}
