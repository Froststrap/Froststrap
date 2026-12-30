// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia.Interactivity;
using Froststrap.Services;
using Froststrap.UI.ViewModels.Dialogs;

namespace Froststrap.UI.Elements.Dialogs;

internal sealed partial class RevokeDeviceDialog : Base.AvaloniaWindow
{
    public RevokeDeviceDialog()
    {
        InitializeComponent();
    }

    public RevokeDeviceDialog(CloudDeviceResponse device, Func<CancellationToken, Task> revokeAction) : this()
    {
        DataContext = new RevokeDeviceDialogViewModel(result => Close(result), device, revokeAction);
        Closing += (_, e) =>
        {
            if (DataContext is RevokeDeviceDialogViewModel viewModel && viewModel.IsProcessing)
                e.Cancel = true;
        };
        Closed += (_, _) =>
        {
            (DataContext as IDisposable)?.Dispose();
            DataContext = null;
        };
        Opened += (_, _) => Focus();
    }

    private async void OnRevokeClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is RevokeDeviceDialogViewModel viewModel)
            await viewModel.RevokeAsync();
    }

    private void OnCancelClicked(object? sender, RoutedEventArgs e)
        => (DataContext as RevokeDeviceDialogViewModel)?.Cancel();
}
