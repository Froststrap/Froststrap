// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Froststrap.Integrations.ActivityWatcher;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

using Froststrap.Enums;
using Froststrap.Integrations.Overlay.Platform.Windows;
using Froststrap.Integrations.OverlayModules;
using Froststrap.Models.Overlay;
using Froststrap.UI.Elements.Overlay;

using System.Drawing;

using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Accessibility;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Froststrap.Integrations.Overlay.Platform
{
    internal sealed class WindowsOverlayHost : IOverlayHost
    {
        private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
        private const uint EVENT_SYSTEM_MINIMIZEEND = 0x0017;
        private const uint EVENT_SYSTEM_MINIMIZESTART = 0x0016;
        private const uint EVENT_OBJECT_DESTROY = 0x8001;
        private const uint EVENT_OBJECT_LOCATIONCHANGE = 0x800B;
        private const uint WINEVENT_OUTOFCONTEXT = 0x0000;

        private const int OBJID_WINDOW = 0;
        private const int CHILDID_SELF = 0;

        private const int ResolveTimeoutMs = 30_000;
        private const int ResolvePollMs = 500;

        public event EventHandler<OverlayBounds>? BoundsChanged;
        public event EventHandler<bool>? GameVisibilityChanged;
        public event EventHandler? WindowClosed;
        public event EventHandler<int>? HotkeyPressed;

        public RealtimeMessaging Messaging { get; } = new();
        public Watcher? ActivityWatcher { get; }
        public FriendPresence Friends { get; }
        public int ProcessId => (int)_robloxProcessId;

        private readonly uint _robloxProcessId;
        private HWND _robloxWindow;

        private WINEVENTPROC? _systemCallback;
        private WINEVENTPROC? _objectCallback;

        private UnhookWinEventSafeHandle? _systemHook;
        private UnhookWinEventSafeHandle? _objectHook;

        private readonly Dictionary<Window, WindowsWindow> _overlayWindows = [];

        private GameOverlay? _window;
        private OverlayBounds? _lastBounds;
        private bool _friendsWatched;
        private bool _disposed;

        public WindowsOverlayHost(int robloxProcessId, Watcher? activityWatcher)
        {
            _robloxProcessId = (uint)robloxProcessId;
            ActivityWatcher = activityWatcher;
            Friends = new FriendPresence(activityWatcher, Messaging);

            _robloxWindow = FindMainWindow(_robloxProcessId);
        }

        public void Start()
        {
            _ = StartAsync();
        }

        public void WatchFriendsForPanel()
        {
            if (_friendsWatched || _disposed)
                return;

            _friendsWatched = true;

            Friends.Start();
        }

        private async Task StartAsync()
        {
            if (_robloxWindow == HWND.Null)
                _robloxWindow = await WaitForWindowAsync();

            if (_disposed)
                return;

            if (_robloxWindow == HWND.Null)
            {
                App.Logger.Warn($"No window found for process {_robloxProcessId}, not starting overlay");
                return;
            }

            App.Logger.Info($"Attaching to window {(IntPtr)_robloxWindow}");

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_disposed)
                    return;

                _window = new GameOverlay(this);
                _window.PrepareHidden();

                OverlaySearchBarService.Start(this);
                KeyOverlayService.Start(this);

                _systemCallback = new WINEVENTPROC(OnSystemEvent);
                _objectCallback = new WINEVENTPROC(OnObjectEvent);

                _systemHook = PInvoke.SetWinEventHook(
                    EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_MINIMIZEEND,
                    null, _systemCallback, _robloxProcessId, 0, WINEVENT_OUTOFCONTEXT);

                _objectHook = PInvoke.SetWinEventHook(
                    EVENT_OBJECT_DESTROY, EVENT_OBJECT_LOCATIONCHANGE,
                    null, _objectCallback, _robloxProcessId, 0, WINEVENT_OUTOFCONTEXT);
            });

            if (_disposed)
                return;

            SyncBounds();
            await Messaging.ConnectToUserhubAsync();
        }

        private async Task<HWND> WaitForWindowAsync()
        {
            int elapsed = 0;

            while (!_disposed && elapsed < ResolveTimeoutMs)
            {
                HWND hwnd = FindMainWindow(_robloxProcessId);
                if (hwnd != HWND.Null)
                    return hwnd;

                await Task.Delay(ResolvePollMs);
                elapsed += ResolvePollMs;
            }

            return HWND.Null;
        }

        private static HWND FindMainWindow(uint processId)
        {
            HWND found = HWND.Null;

            BOOL Callback(HWND hWnd, LPARAM lParam)
            {
                PInvoke.GetWindowThreadProcessId(hWnd, out uint pid);

                if (pid != processId)
                    return true;

                if (!PInvoke.IsWindowVisible(hWnd))
                    return true;

                if (!PInvoke.GetClientRect(hWnd, out RECT rect))
                    return true;

                if (rect.right - rect.left <= 0 || rect.bottom - rect.top <= 0)
                    return true;

                found = hWnd;
                return false;
            }

            PInvoke.EnumWindows(Callback, 0);
            return found;
        }

        public void SyncBounds()
        {
            OverlayBounds bounds = GetBounds();
            _lastBounds = bounds;

            OverlaySearchBarService.SetGameBounds(bounds);

            Dispatcher.UIThread.Post(() => BoundsChanged?.Invoke(this, bounds));
        }

        public bool IsGameMinimised() => _robloxWindow != HWND.Null && PInvoke.IsIconic(_robloxWindow);

        public bool IsGameForeground() => _robloxWindow != HWND.Null && PInvoke.GetForegroundWindow() == _robloxWindow;

        public void FocusGame()
        {
            if (_robloxWindow != HWND.Null)
                PInvoke.SetForegroundWindow(_robloxWindow);
        }

        private OverlayBounds GetBounds()
        {
            if (_robloxWindow == HWND.Null)
                return new OverlayBounds(default, false);

            if (!PInvoke.GetClientRect(_robloxWindow, out RECT client))
                return new OverlayBounds(default, false);

            Point origin = new(client.left, client.top);

            if (!PInvoke.ClientToScreen(_robloxWindow, ref origin))
                return new OverlayBounds(default, false);

            var bounds = new Avalonia.Rect(
                origin.X,
                origin.Y,
                Math.Max(client.right - client.left, 0),
                Math.Max(client.bottom - client.top, 0));

            return new OverlayBounds(bounds, PInvoke.IsZoomed(_robloxWindow));
        }

        public IKeyOverlayInput? CreateKeyInput(SoftKeyProfile profile) =>
            new WindowsKeyOverlayInput((int)_robloxProcessId, profile);

        public bool UsesSeparatePinnedWindows => false;

        public void PrepareGameWindow(Window window) => PrepareOverlayWindow(window, WindowsWindow.WindowKind.Game);
        public void PrepareKeyOverlayWindow(Window window) => PrepareOverlayWindow(window, WindowsWindow.WindowKind.KeyOverlay);
        public void PrepareSearchBarWindow(Window window) => PrepareOverlayWindow(window, WindowsWindow.WindowKind.SearchBar);
        public void PreparePinnedPanelWindow(Window window) { }

        private void PrepareOverlayWindow(Window window, WindowsWindow.WindowKind kind)
        {
            if (_disposed || _overlayWindows.ContainsKey(window))
                return;

            var state = new WindowsWindow(window, OnHotkeyPressed);

            if (!state.Attach(kind))
            {
                state.Release();
                return;
            }

            _overlayWindows[window] = state;
        }

        public void ReleaseOverlayWindow(Window window)
        {
            if (_overlayWindows.Remove(window, out WindowsWindow? state))
                state.Release();
        }

        public void SetWindowCloaked(Window window, bool cloaked)
        {
            if (_overlayWindows.TryGetValue(window, out WindowsWindow? state))
                state.SetCloaked(cloaked);
        }

        public void SetClickThrough(Window window, bool clickThrough)
        {
            if (_overlayWindows.TryGetValue(window, out WindowsWindow? state))
                state.SetClickThrough(clickThrough);
        }

        public void SetOverlayRegion(Window window, IReadOnlyList<OverlayRegion> regions)
        {
            if (_overlayWindows.TryGetValue(window, out WindowsWindow? state))
                state.SetRegion(regions);
        }

        public void ClearOverlayRegion(Window window)
        {
            if (_overlayWindows.TryGetValue(window, out WindowsWindow? state))
                state.ClearRegion();
        }

        public void ClipOverlayToGame(Window window, OverlayRegion gameClip)
        {
            if (_overlayWindows.TryGetValue(window, out WindowsWindow? state))
                state.ClipToGame(gameClip, _robloxWindow, _robloxProcessId);
        }

        public bool IsWindowForeground(Window window) =>
            _overlayWindows.TryGetValue(window, out WindowsWindow? state) && state.IsForeground();

        public bool IsOwnProcessForeground() => WindowsWindow.IsOwnProcessForeground();

        public void RaiseOverlayWindow(Window window)
        {
            if (_overlayWindows.TryGetValue(window, out WindowsWindow? state))
                state.Raise();
        }

        public bool RegisterHotkey(
            Window window,
            int id,
            KeyModifiers modifiers,
            Key key,
            KeyModifiers defaultModifiers,
            Key defaultKey,
            string description)
        {
            return _overlayWindows.TryGetValue(window, out WindowsWindow? state)
                && state.RegisterHotkey(id, modifiers, key, defaultModifiers, defaultKey, description);
        }

        public void UnregisterHotkey(Window window, int id)
        {
            if (_overlayWindows.TryGetValue(window, out WindowsWindow? state))
                state.UnregisterHotkey(id);
        }

        private void OnHotkeyPressed(int id) => HotkeyPressed?.Invoke(this, id);

        private void OnSystemEvent(HWINEVENTHOOK hook, uint iEvent, HWND hWnd, int idObject, int idChild, uint thread, uint time)
        {
            if (hWnd != _robloxWindow)
                return;

            switch (iEvent)
            {
                case EVENT_SYSTEM_MINIMIZESTART:
                    Dispatcher.UIThread.Post(() => GameVisibilityChanged?.Invoke(this, false));
                    break;

                case EVENT_SYSTEM_MINIMIZEEND:
                    Dispatcher.UIThread.Post(() => GameVisibilityChanged?.Invoke(this, true));
                    SyncBounds();
                    break;

                case EVENT_SYSTEM_FOREGROUND:
                    Dispatcher.UIThread.Post(() => _window?.Reanchor());
                    break;
            }
        }

        private void OnObjectEvent(HWINEVENTHOOK hook, uint iEvent, HWND hWnd, int idObject, int idChild, uint thread, uint time)
        {
            if (hWnd != _robloxWindow || idObject != OBJID_WINDOW || idChild != CHILDID_SELF)
                return;

            if (iEvent == EVENT_OBJECT_DESTROY)
            {
                App.Logger.Info("Game window went away");
                Dispatcher.UIThread.Post(() => WindowClosed?.Invoke(this, EventArgs.Empty));
                return;
            }

            try
            {
                PublishBounds();
            }
            catch (Exception ex)
            {
                App.Logger.Error("Failed to track the game window");
                App.Logger.Error(ex);
            }
        }

        private void PublishBounds()
        {
            OverlayBounds bounds = GetBounds();

            if (bounds == _lastBounds)
                return;

            _lastBounds = bounds;
            OverlaySearchBarService.SetGameBounds(bounds);
            BoundsChanged?.Invoke(this, bounds);
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;

            OverlaySearchBarService.Stop();
            KeyOverlayService.Stop();

            _systemHook?.Dispose();
            _objectHook?.Dispose();
            _systemHook = null;
            _objectHook = null;
            _systemCallback = null;
            _objectCallback = null;

            foreach (WindowsWindow state in _overlayWindows.Values)
                state.Release();

            _overlayWindows.Clear();

            Dispatcher.UIThread.Post(() =>
            {
                _window?.Close();
                _window = null;
            });

            Friends.Dispose();

            _ = Messaging.DisposeAsync().AsTask();
            GC.SuppressFinalize(this);
        }
    }
}