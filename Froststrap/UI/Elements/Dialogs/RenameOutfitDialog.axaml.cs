// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia.Interactivity;

namespace Froststrap.UI.Elements.Dialogs;

internal sealed partial class RenameOutfitDialog : Base.AvaloniaWindow
{
    public RenameOutfitDialog()
    {
        InitializeComponent();
        Opened += (_, _) => NameBox.Focus();
    }

    public RenameOutfitDialog(string name) : this()
    {
        NameBox.Text = name;
    }

    private void OnOkClicked(object? sender, RoutedEventArgs e) => Close(NameBox.Text?.Trim() ?? "");

    private void OnCancelClicked(object? sender, RoutedEventArgs e) => Close(null);
}
