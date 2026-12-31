// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia.Data;
using Avalonia;
using Avalonia.Controls;
using Froststrap.Integrations;
using Froststrap.Integrations.ActivityWatcher;
using Froststrap.UI.ViewModels.Overlay.Controls;

namespace Froststrap.UI.Elements.Overlay.Controls
{
    internal sealed partial class GameHistory : UserControl
    {
        private GameHistoryViewModel? _viewModel;

        public GameHistory()
        {
            SetValue(DataContextProperty, null, BindingPriority.Style);

            InitializeComponent();

            PropertyChanged += OnSelfPropertyChanged;
        }

        public void Attach(Watcher? activityWatcher)
        {
            _viewModel?.SetVisible(false);

            _viewModel = new GameHistoryViewModel(activityWatcher);
            DataContext = _viewModel;

            _viewModel.SetVisible(IsEffectivelyVisible);
        }

        private void OnSelfPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property.Name == nameof(IsEffectivelyVisible))
                _viewModel?.SetVisible(IsEffectivelyVisible);
        }
    }
}