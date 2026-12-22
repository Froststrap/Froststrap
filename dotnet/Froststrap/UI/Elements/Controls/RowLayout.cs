// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia.Data.Converters;

namespace Froststrap.UI.Elements.Controls
{
    internal static class RowLayout
    {
        public const double HeaderDescriptionGap = 3;

        public static readonly IValueConverter SpanForDescription =
            new FuncValueConverter<string?, int>(description => string.IsNullOrEmpty(description) ? 1 : 2);
    }
}
