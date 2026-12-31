// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia.Data;
using System;
using Avalonia.Controls;
using Froststrap.Integrations;
using Froststrap.Integrations.ActivityWatcher;
using Froststrap.UI.ViewModels.Overlay.Controls;

namespace Froststrap.UI.Elements.Overlay.Controls
{
    internal sealed partial class BadgeTracker : UserControl
    {
        private BadgeTrackerViewModel? _viewModel;

        public event EventHandler<Badge>? BadgeEarned;

        public BadgeTracker()
        {
            SetValue(DataContextProperty, null, BindingPriority.Style);

            InitializeComponent();
        }

        public void Attach(Watcher? activityWatcher)
        {
            if (_viewModel is not null)
                _viewModel.BadgeEarned -= OnBadgeEarned;

            _viewModel = new BadgeTrackerViewModel(activityWatcher);
            _viewModel.BadgeEarned += OnBadgeEarned;

            DataContext = _viewModel;

            _ = _viewModel.LoadAsync();
        }

        private void OnBadgeEarned(object? sender, Badge badge) => BadgeEarned?.Invoke(this, badge);
    }
}