// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Froststrap.Clients.Contracts;

namespace Froststrap.UI.ViewModels.Settings;

/// <summary>Sober's own launch options, read from and written to Sober's config through the Player's settings sync.</summary>
internal sealed class SoberSettingsViewModel : NotifyPropertyChangedViewModel, IDisposable
{
    private bool _disposed;

    public SoberSettingsViewModel()
    {
        App.PlayerRuntimeChanged += OnPlayerRuntimeChanged;
    }

    private static ISettingsSync? Settings => App.Clients.Player.SettingsSync;

#pragma warning disable CA1822 // instance property so compiled bindings can observe runtime changes
    public bool SoberEnabled => Settings?.Loaded == true;
#pragma warning restore CA1822

    private void OnPlayerRuntimeChanged()
    {
        if (_disposed)
            return;

        OnPropertyChanged(nameof(SoberEnabled));
        OnPropertyChanged(nameof(SoberAllowGamepadPermission));
        OnPropertyChanged(nameof(SoberEnableGamemode));
        OnPropertyChanged(nameof(SoberEnableHiDpi));
        OnPropertyChanged(nameof(SoberTouchMode));
        OnPropertyChanged(nameof(SoberUseConsoleExperience));
        OnPropertyChanged(nameof(SoberUseOpengl));
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        App.PlayerRuntimeChanged -= OnPlayerRuntimeChanged;
    }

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
