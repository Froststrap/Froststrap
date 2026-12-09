// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia.Controls;
using Froststrap.UI.ViewModels.Settings.Mods;

namespace Froststrap.UI.Elements.Settings.Pages.Mods
{
    internal sealed partial class ModGeneratorPage : UserControl
    {
        public ModGeneratorPage()
        {
            InitializeComponent();
            AttachedToVisualTree += (_, _) => { if (!MainWindow.IsStagingPages) App.FrostRPC?.SetPage("Mod Generator"); };

            // the settings window caches this page, so only hold the glyph previews while it's on screen
            Loaded += (_, _) => (DataContext as ModGeneratorViewModel)?.ActivatePreview();
            Unloaded += (_, _) => (DataContext as ModGeneratorViewModel)?.ReleasePreview();
        }
    }
}
