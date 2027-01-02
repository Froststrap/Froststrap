// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Froststrap.UI.ViewModels;

namespace Froststrap.UI.Elements;

internal sealed partial class SearchDialog : UserControl
{
    private SearchBarViewModel? _viewModel;

    public event EventHandler? Dismissed;

    public SearchDialog()
    {
        InitializeComponent();
    }

    public SearchDialog(SearchBarViewModel viewModel) : this()
    {
        Subscribe(viewModel);
    }

    public void Subscribe(SearchBarViewModel viewModel)
    {
        _viewModel = viewModel;
        DataContext = viewModel;
        viewModel.SearchResultSelected += OnSearchResultSelected;
    }

    public void Unsubscribe()
    {
        if (_viewModel != null)
            _viewModel.SearchResultSelected -= OnSearchResultSelected;
        _viewModel = null;
    }

    public void Show()
    {
        IsVisible = true;

        Dispatcher.UIThread.Post(Search.FocusInput, DispatcherPriority.Input);
    }

    public void Hide()
    {
        IsVisible = false;
        _viewModel?.Clear();
    }

    private void OnSearchResultSelected(object? sender, SearchBarItem item)
    {
        Dismissed?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Dismissed?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);

        if (e.Handled)
            return;

        switch (e.Key)
        {
            case Key.Up:
                _viewModel?.MoveSelection(-1);
                e.Handled = true;
                break;

            case Key.Down:
                _viewModel?.MoveSelection(1);
                e.Handled = true;
                break;

            case Key.Enter:
                _viewModel?.OpenSelected();
                e.Handled = true;
                break;
        }
    }

    private void ScrimPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ReferenceEquals(e.Source, Scrim))
            Dismissed?.Invoke(this, EventArgs.Empty);

        e.Handled = true;
    }

    private void ResultTapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as StyledElement)?.DataContext is SearchBarItem item)
            _viewModel?.Open(item);
    }
}
