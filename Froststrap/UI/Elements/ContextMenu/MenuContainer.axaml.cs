// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Froststrap.Integrations;
#if OVERLAY
using Froststrap.Integrations.OverlayModules;
#endif
using Froststrap.UI.Localisation;
using Froststrap.UI.ViewModels;

namespace Froststrap.UI.Elements.ContextMenu
{
    internal sealed partial class MenuContainer : Base.AvaloniaWindow
    {
        private readonly Session? session;
        private Integrations.ActivityWatcher.Watcher? ActivityWatcher => session?.ActivityWatcher;

        private ServerInformation? _serverInformationWindow;
        private ServerHistory? _gameHistoryWindow;

        private readonly Stopwatch _totalPlaytimeStopwatch = new();
        private readonly TimeSpan _accumulatedTotalPlaytime = TimeSpan.Zero;

        private DispatcherTimer? _playtimeTimer;
        private DateTime? _studioPlaceJoinTime;

        private NativeMenuItem? VersionMenuItem;
        private NativeMenuItem? PlaytimeMenuItem;
        private NativeMenuItem? RichPresenceMenuItem;
        private NativeMenuItem? SoftkeyMenuItem;
        private NativeMenuItem? KeyOverlayMenuItem;
        private NativeMenuItem? InviteDeeplinkMenuItem;
        private NativeMenuItem? AutoJoinRegionMenuItem;
        private NativeMenuItem? ServerDetailsMenuItem;
        private NativeMenuItem? GameHistoryMenuItem;
        private NativeMenuItem? CloseRobloxMenuItem;

        public MenuContainer()
        {
            InitializeComponent();
            MapNativeMenuItems();

            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            }

            this.Closing += (s, e) =>
            {
                e.Cancel = true;
                this.Hide();
            };
        }

        private void MapNativeMenuItems()
        {
            var menu = NativeMenu.GetMenu(this);
            if (menu == null) return;
            var items = menu.Items.OfType<NativeMenuItem>().ToList();

            VersionMenuItem = items.ElementAtOrDefault(0);
            PlaytimeMenuItem = items.ElementAtOrDefault(1);
            RichPresenceMenuItem = items.ElementAtOrDefault(3);
            SoftkeyMenuItem = items.ElementAtOrDefault(4);
            KeyOverlayMenuItem = items.ElementAtOrDefault(5);
            InviteDeeplinkMenuItem = items.ElementAtOrDefault(6);
            AutoJoinRegionMenuItem = items.ElementAtOrDefault(7);
            ServerDetailsMenuItem = items.ElementAtOrDefault(8);
            GameHistoryMenuItem = items.ElementAtOrDefault(9);
            CloseRobloxMenuItem = items.ElementAtOrDefault(12);
        }

        public MenuContainer(Session session) : this()
        {
            this.session = session;

#if OVERLAY
            KeyOverlayService.SessionEnabledChanged += KeyOverlayService_SessionEnabledChanged;
#endif

            if (ActivityWatcher is not null)
            {
                Integrations.ActivityWatcher.Events.OnGameJoin += ActivityWatcher_OnGameJoin;
                Integrations.ActivityWatcher.Events.OnGameLeave += ActivityWatcher_OnGameLeave;
                Integrations.ActivityWatcher.Events.OnStudioPlaceOpened += ActivityWatcher_OnStudioPlaceOpened;
                Integrations.ActivityWatcher.Events.OnStudioPlaceClosed += ActivityWatcher_OnStudioPlaceClosed;

                Dispatcher.UIThread.Post(() =>
                {
                    if (ActivityWatcher.InRobloxStudio)
                    {
                        InviteDeeplinkMenuItem?.SetValue(MenuItem.IsVisibleProperty, false);
                        ServerDetailsMenuItem?.SetValue(MenuItem.IsVisibleProperty, false);
                        GameHistoryMenuItem?.SetValue(MenuItem.IsVisibleProperty, false);
                        AutoJoinRegionMenuItem?.SetValue(MenuItem.IsVisibleProperty, false);
                        SoftkeyMenuItem?.SetValue(MenuItem.IsVisibleProperty, false);
                        KeyOverlayMenuItem?.SetValue(MenuItem.IsVisibleProperty, false);
                        CloseRobloxMenuItem?.Bind(MenuItem.HeaderProperty, TrExtension.Binding(nameof(Strings.Menu_ContextMenu_CloseStudio)));

                        if (App.Settings.Prop.PlaytimeCounter)
                        {
                            StartTotalPlaytimeTimer();
                            PlaytimeMenuItem?.SetValue(MenuItem.IsVisibleProperty, true);
                            if (ActivityWatcher.InStudioPlace) _studioPlaceJoinTime = DateTime.Now;
                        }
                    }
                    else
                    {
                        if (App.Settings.Prop.PlaytimeCounter) StartTotalPlaytimeTimer();

#if OVERLAY
                        GameHistoryMenuItem?.SetValue(MenuItem.IsVisibleProperty, App.Settings.Prop.ShowGameHistoryMenu && session?.Overlay is not null);
#else
                        GameHistoryMenuItem?.SetValue(MenuItem.IsVisibleProperty, false);
#endif

                        SoftkeyMenuItem?.IsVisible = App.Settings.Prop.SoftKeyEnabled && session?.Softkey != null && GlobalViewModel.IsWindows;
                        SoftkeyMenuItem?.IsChecked = true;

#if OVERLAY
                        KeyOverlayMenuItem?.IsVisible = App.Settings.Prop.KeyOverlayEnabled && session?.Overlay is not null;
                        KeyOverlayMenuItem?.IsChecked = KeyOverlayService.SessionEnabled;
#else
                        KeyOverlayMenuItem?.IsVisible = false;
#endif
                    }

                    if (RichPresenceMenuItem != null)
                    {
                        RichPresenceMenuItem.IsVisible = (session?.PlayerRichPresence is not null || session?.StudioRichPresence is not null);

                        session?.PlayerRichPresence?.SetVisibility(RichPresenceMenuItem.IsChecked);
                        session?.StudioRichPresence?.SetVisibility(RichPresenceMenuItem.IsChecked);
                    }

                    VersionMenuItem?.SetValue(NativeMenuItem.HeaderProperty, $"{ProjectInfo.Name} {App.Version}");
                });
            }
        }

        private void StartTotalPlaytimeTimer()
        {
            _totalPlaytimeStopwatch.Start();
            _playtimeTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Normal, PlaytimeTimer_Tick);
            _playtimeTimer.Start();
        }

        private void PlaytimeTimer_Tick(object? sender, EventArgs e)
        {
            TimeSpan total = _accumulatedTotalPlaytime + _totalPlaytimeStopwatch.Elapsed;
            if (ActivityWatcher == null || PlaytimeMenuItem == null) return;

            string statusText;
            if (ActivityWatcher.InStudioPlace && _studioPlaceJoinTime.HasValue)
                statusText = $"{Strings.Common_Total}: {FormatTimeSpan(total)} | {Strings.Common_Studio}: {FormatTimeSpan(DateTime.Now - _studioPlaceJoinTime.Value)}";
            else if (ActivityWatcher.InGame)
                statusText = $"{Strings.Common_Total}: {FormatTimeSpan(total)} | {Strings.Common_Game}: {FormatTimeSpan(DateTime.Now - ActivityWatcher.Data.TimeJoined)}";
            else
                statusText = $"{Strings.Common_Total}: {FormatTimeSpan(total)}";

            PlaytimeMenuItem.Header = statusText;
        }

        private static string FormatTimeSpan(TimeSpan ts) =>
            ts.TotalHours >= 1 ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}" : $"{ts.Minutes}:{ts.Seconds:D2}";

        public async void ShowServerInformationWindow()
        {
            if (_serverInformationWindow is null)
            {
                _serverInformationWindow = new(session!);
                _serverInformationWindow.Closed += (_, _) => _serverInformationWindow = null;
            }

            if (!_serverInformationWindow.IsVisible) _serverInformationWindow.Show();
            else _serverInformationWindow.Activate();
        }

        private void ActivityWatcher_OnGameJoin(object? sender, EventArgs e)
        {
            bool canInvite = ActivityWatcher?.Data.ServerType != ServerType.Reserved;

            Dispatcher.UIThread.Post(() =>
            {
                if (canInvite)
                    InviteDeeplinkMenuItem?.SetValue(MenuItem.IsVisibleProperty, true);
                ServerDetailsMenuItem?.SetValue(MenuItem.IsVisibleProperty, true);
                AutoJoinRegionMenuItem?.SetValue(MenuItem.IsVisibleProperty, true);
            });
        }

        private void ActivityWatcher_OnGameLeave(object? sender, EventArgs e) =>
            Dispatcher.UIThread.Post(() =>
            {
                InviteDeeplinkMenuItem?.SetValue(MenuItem.IsVisibleProperty, false);
                ServerDetailsMenuItem?.SetValue(MenuItem.IsVisibleProperty, false);
                AutoJoinRegionMenuItem?.SetValue(MenuItem.IsVisibleProperty, false);
            });

        protected override void OnClosed(EventArgs e)
        {
            Integrations.ActivityWatcher.Events.OnGameJoin -= ActivityWatcher_OnGameJoin;
            Integrations.ActivityWatcher.Events.OnGameLeave -= ActivityWatcher_OnGameLeave;
            Integrations.ActivityWatcher.Events.OnStudioPlaceOpened -= ActivityWatcher_OnStudioPlaceOpened;
            Integrations.ActivityWatcher.Events.OnStudioPlaceClosed -= ActivityWatcher_OnStudioPlaceClosed;
            base.OnClosed(e);
        }

        private void ActivityWatcher_OnStudioPlaceOpened(object? sender, EventArgs e) => _studioPlaceJoinTime = DateTime.Now;
        private void ActivityWatcher_OnStudioPlaceClosed(object? sender, EventArgs e) => _studioPlaceJoinTime = null;

        private void CloseSessionMenuItem_Click(object? sender, EventArgs e) => 
            Dispatcher.UIThread.Post(() => session?.Dispose());

        private void RichPresenceMenuItem_Click(object? sender, EventArgs e)
        {
            if (sender is NativeMenuItem item)
            {
                bool isChecked = item.IsChecked;

                Dispatcher.UIThread.Post(() =>
                {
                    session?.PlayerRichPresence?.SetVisibility(isChecked);
                    session?.StudioRichPresence?.SetVisibility(isChecked);
                });
            }
        }

        private void SoftkeyMenuItem_Click(object? sender, EventArgs e)
        {
            if (sender is NativeMenuItem item)
            {
                Dispatcher.UIThread.Post(() => session?.Softkey?.SetEnabled(item.IsChecked));
            }
        }

        private void KeyOverlayMenuItem_Click(object? sender, EventArgs e)
        {
#if OVERLAY
            if (sender is NativeMenuItem item)
                Dispatcher.UIThread.Post(() => KeyOverlayService.SetSessionEnabled(item.IsChecked));
#endif
        }

#if OVERLAY
        private void KeyOverlayService_SessionEnabledChanged(object? sender, bool enabled) =>
            Dispatcher.UIThread.Post(() =>
            {
                if (KeyOverlayMenuItem is not null)
                    KeyOverlayMenuItem.IsChecked = enabled;
            });
#endif

        private async void InviteDeeplinkMenuItem_Click(object? sender, EventArgs e)
        {
            string deeplink = ActivityWatcher?.Data?.GetInviteDeeplink(true, DeeplinkType.RobloxProtocol)
                               ?? Strings.Menu_ContextMenu_NoData;

            // On Linux, NativeMenu runs outside Avalonia's visual tree, so get TopLevel from main window
            var topLevel = Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
                ? TopLevel.GetTopLevel(desktop.MainWindow)
                : TopLevel.GetTopLevel(this);

            if (topLevel?.Clipboard is IClipboard clipboard)
            {
                await clipboard.SetTextAsync(deeplink);
            }
        }

        private void ServerDetailsMenuItem_Click(object? sender, EventArgs e) => 
            Dispatcher.UIThread.Post(() => ShowServerInformationWindow());
        private void CloseRobloxMenuItem_Click(object? sender, EventArgs e) => 
            Dispatcher.UIThread.Post(() => session?.KillRobloxProcess());

        private void OpenSettingsMenuItem_Click(object? sender, EventArgs e) => 
            Dispatcher.UIThread.Post(() => LaunchHandler.LaunchSettings());

        private void JoinLastServerMenuItem_Click(object? sender, EventArgs e)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (ActivityWatcher is null) return;
                if (_gameHistoryWindow is null)
                {
                    _gameHistoryWindow = new(ActivityWatcher);
                    _gameHistoryWindow.Closed += (_, _) => _gameHistoryWindow = null;
                }
                if (!_gameHistoryWindow.IsVisible) _gameHistoryWindow.Show();
                else _gameHistoryWindow.Activate();
            });
        }

        private async void AutoJoinRegionMenuItem_Click(object? sender, EventArgs e)
        {
            if (ActivityWatcher is null) return;

            Backend.NativeNotify.SendMessage(
                "Searching for server",
                "Looking for the best server in your region...",
                5
            );

            using var fetcher = new RobloxServerFetcher();
            await fetcher.JoinBestServerAsync(
                ActivityWatcher.Data.PlaceId,
                showConfirmation: true
            );
        }
    }
}
