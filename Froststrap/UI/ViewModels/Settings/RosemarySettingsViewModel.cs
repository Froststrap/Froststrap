// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;

using Froststrap.Clients.Runtimes;
using Froststrap.UI.Elements.Dialogs;
using Froststrap.UI.Elements.Settings;
using Froststrap.UI.ViewModels.Dialogs;

namespace Froststrap.UI.ViewModels.Settings;

/// <summary>Settings for the Rosemary player runtime. They only take effect while it's the selected Linux player runtime.</summary>
internal sealed class RosemarySettingsViewModel : NotifyPropertyChangedViewModel, IDisposable
{
    private bool _disposed;

    public RosemarySettingsViewModel()
    {
        EnvironmentVariables = new EnvEntryList(App.Settings.Prop.RosemaryEnvironmentVariables);

        OpenVersionManagementCommand = new RelayCommand(OpenVersionManagement);
        App.PlayerRuntimeChanged += OnPlayerRuntimeChanged;
    }

    /// <summary>False when another runtime is picked on the Deployment page, so the page can say these settings are unused.</summary>
#pragma warning disable CA1822 // instance property so compiled bindings can observe runtime changes
    public bool RosemarySelected => Clients.Runtime.ClientEnvironment.EffectivePlayerRuntime == LinuxPlayerRuntime.Rosemary;
#pragma warning restore CA1822

    private void OnPlayerRuntimeChanged()
    {
        if (_disposed)
            return;

        OnPropertyChanged(nameof(RosemarySelected));
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        App.PlayerRuntimeChanged -= OnPlayerRuntimeChanged;
    }

    public EnvEntryList EnvironmentVariables { get; }

    public string SelectedRosemaryVersion
    {
        get => string.IsNullOrWhiteSpace(App.Settings.Prop.RosemaryVersionTag)
            ? Strings.Common_Latest
            : App.Settings.Prop.RosemaryVersionTag;
        set
        {
            App.Settings.Prop.RosemaryVersionTag = value == Strings.Common_Latest ? string.Empty : value ?? string.Empty;
            App.Settings.Save();
            OnPropertyChanged();
        }
    }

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
