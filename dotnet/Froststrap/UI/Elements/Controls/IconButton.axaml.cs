// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using LucideAvalonia;

namespace Froststrap.UI.Elements.Controls
{
    internal sealed class IconButton : Button
    {
        public static readonly StyledProperty<double> IconSizeProperty =
            AvaloniaProperty.Register<IconButton, double>(nameof(IconSize), 12);

        public static readonly StyledProperty<object?> IconProperty =
            AvaloniaProperty.Register<IconButton, object?>(nameof(Icon), null);

        public static readonly StyledProperty<bool> IsFilledProperty =
            AvaloniaProperty.Register<IconButton, bool>(nameof(IsFilled), false);

        public static new readonly StyledProperty<FlyoutBase?> FlyoutProperty =
            AvaloniaProperty.Register<IconButton, FlyoutBase?>(nameof(Flyout), null);

        private Button? _secondaryButton;
        private Border? _layoutRoot;
        private Lucide? _icon;
        private TextBlock? _label;
        private StackPanel? _pair;

        public double IconSize
        {
            get => GetValue(IconSizeProperty);
            set => SetValue(IconSizeProperty, value);
        }

        public object? Icon
        {
            get => GetValue(IconProperty);
            set => SetValue(IconProperty, value);
        }

        public bool IsFilled
        {
            get => GetValue(IsFilledProperty);
            set => SetValue(IsFilledProperty, value);
        }

        public new FlyoutBase? Flyout
        {
            get => GetValue(FlyoutProperty);
            set => SetValue(FlyoutProperty, value);
        }

        protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
        {
            base.OnApplyTemplate(e);

            PseudoClasses.Set(":has-content", Content is not null);
            UpdateIconOnlyPadding();

            _secondaryButton?.Click -= OnSecondaryButtonClick;

            _secondaryButton = e.NameScope.Find<Button>("PART_SecondaryButton");

            _secondaryButton?.Click += OnSecondaryButtonClick;

            _layoutRoot = e.NameScope.Find<Border>("PART_LayoutRoot");
            _icon = null;
            _label = null;
            _pair = null;
            BuildContent();
        }

        private void BuildContent()
        {
            if (_layoutRoot is null)
                return;

            Control? icon = null;
            if (Icon is { } iconName)
            {
                _icon ??= CreateIcon();
                _icon.Icon = iconName;
                icon = _icon;
            }

            Control? label = null;
            if (Content is Control control)
            {
                label = control;
            }
            else if (Content is not null)
            {
                _label ??= new TextBlock { VerticalAlignment = VerticalAlignment.Center };
                _label.Text = Content.ToString();
                label = _label;
            }

            label?.Margin = new Thickness(8, 0, 0, 0);

            Control? child = (icon, label) switch
            {
                (not null, not null) => _pair ??= new StackPanel { Orientation = Orientation.Horizontal },
                (not null, null) => icon,
                (null, not null) => label,
                _ => null
            };

            if (!ReferenceEquals(child, _pair))
                _pair?.Children.Clear();
            else if (_pair is null) { }
            else if (_pair.Children.Count != 2 || !ReferenceEquals(_pair.Children[0], icon) || !ReferenceEquals(_pair.Children[1], label))
            {
                _layoutRoot.Child = null;
                _pair.Children.Clear();
                _pair.Children.Add(icon!);
                _pair.Children.Add(label!);
            }

            if (ReferenceEquals(_layoutRoot.Child, child))
                return;

            child?.HorizontalAlignment = HorizontalAlignment.Center;
            child?.VerticalAlignment = VerticalAlignment.Center;
            _layoutRoot.Child = child;
        }

        private Lucide CreateIcon()
        {
            var icon = new Lucide { VerticalAlignment = VerticalAlignment.Center };
            icon.Bind(Lucide.StrokeBrushProperty, this.GetObservable(ForegroundProperty));
            icon.Bind(Lucide.IsFilledProperty, this.GetObservable(IsFilledProperty));
            icon.Bind(WidthProperty, this.GetObservable(IconSizeProperty));
            icon.Bind(HeightProperty, this.GetObservable(IconSizeProperty));
            return icon;
        }

        private void OnSecondaryButtonClick(object? sender, EventArgs e)
        {
            if (Flyout is not null)
            {
                Flyout.ShowAt(this);
                PseudoClasses.Set(":flyout-open", true);
                Flyout.Closed += OnFlyoutClosed;
            }
        }

        private void OnFlyoutClosed(object? sender, EventArgs e)
        {
            PseudoClasses.Set(":flyout-open", false);
            Flyout?.Closed -= OnFlyoutClosed;
        }

        private void UpdateIconOnlyPadding()
        {
            if (Content is null)
            {
                var p = IconSize / 2;
                Padding = new Thickness(p);
            }
            else
            {
                ClearValue(PaddingProperty);
            }
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);

            if (change.Property == IconProperty || change.Property == ContentProperty)
                BuildContent();

            if (change.Property == FlyoutProperty)
            {
                if (change.OldValue is FlyoutBase oldFlyout)
                    oldFlyout.Closed -= OnFlyoutClosed;
            }
            else if (change.Property == ContentProperty)
            {
                PseudoClasses.Set(":has-content", change.NewValue is not null);
                UpdateIconOnlyPadding();
            }
            else if (change.Property == IconSizeProperty)
            {
                UpdateIconOnlyPadding();
            }
        }
    }
}
