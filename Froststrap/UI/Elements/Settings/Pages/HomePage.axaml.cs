// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia;
using Avalonia.Controls;
using Froststrap.UI.Elements.Overlay.Controls;
using Froststrap.UI.ViewModels.Settings;
using System.ComponentModel;

namespace Froststrap.UI.Elements.Settings.Pages;

internal sealed partial class HomePage : UserControl
{
    private HomeViewModel? _viewModel;
    private GamePageView? _gamePage;
    private Window? _window;

    public HomePage()
    {
        InitializeComponent();

        DataContextChanged += OnDataContextChanged;

        AttachedToVisualTree += (_, _) =>
        {
            _window = TopLevel.GetTopLevel(this) as Window;

            if (_window is not null)
                _window.PropertyChanged += OnWindowPropertyChanged;

            UpdateFriendsPolling();
        };

        DetachedFromVisualTree += (_, _) =>
        {
            if (_window is not null)
                _window.PropertyChanged -= OnWindowPropertyChanged;

            _window = null;

            if (_viewModel is not null)
                _viewModel.PropertyChanged -= OnViewModelPropertyChanged;

            (DataContext as IDisposable)?.Dispose();
        };
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == IsVisibleProperty)
            UpdateFriendsPolling();
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == WindowBase.IsActiveProperty)
            UpdateFriendsPolling();
    }

    private void UpdateFriendsPolling() =>
        _viewModel?.SetFriendsPolling(IsVisible && _window?.IsActive == true);

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_viewModel is not null)
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;

        _viewModel = DataContext as HomeViewModel;

        if (_viewModel is not null)
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;

        UpdateFriendsPolling();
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
