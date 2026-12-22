// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia.Controls;

namespace Froststrap.UI.Elements.Settings.Pages;

internal sealed partial class StudioSettingsPage : UserControl
{
    public StudioSettingsPage()
    {
        InitializeComponent();

        MainWindow.OnShown(this, () => App.FrostRPC?.SetPage("Studio Settings"));
    }
}
