// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia.Threading;
using Froststrap.Integrations;
using Froststrap.UI.ViewModels.ContextMenu;

namespace Froststrap.UI.Elements.ContextMenu;

internal sealed partial class ServerInformation : Base.AvaloniaWindow
{
    private readonly ServerInformationViewModel _viewModel;
    private bool _closed;

    public ServerInformation()
    {
        InitializeComponent();
        _viewModel = new ServerInformationViewModel();
        DataContext = _viewModel;
    }

    public ServerInformation(Session session) : this()
    {
        if (session?.ActivityWatcher is Integrations.ActivityWatcher.Watcher aw)
        {
            _viewModel.SetWatcher(aw);
            Integrations.ActivityWatcher.Events.OnGameJoin += OnGameJoin;
            Integrations.ActivityWatcher.Events.OnGameLeave += OnGameLeave;
            Integrations.ActivityWatcher.Events.ShowNotif += OnShowNotif;

            if (aw.InGame)
            {
                _viewModel.UpdateData(aw.Data);
                _viewModel.RefreshLocation();
                _viewModel.RefreshUptime();
            }
        }
    }

    private void OnGameJoin(object? sender, EventArgs e)
    {
        if (sender is not Integrations.ActivityWatcher.Watcher aw)
            return;

        ActivityData data = aw.Data;

        Dispatcher.UIThread.Post(() =>
        {
            if (_closed)
                return;

            _viewModel.UpdateData(data);
            _viewModel.RefreshLocation();
            _viewModel.RefreshUptime();
        });
    }

    private void OnGameLeave(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() => _viewModel.ClearData());
    }

    private void OnShowNotif(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            _viewModel.RefreshUptime();
            _viewModel.RefreshLocation();
        });
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;

        Integrations.ActivityWatcher.Events.OnGameJoin -= OnGameJoin;
        Integrations.ActivityWatcher.Events.OnGameLeave -= OnGameLeave;
        Integrations.ActivityWatcher.Events.ShowNotif -= OnShowNotif;

        _viewModel.StopUptimeUpdates();
        base.OnClosed(e);
    }
}
