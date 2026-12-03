// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Froststrap.Models.APIs.Config;
using Froststrap.UI.ViewModels.Settings.Mods;

namespace Froststrap.UI.Elements.Settings.Pages.Mods
{
    internal sealed partial class CommunityModsPage : UserControl
    {
        public CommunityModsPage()
        {
            InitializeComponent();
            AttachedToVisualTree += (_, _) => { if (!MainWindow.IsStagingPages) App.FrostRPC?.SetPage("Community Mods"); };
            DetachedFromVisualTree += (_, _) => (DataContext as CommunityModsViewModel)?.ReleaseThumbnails();
        }

        private void OnCardViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
        {
            if (sender is not Control { DataContext: CommunityMod mod } card || mod.Thumbnail != null)
                return;

            var lookahead = e.EffectiveViewport.Inflate(new Thickness(0, card.Bounds.Height));
            if (lookahead.Width > 0 && lookahead.Intersects(new Rect(card.Bounds.Size)))
                _ = mod.LoadThumbnailAsync();
        }
    }
}
