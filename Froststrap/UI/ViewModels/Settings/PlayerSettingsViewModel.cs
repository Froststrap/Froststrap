// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;

using Froststrap.Clients.Providers;
using Froststrap.Clients.Runtime;
using Froststrap.UI.Elements.Dialogs;
using Froststrap.UI.Elements.Settings;
using Froststrap.UI.ViewModels.Dialogs;

namespace Froststrap.UI.ViewModels.Settings;

/// <summary>Player deployment, Sober and Rosemary settings in one place.</summary>
internal sealed class PlayerSettingsViewModel : ChannelViewModel
{
    public PlayerSettingsViewModel() : base(loadPlayer: true, loadStudio: false)
    {
        if (SoberSupported)
            SoberSettingsSync.Shared.EnsureLoaded();

        EnvironmentVariables = new EnvEntryList(App.Settings.Prop.RosemaryEnvironmentVariables);
        OpenVersionManagementCommand = new RelayCommand(OpenVersionManagement);
    }

#pragma warning disable CA1822 // instance properties so compiled bindings can observe platform availability
    public bool SoberSupported => ClientEnvironment.SoberSupported;

    public bool RosemarySupported => GlobalViewModel.IsLinuxOrFreeBSD;
#pragma warning restore CA1822

    public bool SoberEnabled => SoberSupported && SoberSettingsSync.Shared.Loaded;

    private static SoberSettingsSync Settings => SoberSettingsSync.Shared;

    public static bool SoberAllowGamepadPermission
    {
        get => Settings.GetPreset("AllowGamepadPermission") == "true";
        set => Settings.SetPreset("AllowGamepadPermission", value);
    }

    public static bool SoberEnableGamemode
    {
        get => Settings.GetPreset("EnableGamemode") == "true";
        set => Settings.SetPreset("EnableGamemode", value);
    }

    public static bool SoberEnableHiDpi
    {
        get => Settings.GetPreset("EnableHiDpi") == "true";
        set => Settings.SetPreset("EnableHiDpi", value);
    }

    public static bool SoberTouchMode
    {
        get => Settings.GetPreset("TouchMode") == "on";
        set => Settings.SetPreset("TouchMode", value ? "on" : "off");
    }

    public static bool SoberUseConsoleExperience
    {
        get => Settings.GetPreset("UseConsoleExperience") == "true";
        set => Settings.SetPreset("UseConsoleExperience", value);
    }

    public static bool SoberUseOpengl
    {
        get => Settings.GetPreset("UseOpengl") == "true";
        set => Settings.SetPreset("UseOpengl", value);
    }

    public EnvEntryList EnvironmentVariables { get; }

    public ICommand OpenVersionManagementCommand { get; }

    private void OpenVersionManagement()
    {
        if (MainWindow.Instance is not { } owner)
            return;

        var dialog = new RosemaryVersionDialog
        {
            DataContext = new RosemaryVersionDialogViewModel()
        };

        _ = dialog.ShowDialog(owner);
    }

    /// <summary>ROSEMARY_SWAP_INTERVAL=-1 disables vsync; absent means the runtime default. On by default.</summary>
    public bool DisableVSync
    {
        get
        {
            var vars = App.Settings.Prop.RosemaryEnvironmentVariables;
            return !vars.TryGetValue("ROSEMARY_SWAP_INTERVAL", out var value) || value == "-1";
        }
        set
        {
            var vars = App.Settings.Prop.RosemaryEnvironmentVariables;
            if (value)
                vars["ROSEMARY_SWAP_INTERVAL"] = "-1";
            else
                vars.Remove("ROSEMARY_SWAP_INTERVAL");
            App.Settings.Save();
            OnPropertyChanged();
        }
    }

    /// <summary>ROSEMARY_DECORATIONS=server makes the compositor draw its own window decorations. Off by default.</summary>
    public bool ServerDrawnWindowDecoration
    {
        get => App.Settings.Prop.RosemaryEnvironmentVariables.TryGetValue("ROSEMARY_DECORATIONS", out var value) && value == "server";
        set
        {
            var vars = App.Settings.Prop.RosemaryEnvironmentVariables;
            if (value)
                vars["ROSEMARY_DECORATIONS"] = "server";
            else
                vars.Remove("ROSEMARY_DECORATIONS");
            App.Settings.Save();
            OnPropertyChanged();
        }
    }
}
