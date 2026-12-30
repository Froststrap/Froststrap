// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using CommunityToolkit.Mvvm.Input;
using LucideAvalonia.Enum;
using System;
using System.Windows.Input;

namespace Froststrap.UI.Elements.Overlay.Controls
{
    internal sealed partial class OverlayPanel : UserControl
    {
        public const double MinPanelWidth = 380;
        public const double MinPanelHeight = 260;

        private static int _topmostZIndex;

        [GeneratedStyledProperty(DefaultValue = "")]
        public partial string Title { get; set; }

        [GeneratedStyledProperty(DefaultValue = LucideIconNames.Circle)]
        public partial LucideIconNames Icon { get; set; }

        [GeneratedStyledProperty]
        public partial object? PanelContent { get; set; }

        public static readonly StyledProperty<Thickness> ContentPaddingProperty =
            AvaloniaProperty.Register<OverlayPanel, Thickness>(nameof(ContentPadding), new Thickness(12));

        public Thickness ContentPadding
        {
            get => GetValue(ContentPaddingProperty);
            set => SetValue(ContentPaddingProperty, value);
        }

        [GeneratedStyledProperty]
        public partial ICommand? CloseCommand { get; set; }

        [GeneratedStyledProperty]
        public partial object? CloseCommandParameter { get; set; }

        [GeneratedStyledProperty]
        public partial bool IsPinned { get; set; }

        public bool IsDetached { get; set; }

        public ICommand TogglePinCommand { get; }

        public event EventHandler? PinChanged;
        public event EventHandler<bool>? DragStateChanged;

        public event EventHandler? LayoutCommitted;

        public event EventHandler? Raised;

        public event EventHandler<PointerPressedEventArgs>? DetachedDragRequested;
        public event EventHandler<(string Edge, Vector Delta)>? DetachedResizeRequested;

        private Point _dragStart;
        private Point _dragOrigin;
        private bool _dragging;
        private IPointer? _capturedPointer;

        public OverlayPanel()
        {
            TogglePinCommand = new RelayCommand(() => IsPinned = !IsPinned);

            InitializeComponent();
            AddHandler(PointerPressedEvent, OnPointerPressedTunnel, RoutingStrategies.Tunnel);

            foreach (Thumb grip in this.GetLogicalDescendants().OfType<Thumb>().Where(thumb => thumb.Classes.Contains("panelResizeGrip")))
            {
                grip.AddHandler(PointerPressedEvent, ResizePressed, RoutingStrategies.Bubble, handledEventsToo: true);
                grip.AddHandler(PointerMovedEvent, ResizeMoved, RoutingStrategies.Bubble, handledEventsToo: true);
                grip.AddHandler(PointerReleasedEvent, ResizeReleased, RoutingStrategies.Bubble, handledEventsToo: true);
                grip.AddHandler(PointerCaptureLostEvent, ResizeCaptureLost, RoutingStrategies.Bubble, handledEventsToo: true);
            }
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);

            if (change.Property == IsPinnedProperty)
                PinChanged?.Invoke(this, EventArgs.Empty);
        }

        private void OnPointerPressedTunnel(object? sender, PointerPressedEventArgs e)
        {
            Raise();
        }

        private Canvas? Surface => Parent as Canvas;

        public Point Position => new(
            Or(Canvas.GetLeft(this), 0),
            Or(Canvas.GetTop(this), 0));

        public Size PanelSize => new(
            Or(Width, Bounds.Width),
            Or(Height, Bounds.Height));

        public int Depth => ZIndex;

        public Size SurfaceSize => Surface is null
            ? default
            : new Size(Surface.Bounds.Width, Surface.Bounds.Height);

        private static double Or(double value, double fallback) =>
            Double.IsNaN(value) ? fallback : value;

        public void Raise()
        {
            ZIndex = ++_topmostZIndex;
            PanelFrame?.InvalidateVisual();
            Raised?.Invoke(this, EventArgs.Empty);
        }

        public void PlaceAt(double left, double top, double width, double height)
        {
            Width = width;
            Height = height;

            Canvas.SetLeft(this, left);
            Canvas.SetTop(this, top);

            Clamp();
            Raise();
        }

        #region Dragging

        private void TitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (IsDetached)
            {
                if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
                    DetachedDragRequested?.Invoke(this, e);

                e.Handled = true;
                return;
            }

            if (Surface is null)
                return;

            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
                return;

            _dragging = true;
            _dragStart = e.GetPosition(Surface);
            _dragOrigin = new Point(
                Canvas.GetLeft(this),
                Canvas.GetTop(this));

            _capturedPointer = e.Pointer;
            e.Pointer.Capture(TitleBar);
            e.Handled = true;

            DragStateChanged?.Invoke(this, true);
        }

        private void TitleBarPointerMoved(object? sender, PointerEventArgs e)
        {
            if (!_dragging || Surface is null)
                return;

            Vector delta = e.GetPosition(Surface) - _dragStart;

            Canvas.SetLeft(this, _dragOrigin.X + delta.X);
            Canvas.SetTop(this, _dragOrigin.Y + delta.Y);

            Clamp();
        }

        private void TitleBarPointerReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (!_dragging)
                return;

            _dragging = false;

            _capturedPointer?.Capture(null);
            _capturedPointer = null;

            DragStateChanged?.Invoke(this, false);
        }

        #endregion

        #region Resizing

        private string? _resizeEdge;
        private Point _resizeStart;
        private Rect _resizeOrigin;

        private void ResizeDragDelta(object? sender, VectorEventArgs e)
        {
            if (IsDetached && sender is Thumb { Tag: string edge })
                DetachedResizeRequested?.Invoke(this, (edge, e.Vector));
        }

        private void ResizePressed(object? sender, PointerPressedEventArgs e)
        {
            if (IsDetached || Surface is null || sender is not Thumb { Tag: string edge })
                return;

            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
                return;

            _resizeEdge = edge;
            _resizeStart = e.GetPosition(Surface);
            _resizeOrigin = new Rect(
                Or(Canvas.GetLeft(this), 0),
                Or(Canvas.GetTop(this), 0),
                Or(Width, Bounds.Width),
                Or(Height, Bounds.Height));

            Raise();
        }

        private void ResizeMoved(object? sender, PointerEventArgs e)
        {
            if (_resizeEdge is not { } edge || Surface is null)
                return;

            Vector delta = e.GetPosition(Surface) - _resizeStart;
            Rect origin = _resizeOrigin;
            double left = origin.X;
            double top = origin.Y;
            double width = origin.Width;
            double height = origin.Height;

            if (edge.Contains("Left", StringComparison.Ordinal))
            {
                width = Math.Max(origin.Width - delta.X, MinPanelWidth);
                left = origin.Right - width;
            }
            else if (edge.Contains("Right", StringComparison.Ordinal))
            {
                width = Math.Max(origin.Width + delta.X, MinPanelWidth);
            }

            if (edge.Contains("Top", StringComparison.Ordinal))
            {
                height = Math.Clamp(origin.Height - delta.Y, MinPanelHeight, Math.Max(origin.Bottom, MinPanelHeight));
                top = origin.Bottom - height;
            }
            else if (edge.Contains("Bottom", StringComparison.Ordinal))
            {
                height = Math.Max(origin.Height + delta.Y, MinPanelHeight);
            }

            Width = width;
            Height = height;
            Canvas.SetLeft(this, left);
            Canvas.SetTop(this, top);

            Clamp();
        }

        private void ResizeReleased(object? sender, PointerReleasedEventArgs e) => EndResize();

        private void ResizeCaptureLost(object? sender, PointerCaptureLostEventArgs e) => EndResize();

        private void EndResize()
        {
            if (_resizeEdge is null)
                return;

            _resizeEdge = null;
            LayoutCommitted?.Invoke(this, EventArgs.Empty);
        }

        public static bool IsUsableSurface(Size size) =>
            size.Width >= MinPanelWidth && size.Height >= MinPanelHeight;

        #endregion

        public void Clamp()
        {
            if (Surface is null || !IsUsableSurface(Surface.Bounds.Size))
                return;

            double width = Math.Min(Double.IsNaN(Width) ? Bounds.Width : Width, Surface.Bounds.Width);
            double height = Math.Min(Double.IsNaN(Height) ? Bounds.Height : Height, Surface.Bounds.Height);

            if (width > 0)
                Width = Math.Max(width, MinPanelWidth);

            if (height > 0)
                Height = Math.Max(height, MinPanelHeight);

            double visible = Math.Min(MinVisibleWidth, Width);
            double titleHeight = TitleBar.Bounds.Height > 0 ? TitleBar.Bounds.Height : 32;

            Canvas.SetLeft(this, Math.Clamp(Or(Canvas.GetLeft(this), 0), visible - Width, Math.Max(Surface.Bounds.Width - visible, 0)));
            Canvas.SetTop(this, Math.Clamp(Or(Canvas.GetTop(this), 0), 0, Math.Max(Surface.Bounds.Height - titleHeight, 0)));
        }

        private const double MinVisibleWidth = 64;

        private void BodySizeChanged(object? sender, SizeChangedEventArgs e) =>
            Body.Clip = new RectangleGeometry(new Rect(e.NewSize), 7, 7);
    }
}