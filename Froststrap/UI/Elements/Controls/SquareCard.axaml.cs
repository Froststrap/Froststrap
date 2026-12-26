// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia;
using Avalonia.Controls.Primitives;
using Avalonia.Metadata;

namespace Froststrap.UI.Elements.Controls
{
    internal sealed partial class SquareCard : TemplatedControl
    {
        [GeneratedStyledProperty]
        public partial string Header { get; set; }

        [GeneratedStyledProperty]
        public partial string Description { get; set; }

        [Content]
        [GeneratedStyledProperty]
        public partial object InnerContent { get; set; }
    }
}