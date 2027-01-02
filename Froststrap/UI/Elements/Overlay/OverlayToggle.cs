// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System;
using System.Collections.Generic;
using System.Text;

namespace Froststrap.UI.Elements.Overlay
{
    internal enum OverlayToggleAction
    {
        Hide,
        Present,
        Ignore
    }

    internal static class OverlayToggle
    {
        private static object? _openOverlay;

        /// <summary>
        /// Marks an overlay as the open one. Only one can be open at a time, so this fails while another is.
        /// Panels left pinned on screen and the key overlay don't count.
        /// </summary>
        public static bool TryOpen(object overlay)
        {
            if (_openOverlay is not null && _openOverlay != overlay)
            {
                App.Logger.Info($"Not opening {overlay.GetType().Name}, {_openOverlay.GetType().Name} is already open");
                return false;
            }

            _openOverlay = overlay;
            return true;
        }

        public static void Closed(object overlay)
        {
            if (_openOverlay == overlay)
                _openOverlay = null;
        }

        public static OverlayToggleAction Decide(bool visible, bool inFront, bool gameMinimised)
        {
            if (visible && (inFront || gameMinimised))
                return OverlayToggleAction.Hide;

            if (gameMinimised)
                return OverlayToggleAction.Ignore;

            return OverlayToggleAction.Present;
        }
    }
}
