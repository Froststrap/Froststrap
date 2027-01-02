// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia.Data;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Froststrap.Integrations;
using Froststrap.Integrations.Overlay;
using Froststrap.Models.Overlay;
using Froststrap.UI.ViewModels.Overlay.Controls;
using System.ComponentModel;

namespace Froststrap.UI.Elements.Overlay.Controls
{
    internal sealed partial class FriendActivity : UserControl, IDisposable
    {
        private FriendActivityViewModel? _viewModel;

        private ChatTab? _dragTab;
        private Point _dragStart;
        private bool _dragActive;
        private bool _disposed;
        private bool _loadingHistory;

        private ScrollViewer? _friendsScroller;

        public event EventHandler<int>? UnreadChanged;

        public int UnreadCount => _viewModel?.UnreadCount ?? 0;

        public FriendActivity()
        {
            SetValue(DataContextProperty, null, BindingPriority.Style);

            InitializeComponent();

            DraftBox.AddHandler(KeyDownEvent, DraftKeyDown, RoutingStrategies.Tunnel);

            TabScroller.AddHandler(PointerPressedEvent, TabPointerPressed, RoutingStrategies.Tunnel);
            TabScroller.AddHandler(PointerMovedEvent, TabPointerMoved, RoutingStrategies.Tunnel);
            TabScroller.AddHandler(PointerReleasedEvent, TabPointerReleased, RoutingStrategies.Tunnel);

            MessageScroller.ScrollChanged += MessageScroller_ScrollChanged;

            FriendsList.Loaded += OnFriendsListLoaded;
        }

        private void OnFriendsListLoaded(object? sender, RoutedEventArgs e)
        {
            if (_friendsScroller is not null)
                return;

            _friendsScroller = FriendsList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();

            if (_friendsScroller is not null)
                _friendsScroller.ScrollChanged += FriendsScroller_ScrollChanged;
        }

        private void FriendsScroller_ScrollChanged(object? sender, ScrollChangedEventArgs e)
        {
            if (_friendsScroller is null || _viewModel is null)
                return;

            double remaining = _friendsScroller.Extent.Height
                - _friendsScroller.Viewport.Height
                - _friendsScroller.Offset.Y;

            if (remaining > 240)
                return;

            _viewModel.LoadMoreFriends();
        }

        private void ScrollFriendsToTop() =>
            Dispatcher.UIThread.Post(() =>
            {
                if (_friendsScroller is not null)
                    _friendsScroller.Offset = new Vector(0, 0);
            }, DispatcherPriority.Loaded);

        public void Attach(IOverlayHost? overlay)
        {
            if (_viewModel is not null)
            {
                _viewModel.MessagesAdded -= OnMessagesAdded;
                _viewModel.PropertyChanged -= OnViewModelChanged;
                _viewModel.Dispose();
                _viewModel = null;
            }

            _viewModel = new FriendActivityViewModel(overlay);
            _viewModel.MessagesAdded += OnMessagesAdded;
            _viewModel.PropertyChanged += OnViewModelChanged;

            DataContext = _viewModel;

            UnreadChanged?.Invoke(this, UnreadCount);

            if (IsEffectivelyVisible)
                _ = _viewModel.LoadAsync();
        }

        public Task LoadAsync() => _viewModel?.LoadAsync() ?? Task.CompletedTask;

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);

            if (change.Property.Name == nameof(IsEffectivelyVisible) && change.GetNewValue<bool>())
                _ = _viewModel?.LoadAsync();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);

            Dispose();
        }

        private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(FriendActivityViewModel.UnreadCount))
                UnreadChanged?.Invoke(this, UnreadCount);

            if (e.PropertyName is nameof(FriendActivityViewModel.SortMode) or nameof(FriendActivityViewModel.SearchText))
                ScrollFriendsToTop();

            if (e.PropertyName != nameof(FriendActivityViewModel.SelectedTab))
                return;

            ScrollToEnd();

            if (_viewModel?.HasTab == true)
                Dispatcher.UIThread.Post(() => DraftBox.Focus(), DispatcherPriority.Input);
        }

        private void OnMessagesAdded(object? sender, EventArgs e) => ScrollToEnd();

        private async void MessageScroller_ScrollChanged(object? sender, ScrollChangedEventArgs e)
        {
            if (_viewModel is null || _loadingHistory || e.ExtentDelta.Y <= 0)
                return;

            if (MessageScroller.Offset.Y > 24)
                return;

            double before = MessageScroller.Extent.Height;

            _loadingHistory = true;

            bool loaded;

            try
            {
                loaded = await _viewModel.LoadOlderHistoryAsync();
            }
            catch
            {
                loaded = false;
            }

            if (!loaded)
            {
                _loadingHistory = false;
                return;
            }

            Dispatcher.UIThread.Post(() =>
            {
                double delta = MessageScroller.Extent.Height - before;

                if (delta > 0)
                    MessageScroller.Offset = new Vector(MessageScroller.Offset.X, MessageScroller.Offset.Y + delta);

                _loadingHistory = false;
            }, DispatcherPriority.Loaded);
        }

        private void ScrollToEnd() =>
            Dispatcher.UIThread.Post(MessageScroller.ScrollToEnd, DispatcherPriority.Loaded);

        private void DraftKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter || e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                return;

            e.Handled = true;

            if (_viewModel?.SendCommand.CanExecute(null) == true)
                _viewModel.SendCommand.Execute(null);
        }

        private void TabScroller_PointerWheelChanged(object? sender, PointerWheelEventArgs e)
        {
            if (e.Handled || sender is not ScrollViewer scroller)
                return;

            if (scroller.ScrollBarMaximum.X <= 0)
                return;

            double next = scroller.Offset.X - (e.Delta.Y * 60);

            next = Math.Clamp(next, 0, scroller.ScrollBarMaximum.X);

            if (Math.Abs(next - scroller.Offset.X) < 0.5)
                return;

            scroller.Offset = new Vector(next, scroller.Offset.Y);
            e.Handled = true;
        }

        private void TabPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
                return;

            ChatTab? tab = FindTabFromSource(e.Source as Visual);

            if (tab is null)
                return;

            _dragTab = tab;
            _dragStart = e.GetPosition(TabScroller);
            _dragActive = false;
        }

        private void TabPointerMoved(object? sender, PointerEventArgs e)
        {
            if (_dragTab is null || _viewModel is null)
                return;

            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                ResetDrag();
                return;
            }

            Point pos = e.GetPosition(TabScroller);

            if (!_dragActive)
            {
                if (Math.Abs(pos.X - _dragStart.X) < 5 && Math.Abs(pos.Y - _dragStart.Y) < 5)
                    return;

                _dragActive = true;
                e.Pointer.Capture(TabScroller);
            }

            int target = FindTabIndexAt(pos);

            if (target < 0)
                return;

            int current = _viewModel.Tabs.IndexOf(_dragTab);

            if (current >= 0 && current != target)
                _viewModel.Tabs.Move(current, target);
        }

        private void TabPointerReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (_dragActive)
                e.Handled = true;

            ResetDrag();
        }

        private void ResetDrag()
        {
            _dragTab = null;
            _dragActive = false;
        }

        private static ChatTab? FindTabFromSource(Visual? source)
        {
            Visual? current = source;

            while (current is not null)
            {
                if (current is Control control && control.DataContext is ChatTab tab)
                    return tab;

                current = current.GetVisualParent();
            }

            return null;
        }

        private int FindTabIndexAt(Point point)
        {
            var itemsControl = TabScroller.GetVisualDescendants().OfType<ItemsControl>().FirstOrDefault();

            if (itemsControl is null)
                return -1;

            var panel = itemsControl.GetVisualDescendants().OfType<StackPanel>().FirstOrDefault();

            if (panel is null)
                return -1;

            for (int i = 0; i < panel.Children.Count; i++)
            {
                if (panel.Children[i] is not Visual child)
                    continue;

                Point? topLeft = child.TranslatePoint(new Point(0, 0), TabScroller);

                if (topLeft is null)
                    continue;

                double left = topLeft.Value.X;
                double right = left + child.Bounds.Width;

                if (point.X >= left && point.X <= right)
                    return i;
            }

            return -1;
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;

            if (_viewModel is not null)
            {
                _viewModel.MessagesAdded -= OnMessagesAdded;
                _viewModel.PropertyChanged -= OnViewModelChanged;
                _viewModel.Dispose();
                _viewModel = null;
            }

            GC.SuppressFinalize(this);
        }
    }
}