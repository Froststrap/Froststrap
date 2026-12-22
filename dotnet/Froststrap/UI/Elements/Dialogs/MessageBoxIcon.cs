// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia.Controls;
using LucideAvalonia;
using LucideAvalonia.Enum;

namespace Froststrap.UI.Elements.Dialogs
{
    internal static class MessageBoxIcon
    {
        public static void Apply(Lucide icon, MessageBoxImage image)
        {
            (LucideIconNames name, string brushKey) = image switch
            {
                MessageBoxImage.Error => (LucideIconNames.CircleX, "SystemFillColorCriticalBrush"),
                MessageBoxImage.Warning => (LucideIconNames.TriangleAlert, "SystemFillColorCautionBrush"),
                MessageBoxImage.Question => (LucideIconNames.CircleQuestionMark, "AccentFillColorDefaultBrush"),
                MessageBoxImage.Information => (LucideIconNames.Info, "AccentFillColorDefaultBrush"),
                _ => (default, "")
            };

            if (brushKey.Length == 0)
            {
                icon.IsVisible = false;
                return;
            }

            icon.Icon = name;
            icon.Bind(Lucide.StrokeBrushProperty, icon.GetResourceObservable(brushKey));
        }
    }
}
