// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Froststrap.Models.APIs.Config;
using Froststrap.UI.ViewModels.Settings.Mods;

namespace Froststrap.UI.Elements.Settings.Pages.Mods
{
    internal sealed partial class CommunityModsPage : UserControl
    {
        private static readonly TimeSpan ThumbnailReleaseDelay = TimeSpan.FromSeconds(30);

        private readonly DispatcherTimer releaseTimer = new() { Interval = ThumbnailReleaseDelay };

        public CommunityModsPage()
        {
            InitializeComponent();

            releaseTimer.Tick += (_, _) =>
            {
                releaseTimer.Stop();
                (DataContext as CommunityModsViewModel)?.ReleaseThumbnails();
            };

            AttachedToVisualTree += (_, _) =>
            {
                releaseTimer.Stop();
                if (!MainWindow.IsStagingPages) App.FrostRPC?.SetPage("Community Mods");
            };
            DetachedFromVisualTree += (_, _) => releaseTimer.Start();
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
