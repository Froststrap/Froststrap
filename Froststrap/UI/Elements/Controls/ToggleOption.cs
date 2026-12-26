// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;

namespace Froststrap.UI.Elements.Controls
{
    internal sealed partial class ToggleOption : OptionControl
    {
        private readonly ToggleSwitch _toggle = new();

        [GeneratedStyledProperty(DefaultBindingMode = BindingMode.TwoWay)]
        public partial bool IsChecked { get; set; }

        protected override Type StyleKeyOverride => typeof(OptionControl);

        public ToggleOption()
        {
            _toggle.IsCheckedChanged += (_, _) => IsChecked = _toggle.IsChecked == true;
            InnerContent = _toggle;
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);

            if (change.Property == IsCheckedProperty)
                _toggle.IsChecked = IsChecked;
        }
    }
}
