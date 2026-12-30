// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using LucideAvalonia.Enum;
using System;
using System.Windows.Input;
using WindowState = Avalonia.Controls.WindowState;
using Froststrap.UI.Utility;
using Froststrap.UI.ViewModels;

namespace Froststrap.UI.Elements.Controls
{
    internal sealed partial class TitleBar : TemplatedControl
    {
        [GeneratedStyledProperty]
        public partial string? Title { get; set; }
        [GeneratedStyledProperty(DefaultValue = true)]
        public partial bool ShowMinimize { get; set; }
        [GeneratedStyledProperty(DefaultValue = true)]
        public partial bool ShowMaximize { get; set; }
        [GeneratedStyledProperty(DefaultValue = true)]
        public partial bool ShowClose { get; set; }
        [GeneratedStyledProperty]
        public partial bool ShowPin { get; set; }
        [GeneratedStyledProperty]
        public partial bool AlwaysShowControls { get; set; }
        [GeneratedStyledProperty]
        public partial IImage? Icon { get; set; }
        [GeneratedStyledProperty]
        public partial object? LucideIcon { get; set; }
        [GeneratedStyledProperty]
        public partial ICommand? CloseCommand { get; set; }
        [GeneratedStyledProperty]
        public partial object? CloseCommandParameter { get; set; }
        [GeneratedStyledProperty]
        public partial bool IsPinned { get; set; }
        [GeneratedStyledProperty]
        public partial ICommand? PinCommand { get; set; }
        [GeneratedStyledProperty]
        public partial object? PinCommandParameter { get; set; }
        [GeneratedStyledProperty(DefaultValue = WindowState.Normal)]
        public partial WindowState WindowState { get; set; }

        private Window? _window;
        private IconButton? _minBtn;
        private IconButton? _maxBtn;
        private IconButton? _closeBtn;
        private IconButton? _pinBtn;

        public TitleBar()
        {
            PointerPressed += OnPointerPressed;
        }

        public bool MovesWindow { get; set; } = true;

        private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (MovesWindow)
                TitleBarDrag.HandlePointerPressed(TopLevel.GetTopLevel(this) as Window, e);
        }

        protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
        {
            base.OnApplyTemplate(e);

            _window = TopLevel.GetTopLevel(this) as Window;

            foreach (var it in new[] { "PART_LeftPanel", "PART_RightPanel" })
            {
                var ctrl = e.NameScope.Find<StackPanel>(it);
                ctrl?.IsVisible = AlwaysShowControls || !GlobalViewModel.IsMacOS;
            }

            _window?.PropertyChanged += OnWindowPropertyChanged;

            _minBtn = e.NameScope.Find<IconButton>("PART_MinimizeButton");
            _maxBtn = e.NameScope.Find<IconButton>("PART_MaximizeButton");
            _closeBtn = e.NameScope.Find<IconButton>("PART_CloseButton");
            _pinBtn = e.NameScope.Find<IconButton>("PART_PinButton");

            _minBtn?.Click += OnMinimizeClick;
            _maxBtn?.Click += OnMaximizeClick;
            _closeBtn?.Click += OnCloseClick;

            UpdateMaximizeIcon();
            UpdatePinIcon();
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);

            if (change.Property == IsPinnedProperty)
                UpdatePinIcon();
        }

        private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property.Name == nameof(Window.WindowState))
            {
                SetValue(WindowStateProperty, _window!.WindowState);
                UpdateMaximizeIcon();
            }
        }

        private void UpdateMaximizeIcon()
        {
            if (_maxBtn != null && _window != null)
            {
                _maxBtn.Icon = _window.WindowState == WindowState.Maximized
                    ? LucideIconNames.Minimize
                    : LucideIconNames.Maximize;
            }
        }

        private void UpdatePinIcon()
        {
            if (_pinBtn is null)
                return;

            _pinBtn.Icon = IsPinned ? LucideIconNames.Pin : LucideIconNames.PinOff;

            string? tooltip = IsPinned
                ? Strings.Menu_Overlay_Unpin
                : Strings.Menu_Overlay_Pin;

            if (!String.IsNullOrEmpty(tooltip))
                ToolTip.SetTip(_pinBtn, tooltip);
        }

        private void OnMinimizeClick(object? sender, EventArgs e)
        {
            _window?.WindowState = WindowState.Minimized;
        }

        private void OnMaximizeClick(object? sender, EventArgs e)
        {
            if (_window == null) return;
            _window.WindowState = _window.WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;
        }

        private void OnCloseClick(object? sender, EventArgs e)
        {
            if (CloseCommand is not null)
            {
                if (CloseCommand.CanExecute(CloseCommandParameter))
                    CloseCommand.Execute(CloseCommandParameter);

                return;
            }

            _window?.Close();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);

            _window?.PropertyChanged -= OnWindowPropertyChanged;

            _minBtn?.Click -= OnMinimizeClick;
            _maxBtn?.Click -= OnMaximizeClick;
            _closeBtn?.Click -= OnCloseClick;
        }
    }
}