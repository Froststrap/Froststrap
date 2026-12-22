// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

namespace Froststrap.Localisation
{
    /// <summary>Text that is re-read from the current language every time it's shown.</summary>
    public sealed class LocalizedText(Func<string> text)
    {
        public static readonly LocalizedText Empty = new(() => "");

        public override string ToString() => text();
    }
}
