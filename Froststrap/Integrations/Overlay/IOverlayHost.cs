// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Froststrap.Integrations.ActivityWatcher;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

using Froststrap.Enums;
using Froststrap.Integrations.OverlayModules;
using Froststrap.Models.Overlay;

namespace Froststrap.Integrations.Overlay
{
    internal interface IOverlayHost : IDisposable
    {
        event EventHandler<OverlayBounds>? BoundsChanged;
        event EventHandler<bool>? GameVisibilityChanged;
        event EventHandler? WindowClosed;
        event EventHandler<int>? HotkeyPressed;

        RealtimeMessaging Messaging { get; }
        Watcher? ActivityWatcher { get; }
        FriendPresence Friends { get; }
        int ProcessId { get; }

        void Start();
        void SyncBounds();
        bool IsGameMinimised();
        bool IsGameForeground();
        void FocusGame();
        void WatchFriendsForPanel();

        IKeyOverlayInput? CreateKeyInput(SoftKeyProfile profile);

        bool UsesSeparatePinnedWindows { get; }

        void PrepareGameWindow(Window window);
        void PrepareKeyOverlayWindow(Window window);
        void PrepareSearchBarWindow(Window window);
        void PreparePinnedPanelWindow(Window window);
        void ReleaseOverlayWindow(Window window);

        void SetWindowCloaked(Window window, bool cloaked);
        void SetClickThrough(Window window, bool clickThrough);
        void SetOverlayRegion(Window window, IReadOnlyList<OverlayRegion> regions);
        void ClearOverlayRegion(Window window);
        void ClipOverlayToGame(Window window, OverlayRegion gameClip);

        bool IsWindowForeground(Window window);
        bool IsOwnProcessForeground();
        void RaiseOverlayWindow(Window window);

        bool CanDetectFocus => true;

        bool UsesRenderedSurfaces => false;

        bool IsRenderedVisible(Window window) => window.IsVisible;

        void ShowRendered(Window window) => window.Show();

        void HideRendered(Window window) => window.Hide();

        void FocusRendered(Window window) => window.Activate();

        Size MeasureRendered(Window window) => new(window.Width, window.Height);

        bool RegisterHotkey(
            Window window,
            int id,
            KeyModifiers modifiers,
            Key key,
            KeyModifiers defaultModifiers,
            Key defaultKey,
            string description);

        void UnregisterHotkey(Window window, int id);
    }
}