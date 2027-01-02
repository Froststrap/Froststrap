// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Froststrap.UI.ViewModels.Settings;

namespace Froststrap.UI.Elements.Dialogs;

internal sealed partial class OutfitPickerDialog : Base.AvaloniaWindow
{
    protected override bool ApplyTopPadding => false;

    public OutfitPickerDialog()
    {
        InitializeComponent();
    }

    public OutfitPickerDialog(AppearanceViewModel viewModel) : this()
    {
        DataContext = viewModel;
    }

    private void OnCloseClicked(object? sender, RoutedEventArgs e) => Close();

    private void OnCardClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: AutoOutfitOption option } && DataContext is AppearanceViewModel viewModel)
            viewModel.SelectedAutoOutfit = option;
    }

    private async void OnRenameClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: AutoOutfitOption option } || DataContext is not AppearanceViewModel viewModel)
            return;

        string? name = await new RenameOutfitDialog(option.Name).ShowDialog<string?>(this);

        if (name is not null)
            await viewModel.RenameOutfitAsync(option, name);
    }

    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginMoveDrag(e);
    }
}
