// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using LucideAvalonia.Enum;

namespace Froststrap.UI.Elements.Controls
{
    internal sealed class CardAction : Button
    {
        public static readonly StyledProperty<string> HeaderProperty =
            AvaloniaProperty.Register<CardAction, string>(nameof(Header));

        public static readonly StyledProperty<string> DescriptionProperty =
            AvaloniaProperty.Register<CardAction, string>(nameof(Description));

        public static readonly StyledProperty<LucideIconNames> IconProperty =
            AvaloniaProperty.Register<CardAction, LucideIconNames>(nameof(Icon));

        public static readonly StyledProperty<double> IconSizeProperty =
            AvaloniaProperty.Register<CardAction, double>(nameof(IconSize), 24);

        public string Header
        {
            get => GetValue(HeaderProperty);
            set => SetValue(HeaderProperty, value);
        }

        public string Description
        {
            get => GetValue(DescriptionProperty);
            set => SetValue(DescriptionProperty, value);
        }

        public LucideIconNames Icon
        {
            get => GetValue(IconProperty);
            set => SetValue(IconProperty, value);
        }

        public double IconSize
        {
            get => GetValue(IconSizeProperty);
            set => SetValue(IconSizeProperty, value);
        }

        private Grid? _layout;
        private Control? _icon;
        private MarkdownTextBlock? _description;

        protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
        {
            base.OnApplyTemplate(e);

            _layout = e.NameScope.Find<Grid>("PART_Layout");
            _icon = e.NameScope.Find<Control>("PART_Icon");
            _description = null;
            UpdateDescription();
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);

            if (change.Property == DescriptionProperty)
                UpdateDescription();
        }

        private void UpdateDescription()
        {
            if (_layout is null)
                return;

            bool show = !string.IsNullOrEmpty(Description);
            if (_icon is not null)
                Grid.SetRowSpan(_icon, show ? 2 : 1);

            if (!show)
            {
                _description?.IsVisible = false;
                return;
            }

            if (_description is null)
            {
                _description = new MarkdownTextBlock
                {
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap
                };
                _description.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("TextFillColorSecondaryBrush"));
                _description.Margin = new Thickness(16, RowLayout.HeaderDescriptionGap, 0, 0);
                Grid.SetRow(_description, 1);
                Grid.SetColumn(_description, 1);
                _layout.Children.Add(_description);
            }

            _description.MarkdownText = Description;
            _description.IsVisible = true;
        }
    }
}