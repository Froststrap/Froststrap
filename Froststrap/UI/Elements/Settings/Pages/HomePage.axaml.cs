// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia.Controls;
using Froststrap.UI.Elements.Overlay.Controls;
using Froststrap.UI.ViewModels.Settings;
using System.ComponentModel;

namespace Froststrap.UI.Elements.Settings.Pages;

internal sealed partial class HomePage : UserControl
{
    private HomeViewModel? _viewModel;
    private GamePageView? _gamePage;

    public HomePage()
    {
        InitializeComponent();

        DataContextChanged += OnDataContextChanged;

        DetachedFromVisualTree += (_, _) =>
        {
            if (_viewModel is not null)
                _viewModel.PropertyChanged -= OnViewModelPropertyChanged;

            (DataContext as IDisposable)?.Dispose();
        };
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_viewModel is not null)
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;

        _viewModel = DataContext as HomeViewModel;

        if (_viewModel is not null)
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(HomeViewModel.IsGamePageOpen) || _viewModel is not { } vm)
            return;

        if (vm.IsGamePageOpen && vm.GamePageItem is { } item)
        {
            _gamePage ??= new GamePageView();
            _gamePage.Load(item, () => vm.CloseGamePageCommand.Execute(null));
            GamePageHost.Content = _gamePage;
        }
        else
        {
            GamePageHost.Content = null;
            _gamePage?.Unload();
        }
    }
}
