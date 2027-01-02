// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Threading;

using Froststrap.Integrations.Overlay;
using Froststrap.Integrations.OverlayModules;
using Froststrap.Models.Overlay;
using Froststrap.UI.Utility;
using Froststrap.UI.ViewModels.Overlay;

using WindowState = Avalonia.Controls.WindowState;

namespace Froststrap.UI.Elements.Overlay
{
    internal sealed partial class OverlaySearchBar : Window, IDisposable
    {
        private const int HotkeyId = 9001;
        private const double LoadMoreThreshold = 120;

        private static readonly PixelPoint Offscreen = new(-32000, -32000);

        private static readonly TransformOperations RestingTransform = TransformOperations.Parse("scale(1)");
        private static readonly TransformOperations PresentingTransform = TransformOperations.Parse("scale(0.97)");

        private readonly OverlaySearchBarViewModel _viewModel;

        private IOverlayHost? _host;

        private bool _prepared;
        private bool _preloading = true;
        private bool _warmScheduled;
        private bool _presenting;
        private bool _disposed;

        private OverlayBounds? _lastBounds;

        public bool IsPresented { get; private set; }

        private bool Rendered => _host?.UsesRenderedSurfaces == true;

        private bool WindowVisible => Rendered ? _host!.IsRenderedVisible(this) : IsVisible;

        private void ShowWindow()
        {
            if (Rendered)
                _host!.ShowRendered(this);
            else
                Show();
        }

        private void HideWindow()
        {
            if (Rendered)
                _host!.HideRendered(this);
            else
                Hide();
        }

        private void ActivateWindow()
        {
            if (Rendered)
                _host!.FocusRendered(this);
            else
                Activate();
        }

        public OverlaySearchBar()
        {
            _viewModel = new OverlaySearchBarViewModel();
            DataContext = _viewModel;

            InitializeComponent();

            if (OperatingSystem.IsLinux())
                Scrim.Background = new SolidColorBrush(Color.FromArgb(0xCC, 0, 0, 0));

            _viewModel.CloseRequested += OnCloseRequested;
            _viewModel.FocusInputRequested += OnFocusInputRequested;

            ResultList.AddHandler(ScrollViewer.ScrollChangedEvent, OnResultListScrolled);

            Deactivated += OnDeactivated;
        }

        private void OnResultListScrolled(object? sender, ScrollChangedEventArgs e)
        {
            if (e.Source is not ScrollViewer viewer || viewer.Extent.Height <= 0)
                return;

            if (e.OffsetDelta.Y < 0)
                return;

            if (viewer.Offset.Y + viewer.Viewport.Height < viewer.Extent.Height - LoadMoreThreshold)
                return;

            _viewModel.ShowMoreGames();
        }

        public void Prepare(IOverlayHost? host)
        {
            if (_prepared)
                return;

            _prepared = true;
            _host = host;

            _viewModel.Attach(host);
            _viewModel.Prewarm();

            Opacity = 0;
            Width = 1280;
            Height = 720;
            WindowStartupLocation = WindowStartupLocation.Manual;

            if (!Rendered)
                Show();

            Position = Offscreen;

            host?.PrepareSearchBarWindow(this);
            host?.SetWindowCloaked(this, true);

            if (host is not null)
            {
                host.BoundsChanged += OnOverlayBoundsChanged;
                host.GameVisibilityChanged += OnGameVisibilityChanged;
                host.HotkeyPressed += OnHotkeyPressed;
            }

            if (OverlaySearchBarService.GameBounds is OverlayBounds cached)
                _lastBounds = cached;

            RegisterHotkey();

            OverlaySearchBarHotkey.Changed += OnHotkeyChanged;
            OverlaySearchBarHotkey.SuspendedChanged += OnHotkeySuspended;
        }

        private void OnCloseRequested(object? sender, EventArgs e) => Dismiss();

        private void OnFocusInputRequested(object? sender, EventArgs e) =>
            Dispatcher.UIThread.Post(Search.FocusInput, DispatcherPriority.Input);

        private void OnOverlayBoundsChanged(object? sender, OverlayBounds bounds)
        {
            _lastBounds = bounds;

            if (_preloading)
            {
                Position = Offscreen;

                if (!_warmScheduled)
                {
                    _warmScheduled = true;
                    Dispatcher.UIThread.Post(() => _ = WarmUpAsync(), DispatcherPriority.Background);
                }

                return;
            }

            ApplyBounds(bounds);
        }

        private void ApplyBounds(OverlayBounds bounds)
        {
            Position = new PixelPoint((int)bounds.Rect.Left, (int)bounds.Rect.Top);

            ApplySize(bounds);
        }

        private void ApplySize(OverlayBounds bounds)
        {
            double scaling = GetBoundsScaling(bounds);

            Width = Math.Max(bounds.Rect.Width / scaling, 0);
            Height = Math.Max(bounds.Rect.Height / scaling, 0);

            double radius = bounds.IsMaximised ? 0 : bounds.CornerRadius;

            Scrim.CornerRadius = new CornerRadius(0, 0, radius, radius);
        }

        private void SizeForBounds()
        {
            if (_lastBounds is not OverlayBounds bounds)
                return;

            ApplySize(bounds);

            Position = Offscreen;
        }

        private double GetBoundsScaling(OverlayBounds bounds)
        {
            if (Rendered)
                return 1;

            PixelPoint center = new(
                (int)(bounds.Rect.Left + (bounds.Rect.Width / 2)),
                (int)(bounds.Rect.Top + (bounds.Rect.Height / 2)));

            var screen = Screens.ScreenFromPoint(center);

            if (screen is not null && screen.Scaling > 0)
                return screen.Scaling;

            return RenderScaling > 0 ? RenderScaling : 1;
        }

        private async Task WarmUpAsync()
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);

            if (_disposed || !_preloading)
                return;

            SizeForBounds();

            Opacity = 1;

            await Rendering.WaitForFrameAsync();

            if (_disposed || !_preloading)
                return;

            HideWindow();

            _preloading = false;
        }

        public void Present()
        {
            if (!_prepared || _preloading)
                return;

            if (!OverlayToggle.TryOpen(this))
                return;

            if (_host?.IsGameForeground() == false)
                _host.FocusGame();

            _host?.SetWindowCloaked(this, true);

            SetPresentStartState();

            if (!WindowVisible)
                ShowWindow();

            if (WindowState == WindowState.Minimized)
                WindowState = WindowState.Normal;

            if (_lastBounds is OverlayBounds bounds)
                ApplyBounds(bounds);

            _presenting = true;
            IsPresented = true;
            Opacity = 1;

            ActivateWindow();

            PlayPresentAnimation();

            Dispatcher.UIThread.Post(Search.FocusInput, DispatcherPriority.Input);

            _viewModel.OnShown();

            Dispatcher.UIThread.Post(() => _presenting = false, DispatcherPriority.ApplicationIdle);
        }

        private void SetPresentStartState()
        {
            Transitions? transitions = Scrim.Transitions;

            Scrim.Transitions = null;
            Scrim.RenderTransform = PresentingTransform;
            Scrim.Opacity = 0;
            Scrim.Transitions = transitions;
        }

        private async void PlayPresentAnimation()
        {
            await Rendering.WaitForFrameAsync();

            if (_disposed)
                return;

            _host?.SetWindowCloaked(this, false);

            await Rendering.WaitForFrameAsync();

            if (_disposed || !WindowVisible)
                return;

            Scrim.RenderTransform = RestingTransform;
            Scrim.Opacity = 1;
        }

        public void Dismiss()
        {
            if (!IsPresented)
                return;

            IsPresented = false;
            OverlayToggle.Closed(this);

            _viewModel.OnHidden();

            _host?.SetWindowCloaked(this, true);

            HideWindow();
        }

        private void OnDeactivated(object? sender, EventArgs e)
        {
            if (_presenting)
                return;

            if (_preloading)
                return;

            if (!IsPresented)
                return;

            Dismiss();
        }

        private void OnGameVisibilityChanged(object? sender, bool visible)
        {
            if (!visible && !Rendered)
                Dismiss();
        }

        private void OnHotkeyPressed(object? sender, int id)
        {
            if (id != HotkeyId)
                return;

            if (Rendered && _host!.IsGameMinimised())
                return;

            if (IsPresented)
                Dismiss();
            else
                Present();
        }

        private void OnHotkeyChanged(object? sender, EventArgs e) => RegisterHotkey();

        private void OnHotkeySuspended(object? sender, bool suspended) => RegisterHotkey();

        private void RegisterHotkey()
        {
            if (_host is null)
                return;

            _host.UnregisterHotkey(this, HotkeyId);

            if (!App.Settings.Prop.SearchBarEnabled)
            {
                Dismiss();
                return;
            }

            if (OverlaySearchBarHotkey.IsSuspended)
                return;

            _host.RegisterHotkey(
                this,
                HotkeyId,
                App.Settings.Prop.SearchBarHotkeyModifiers,
                App.Settings.Prop.SearchBarHotkeyKey,
                OverlaySearchBarHotkey.DefaultModifiers,
                OverlaySearchBarHotkey.DefaultKey,
                "search bar");
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);

            switch (e.Key)
            {
                case Key.Escape:
                    Dismiss();
                    e.Handled = true;
                    break;

                case Key.Up:
                    _viewModel.MoveSelection(-1);
                    e.Handled = true;
                    break;

                case Key.Down:
                    _viewModel.MoveSelection(1);
                    e.Handled = true;
                    break;

                case Key.Enter:
                    _viewModel.JoinSelected();
                    e.Handled = true;
                    break;
            }
        }

        private void ScrimClicked(object? sender, PointerPressedEventArgs e)
        {
            if (!ReferenceEquals(e.Source, Scrim))
                return;

            Dismiss();
        }

        private void ResultDoubleTapped(object? sender, TappedEventArgs e)
        {
            _viewModel.JoinSelected();
        }

        protected override void OnClosed(EventArgs e)
        {
            Dispose();

            base.OnClosed(e);
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;

            IsPresented = false;
            OverlayToggle.Closed(this);

            _viewModel.OnHidden();

            _viewModel.CloseRequested -= OnCloseRequested;
            _viewModel.FocusInputRequested -= OnFocusInputRequested;

            _viewModel.Dispose();

            if (_host is not null)
            {
                _host.BoundsChanged -= OnOverlayBoundsChanged;
                _host.GameVisibilityChanged -= OnGameVisibilityChanged;
                _host.HotkeyPressed -= OnHotkeyPressed;

                _host.UnregisterHotkey(this, HotkeyId);
            }

            OverlaySearchBarHotkey.Changed -= OnHotkeyChanged;
            OverlaySearchBarHotkey.SuspendedChanged -= OnHotkeySuspended;

            _host?.ReleaseOverlayWindow(this);

            GC.SuppressFinalize(this);
        }
    }
}