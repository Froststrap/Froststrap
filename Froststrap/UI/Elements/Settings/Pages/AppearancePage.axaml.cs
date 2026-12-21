// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia.Controls;
using Froststrap.Models.APIs.Roblox;
using Froststrap.UI.ViewModels.Settings;

namespace Froststrap.UI.Elements.Settings.Pages;

internal sealed partial class AppearancePage : UserControl
{
    public AppearancePage()
    {
        InitializeComponent();

        MainWindow.OnShown(this, () => App.FrostRPC?.SetPage("Appearance"));

        AvatarGameSearchBox.SelectionChanged += OnGameSearchSelectionChanged;
        AvatarGameSearchBox.ItemSelector = (_, item) => item is OmniSearchContent result ? result.Name ?? string.Empty : string.Empty;
    }

    private void OnGameSearchSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (DataContext is AppearanceViewModel vm &&
            e.AddedItems.Count > 0 &&
            e.AddedItems[0] is OmniSearchContent selected)
        {
            vm.SelectGameResult(selected);
        }
    }
}
