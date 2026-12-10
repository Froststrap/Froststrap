// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Froststrap.Clients.Contracts;

namespace Froststrap.UI.ViewModels.Settings;

/// <summary>Sober's own launch options, read from and written to Sober's config through the Player's settings sync.</summary>
internal sealed class SoberSettingsViewModel : NotifyPropertyChangedViewModel
{
    private static ISettingsSync? Settings => App.Clients.Player.SettingsSync;

    public static bool SoberEnabled => Settings?.Loaded == true;

    public static bool SoberAllowGamepadPermission
    {
        get => Settings?.GetPreset("AllowGamepadPermission") == "true";
        set => Settings?.SetPreset("AllowGamepadPermission", value);
    }

    public static bool SoberEnableGamemode
    {
        get => Settings?.GetPreset("EnableGamemode") == "true";
        set => Settings?.SetPreset("EnableGamemode", value);
    }

    public static bool SoberEnableHiDpi
    {
        get => Settings?.GetPreset("EnableHiDpi") == "true";
        set => Settings?.SetPreset("EnableHiDpi", value);
    }

    public static bool SoberTouchMode
    {
        get => Settings?.GetPreset("TouchMode") == "on";
        set => Settings?.SetPreset("TouchMode", value ? "on" : "off");
    }

    public static bool SoberUseConsoleExperience
    {
        get => Settings?.GetPreset("UseConsoleExperience") == "true";
        set => Settings?.SetPreset("UseConsoleExperience", value);
    }

    public static bool SoberUseOpengl
    {
        get => Settings?.GetPreset("UseOpengl") == "true";
        set => Settings?.SetPreset("UseOpengl", value);
    }
}
