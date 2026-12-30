// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace Froststrap.UI.Elements.Overlay.Controls
{
    internal static class DockPopup
    {
        public static void Place(Popup popup, bool vertical, bool right, bool top, double gap)
        {
            popup.Placement = !vertical
                ? top ? PlacementMode.Bottom : PlacementMode.Top
                : right ? PlacementMode.Left : PlacementMode.Right;

            popup.HorizontalOffset = !vertical ? 0 : right ? -gap : gap;
            popup.VerticalOffset = vertical ? 0 : top ? gap : -gap;
        }
    }
}
