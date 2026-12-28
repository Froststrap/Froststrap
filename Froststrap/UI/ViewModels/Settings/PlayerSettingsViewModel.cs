// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;

using Froststrap.Clients.Providers;
using Froststrap.Clients.Runtime;

namespace Froststrap.UI.ViewModels.Settings;

/// <summary>Player deployment, Sober and Rosemary settings in one place.</summary>
internal sealed class PlayerSettingsViewModel : ChannelViewModel
{
    public PlayerSettingsViewModel() : base(loadPlayer: true, loadStudio: false)
    {
        if (SoberSupported)
            SoberSettingsSync.Shared.EnsureLoaded();

        EnvironmentVariables = new EnvEntryList(
            App.Settings.Prop.RosemaryEnvironmentVariables,
            RosemarySettings.ManagedEnvironmentVariables);
        OpenVersionManagementCommand = new RelayCommand(RosemarySettings.OpenVersionManagement);
    }

#pragma warning disable CA1822 // instance properties so compiled bindings can observe platform availability
    public bool SoberSupported => ClientEnvironment.SoberSupported;

    public bool RosemarySupported => GlobalViewModel.IsLinuxOrFreeBSD;
#pragma warning restore CA1822

    public bool SoberEnabled => SoberSupported && SoberSettingsSync.Shared.IsConfigured;

    public bool ShowSoberSettings => SoberSupported && ClientEnvironment.EffectivePlayerRuntime == LinuxPlayerRuntime.Sober;

    public bool ShowRosemarySettings => RosemarySupported && ClientEnvironment.EffectivePlayerRuntime == LinuxPlayerRuntime.Rosemary;

    protected override void OnPlayerRuntimeChanged()
    {
        base.OnPlayerRuntimeChanged();
        OnPropertyChanged(nameof(ShowSoberSettings));
        OnPropertyChanged(nameof(ShowRosemarySettings));
    }

    private static SoberSettingsSync Settings => SoberSettingsSync.Shared;

    public static bool SoberAllowGamepadPermission
    {
        get => Settings.Read(c => c.AllowGamepadPermission == true);
        set => Settings.Edit(c => c.AllowGamepadPermission = value);
    }

    public static bool SoberEnableGamemode
    {
        get => Settings.Read(c => c.EnableGamemode == true);
        set => Settings.Edit(c => c.EnableGamemode = value);
    }

    public static bool SoberEnableHiDpi
    {
        get => Settings.Read(c => c.EnableHiDpi == true);
        set => Settings.Edit(c => c.EnableHiDpi = value);
    }

    public static bool SoberTouchMode
    {
        get => Settings.Read(c => c.TouchMode == "on");
        set => Settings.Edit(c => c.TouchMode = value ? "on" : "off");
    }

    public static bool SoberUseConsoleExperience
    {
        get => Settings.Read(c => c.UseConsoleExperience == true);
        set => Settings.Edit(c => c.UseConsoleExperience = value);
    }

    public static bool SoberUseOpengl
    {
        get => Settings.Read(c => c.UseOpengl == true);
        set => Settings.Edit(c => c.UseOpengl = value);
    }

    public EnvEntryList EnvironmentVariables { get; }

    public ICommand OpenVersionManagementCommand { get; }

    public bool DisableVSync
    {
        get => RosemarySettings.GetDisableVSync(App.Settings.Prop.RosemaryEnvironmentVariables);
        set
        {
            RosemarySettings.SetDisableVSync(App.Settings.Prop.RosemaryEnvironmentVariables, value);
            OnPropertyChanged();
        }
    }

    public bool ServerDrawnWindowDecoration
    {
        get => RosemarySettings.GetServerDrawnWindowDecoration(App.Settings.Prop.RosemaryEnvironmentVariables);
        set
        {
            RosemarySettings.SetServerDrawnWindowDecoration(App.Settings.Prop.RosemaryEnvironmentVariables, value);
            OnPropertyChanged();
        }
    }
}
