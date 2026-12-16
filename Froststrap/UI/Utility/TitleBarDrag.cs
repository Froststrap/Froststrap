// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Froststrap.UI.ViewModels;
using Windows.Win32;
using Windows.Win32.Foundation;
using WindowState = Avalonia.Controls.WindowState;

namespace Froststrap.UI.Utility;

internal static class TitleBarDrag
{
    private const uint WM_NCLBUTTONDBLCLK = 0x00A3;
    private const int HTCAPTION = 2;

    public static void HandlePointerPressed(Window? window, PointerPressedEventArgs e)
    {
        if (window is null || !e.GetCurrentPoint(window).Properties.IsLeftButtonPressed)
            return;

        if (e.Source is StyledElement source && source.FindLogicalAncestorOfType<Popup>() is not null)
            return;

        if (e.ClickCount == 2)
        {
            e.Handled = true;

            if (window.WindowState == WindowState.FullScreen)
                return;

            if (TryPerformSystemDoubleClick(window, e.GetPosition(window)))
                return;

            if (window.CanResize)
                window.WindowState = window.WindowState == WindowState.Maximized
                    ? WindowState.Normal
                    : WindowState.Maximized;

            return;
        }

        window.BeginMoveDrag(e);
    }

    private static bool TryPerformSystemDoubleClick(Window window, Point position)
    {
        if (GlobalViewModel.IsWindows)
            return PerformWindowsDoubleClick(window, position);

        if (GlobalViewModel.IsMacOS)
            return MacOSTitleBar.PerformDoubleClickAction(window);

        return false;
    }

    [SupportedOSPlatform("windows5.0")]
    private static bool PerformWindowsDoubleClick(Window window, Point position)
    {
        IntPtr handle = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (handle == IntPtr.Zero)
            return false;

        PixelPoint screenPoint = window.PointToScreen(position);
        nint lParam = unchecked((nint)(((screenPoint.Y & 0xFFFF) << 16) | (screenPoint.X & 0xFFFF)));

        PInvoke.ReleaseCapture();
        PInvoke.SendMessage(new HWND(handle), WM_NCLBUTTONDBLCLK, new WPARAM(HTCAPTION), new LPARAM(lParam));

        return true;
    }
}
