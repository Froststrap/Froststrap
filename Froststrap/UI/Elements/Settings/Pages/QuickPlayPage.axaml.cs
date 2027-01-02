// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using Froststrap.UI.Elements.Overlay.Controls;
using Froststrap.UI.ViewModels.Settings;
using System.ComponentModel;

namespace Froststrap.UI.Elements.Settings.Pages
{
    internal sealed partial class QuickPlayPage : UserControl
    {
        private QuickPlayViewModel? _viewModel;
        private GamePageView? _gamePage;
        private Popup? _searchDropDownPopup;

        public QuickPlayPage()
        {
            InitializeComponent();
            MainWindow.OnShown(this, () => App.FrostRPC?.SetPage("Quick Play"));

            GameSearchAutoCompleteBox.SelectionChanged += OnGameSearchSelectionChanged;
            DataContextChanged += OnDataContextChanged;
            GameSearchAutoCompleteBox.ItemSelector = (_, item) => item is OmniSearchContent result ? result.Name ?? string.Empty : string.Empty;
            GameSearchAutoCompleteBox.TemplateApplied += OnGameSearchTemplateApplied;
            GameSearchAutoCompleteBox.SizeChanged += OnGameSearchSizeChanged;
        }

        private void OnDataContextChanged(object? sender, EventArgs e)
        {
            if (_viewModel is not null)
                _viewModel.PropertyChanged -= OnViewModelPropertyChanged;

            _viewModel = DataContext as QuickPlayViewModel;

            if (_viewModel is not null)
                _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }

        private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(QuickPlayViewModel.IsGamePageOpen) || _viewModel is not { } vm)
                return;

            if (vm.IsGamePageOpen && vm.GamePageItem is { } item)
            {
                _gamePage ??= new GamePageView();
                _gamePage.Load(item, () => vm.CloseGamePageCommand.Execute(null), vm.InvalidateFavorites);
                GamePageHost.Content = _gamePage;
            }
            else
            {
                GamePageHost.Content = null;
                _gamePage?.Unload();
            }
        }

        private void OnGameSearchTemplateApplied(object? sender, TemplateAppliedEventArgs e)
        {
            _searchDropDownPopup = GameSearchAutoCompleteBox
                .GetVisualDescendants()
                .OfType<Popup>()
                .FirstOrDefault();

            _searchDropDownPopup?.Opened += OnSearchDropDownOpened;
        }

        private void OnSearchDropDownOpened(object? sender, EventArgs e)
            => ApplySearchDropDownWidth();

        private void OnGameSearchSizeChanged(object? sender, SizeChangedEventArgs e)
        {
            if (_searchDropDownPopup is { IsOpen: true })
                ApplySearchDropDownWidth();
        }

        private void ApplySearchDropDownWidth()
        {
            if (_searchDropDownPopup?.Child is not Control child) return;

            double targetWidth = GameSearchAutoCompleteBox.Bounds.Width;
            if (targetWidth > 0)
                child.Width = targetWidth;
        }

        private void OnGameSearchSelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (DataContext is QuickPlayViewModel vm &&
                e.AddedItems.Count > 0 &&
                e.AddedItems[0] is OmniSearchContent selected)
            {
                vm.SelectSearchResult(selected);
            }
        }
    }
}
