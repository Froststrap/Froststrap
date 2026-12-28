// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Froststrap.Integrations;

namespace Froststrap.UI.ViewModels.Settings;

/// <summary>Froststrap-wide settings that used to live on the Deployment page.</summary>
internal sealed class FroststrapSettingsViewModel() : ChannelViewModel(loadPlayer: false, loadStudio: false)
{
#if DEBUG
    public static bool IsDebugBuild => true;
#else
    public static bool IsDebugBuild => false;
#endif

    public static string LocalDocsUrl => ProjectInfo.LocalDocsUrl;

    public bool UseLocalDocs
    {
        get => App.Settings.Prop.UseLocalDocs;
        set
        {
            if (App.Settings.Prop.UseLocalDocs == value)
                return;

            App.Settings.Prop.UseLocalDocs = value;
            OnPropertyChanged(nameof(UseLocalDocs));
            NewsService.NotifySourceChanged();
        }
    }
}
