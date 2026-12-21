// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia;
using Avalonia.Controls;

namespace Froststrap.UI.Elements.Dialogs;

internal sealed partial class RosemaryVersionDialog : Base.AvaloniaWindow
{
    public RosemaryVersionDialog()
    {
        InitializeComponent();
    }

    private void OnCloseClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => Close();
}
