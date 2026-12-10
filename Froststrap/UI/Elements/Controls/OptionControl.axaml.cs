// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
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
        private TextBlock? _header;
        private ContentPresenter? _content;
        private MarkdownTextBlock? _description;
        private Hyperlink? _helpLink;

        protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
        {
            base.OnApplyTemplate(e);

            _layout = e.NameScope.Find<Grid>("PART_Layout");
            _header = e.NameScope.Find<TextBlock>("PART_Header");
            _content = e.NameScope.Find<ContentPresenter>("PART_Content");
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

        private void UpdateDescription()
        {
            if (_layout is null)
                return;

            bool show = !string.IsNullOrEmpty(Description);

            if (_content is not null)
                Grid.SetRowSpan(_content, show ? 2 : 1);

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
                    Background = Brushes.Transparent,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, RowLayout.HeaderDescriptionGap, 0, 0)
                };
                _description.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("TextFillColorSecondaryBrush"));
                Grid.SetRow(_description, 1);
                _layout.Children.Add(_description);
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

                _layout.Children.Remove(_header);
                var headerRow = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                headerRow.Children.Add(_header);
                headerRow.Children.Add(_helpLink);
                _layout.Children.Insert(0, headerRow);
            }

            _helpLink.Url = HelpLink;
            _helpLink.IsVisible = true;
        }
    }
}
