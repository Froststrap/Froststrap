// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace Froststrap.UI.Elements.Controls
{
    internal sealed partial class SearchPanel : ContentControl
    {
        private TextBox? _input;

        [GeneratedStyledProperty(DefaultValue = "")]
        public partial string Query { get; set; }

        [GeneratedStyledProperty]
        public partial string? PlaceholderText { get; set; }

        [GeneratedStyledProperty]
        public partial string? ActionText { get; set; }

        protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
        {
            base.OnApplyTemplate(e);

            _input = e.NameScope.Find<TextBox>("PART_Input");
        }

        public void FocusInput()
        {
            ApplyTemplate();

            _input?.Focus();
            _input?.SelectAll();
        }
    }
}
