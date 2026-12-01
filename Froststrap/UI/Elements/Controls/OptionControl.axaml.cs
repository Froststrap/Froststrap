// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Metadata;
using LucideAvalonia;
using LucideAvalonia.Enum;

namespace Froststrap.UI.Elements.Controls
{
    internal partial class OptionControl : TemplatedControl
    {
        public static readonly StyledProperty<string?> HeaderProperty =
            AvaloniaProperty.Register<OptionControl, string?>(nameof(Header));

        public static readonly StyledProperty<string?> DescriptionProperty =
            AvaloniaProperty.Register<OptionControl, string?>(nameof(Description));

        public static readonly StyledProperty<string?> HelpLinkProperty =
            AvaloniaProperty.Register<OptionControl, string?>(nameof(HelpLink));

        public static readonly StyledProperty<object?> InnerContentProperty =
            AvaloniaProperty.Register<OptionControl, object?>(nameof(InnerContent));

        public string? Header
        {
            get => GetValue(HeaderProperty);
            set => SetValue(HeaderProperty, value);
        }

        public string? Description
        {
            get => GetValue(DescriptionProperty);
            set => SetValue(DescriptionProperty, value);
        }

        public string? HelpLink
        {
            get => GetValue(HelpLinkProperty);
            set => SetValue(HelpLinkProperty, value);
        }

        [Content]
        public object? InnerContent
        {
            get => GetValue(InnerContentProperty);
            set => SetValue(InnerContentProperty, value);
        }

        private Grid? _layout;
        private StackPanel? _text;
        private TextBlock? _header;
        private MarkdownTextBlock? _description;
        private Hyperlink? _helpLink;

        protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
        {
            base.OnApplyTemplate(e);

            _layout = e.NameScope.Find<Grid>("PART_Layout");
            _text = null;
            _header = e.NameScope.Find<TextBlock>("PART_Header");
            _description = null;
            _helpLink = null;

            UpdateDescription();
            UpdateHelpLink();
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);

            if (change.Property == DescriptionProperty)
                UpdateDescription();
            else if (change.Property == HelpLinkProperty)
                UpdateHelpLink();
        }

        private StackPanel EnsureTextPanel()
        {
            if (_text is not null)
                return _text;

            _text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 3 };
            if (_header is not null)
            {
                _layout!.Children.Remove(_header);
                _text.Children.Add(_header);
            }
            _layout!.Children.Insert(0, _text);
            return _text;
        }

        private void UpdateDescription()
        {
            if (_layout is null)
                return;

            if (string.IsNullOrEmpty(Description))
            {
                _description?.IsVisible = false;
                return;
            }

            if (_description is null)
            {
                _description = new MarkdownTextBlock
                {
                    FontSize = 12,
                    Background = Brushes.Transparent,
                    TextWrapping = TextWrapping.Wrap
                };
                _description.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("TextFillColorSecondaryBrush"));
                EnsureTextPanel().Children.Add(_description);
            }

            _description.MarkdownText = Description!;
            _description.IsVisible = true;
        }

        private void UpdateHelpLink()
        {
            if (_layout is null || _header is null)
                return;

            if (string.IsNullOrEmpty(HelpLink))
            {
                _helpLink?.IsVisible = false;
                return;
            }

            if (_helpLink is null)
            {
                _helpLink = new Hyperlink { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };

                var icon = new Lucide { Icon = LucideIconNames.CircleQuestionMark, Width = 12, Height = 12 };
                icon.Bind(Lucide.StrokeBrushProperty, _helpLink.GetObservable(ForegroundProperty));
                _helpLink.Content = icon;

                var text = EnsureTextPanel();
                text.Children.Remove(_header);
                var headerRow = new WrapPanel { Orientation = Orientation.Horizontal };
                headerRow.Children.Add(_header);
                headerRow.Children.Add(_helpLink);
                text.Children.Insert(0, headerRow);
            }

            _helpLink.Url = HelpLink;
            _helpLink.IsVisible = true;
        }
    }
}
