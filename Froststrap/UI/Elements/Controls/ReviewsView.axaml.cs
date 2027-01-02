// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia.Controls;
using Avalonia.Input;
using Froststrap.UI.ViewModels.Dialogs;

namespace Froststrap.UI.Elements.Controls;

internal sealed partial class ReviewsView : UserControl
{
    public ReviewsView()
    {
        InitializeComponent();
    }

    private void DraftKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            return;

        if (DataContext is RoReviewsViewModel viewModel && viewModel.SubmitCommand.CanExecute(null))
        {
            e.Handled = true;
            viewModel.SubmitCommand.Execute(null);
        }
    }
}
