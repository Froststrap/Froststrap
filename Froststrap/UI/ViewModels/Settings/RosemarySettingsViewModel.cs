// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.Collections.ObjectModel;

using Froststrap.Clients.Runtimes;

namespace Froststrap.UI.ViewModels.Settings;

/// <summary>Settings for the Rosemary player runtime. They only take effect while it's the selected Linux player runtime.</summary>
internal sealed class RosemarySettingsViewModel : NotifyPropertyChangedViewModel
{
    public RosemarySettingsViewModel()
    {
        EnvironmentVariables = new EnvEntryList(App.Settings.Prop.RosemaryEnvironmentVariables);

        RosemaryVersionOptions.Add(Strings.Common_Latest);
        if (SelectedRosemaryVersion != Strings.Common_Latest)
            RosemaryVersionOptions.Add(SelectedRosemaryVersion);

        _ = LoadRosemaryVersionsAsync();
    }

    /// <summary>False when another runtime is picked on the Deployment page, so the page can say these settings are unused.</summary>
    public static bool RosemarySelected => Clients.Runtime.ClientEnvironment.EffectivePlayerRuntime == LinuxPlayerRuntime.Rosemary;

    public EnvEntryList EnvironmentVariables { get; }

    public ObservableCollection<string> RosemaryVersionOptions { get; } = [];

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

    private async Task LoadRosemaryVersionsAsync()
    {
        List<string> tags;

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            tags = await RosemaryClient.GetStableVersionsAsync(timeout.Token);
        }
        catch (Exception ex)
        {
            App.Logger.Warn($"Could not load Rosemary versions: {ex.Message}");
            return;
        }

        string selected = SelectedRosemaryVersion;

        foreach (string tag in tags)
        {
            if (!RosemaryVersionOptions.Contains(tag))
                RosemaryVersionOptions.Add(tag);
        }

        if (!RosemaryVersionOptions.Contains(selected))
            RosemaryVersionOptions.Add(selected);
    }
}
