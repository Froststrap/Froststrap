// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Froststrap.UI.Elements.Dialogs;
using Froststrap.UI.ViewModels.Settings;

namespace Froststrap.UI.Elements.Settings
{
    internal enum PhotoSide
    {
        Left,
        Right
    }

    internal enum DropdownSide
    {
        Up,
        Down
    }

    internal sealed partial class AccountSelectorView : UserControl, IDisposable
    {
        private readonly AccountSelectorViewModel? _viewModel;
        private bool _disposed;

        private AccountSelectorViewModel.AccountRowViewModel? _dragAccount;
        private Control? _dragGrip;
        private Control? _dragRow;
        private int _dragSourceIndex = -1;
        private int _dragCurrentIndex = -1;

        public AccountSelectorView()
        {
            InitializeComponent();

            _viewModel = new AccountSelectorViewModel();
            DataContext = _viewModel;

            UpdateLayoutMode();
        }

        protected override void OnInitialized()
        {
            base.OnInitialized();
        }

        private void UpdateLayoutMode()
        {
            bool sidebar = SidebarLayout;
            bool large = !sidebar && LargeLayout;

            AccountButton.IsVisible = !sidebar && !large;
            LargeAccountButton.IsVisible = large;
            SidebarAccountButton.IsVisible = sidebar;
            if (_viewModel != null)
                _viewModel.LargeLayout = large;
            UpdateSidebarCompact();
            UpdateDropdownPlacement();
        }

        private void UpdateSidebarCompact()
        {
            bool compact = SidebarLayout && IsCompact;

            SidebarDetails.IsVisible = !compact;
            SidebarChevron.IsVisible = !compact;
            SidebarContent.ColumnSpacing = compact ? 0 : 10;
            SidebarContent.ColumnDefinitions[1].Width = compact ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            SidebarContent.HorizontalAlignment = compact ? Avalonia.Layout.HorizontalAlignment.Center : Avalonia.Layout.HorizontalAlignment.Stretch;
            SidebarAccountButton.Width = double.NaN;
            SidebarAccountButton.Height = 56;
            SidebarAccountButton.Padding = compact ? new Thickness(0, 8) : new Thickness(8);
            SidebarAccountButton.Margin = compact ? new Thickness(0, 8, 0, 4) : new Thickness(8, 8, 8, 4);
            SidebarAccountButton.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
            SidebarAccountButton.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
        }

        private void UpdatePhotoPosition()
        {
            bool right = PhotoPosition == PhotoSide.Right;

            DockPanel.SetDock(AvatarHost, right ? Dock.Right : Dock.Left);
            AvatarHost.Margin = right ? new Thickness(8, 0, 0, 0) : new Thickness(0, 0, 8, 0);
        }

        private void UpdateDropdownPlacement()
        {
            if (SidebarLayout)
            {
                AccountFlyout.PlacementTarget = SidebarAccountButton;
                AccountFlyout.Placement = PlacementMode.RightEdgeAlignedTop;
                AccountFlyout.HorizontalOffset = 6;
                AccountFlyout.VerticalOffset = 0;
                return;
            }

            bool down = DropdownDirection == DropdownSide.Down;

            AccountFlyout.PlacementTarget = LargeLayout ? LargeAccountButton : AccountButton;
            AccountFlyout.Placement = down ? PlacementMode.Bottom : PlacementMode.Top;
            AccountFlyout.HorizontalOffset = 0;
            AccountFlyout.VerticalOffset = down ? 6 : -6;
        }

        private void OnFlyoutPointerWheelChanged(object? sender, PointerWheelEventArgs e) => e.Handled = true;

        private void OnFlyoutClosed(object? sender, EventArgs e)
        {
            if (_viewModel is not null)
                _viewModel.IsFlyoutOpen = false;
        }

        // Drag-and-drop reordering handlers
        private void OnDragHandlePointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (sender is not Control grip) return;
            if (grip.DataContext is not AccountSelectorViewModel.AccountRowViewModel account) return;
            if (_viewModel == null) return;
            if (!e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;

            _dragAccount = account;
            _dragGrip = grip;
            _dragRow = grip.Parent as Control;
            _dragSourceIndex = _viewModel.Accounts.IndexOf(account);
            _dragCurrentIndex = _dragSourceIndex;

            if (_dragRow != null)
                _dragRow.Opacity = 0.5;

            e.Pointer.Capture(grip);
            e.Handled = true;
        }

        private void OnDragHandlePointerMoved(object? sender, PointerEventArgs e)
        {
            if (_dragGrip == null || _viewModel == null || _dragAccount == null) return;

            var itemsControl = _dragGrip.FindAncestorOfType<ItemsControl>();
            if (itemsControl == null) return;

            var pointer = e.GetCurrentPoint(itemsControl);
            int target = ComputeTargetIndex(itemsControl, pointer.Position.Y);

            if (target >= 0 && target != _dragCurrentIndex && target < _viewModel.Accounts.Count)
            {
                _viewModel.MoveAccount(_dragCurrentIndex, target, persist: false);
                _dragCurrentIndex = target;
            }
        }

        private void OnDragHandlePointerReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (_dragGrip != null)
            {
                try { e.Pointer.Capture(null); }
                catch { }
            }

            EndDrag(persist: true);
            e.Handled = true;
        }

        private void OnDragHandlePointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
        {
            EndDrag(persist: true);
        }

        private void EndDrag(bool persist)
        {
            if (_dragGrip == null && _dragRow == null) return;

            if (_dragRow != null)
                _dragRow.Opacity = 1;

            if (persist
                && _viewModel != null
                && _dragSourceIndex >= 0
                && _dragCurrentIndex >= 0
                && _dragSourceIndex != _dragCurrentIndex)
            {
                _viewModel.SaveAccountOrder();
            }

            _dragAccount = null;
            _dragGrip = null;
            _dragRow = null;
            _dragSourceIndex = -1;
            _dragCurrentIndex = -1;
        }

        private static int ComputeTargetIndex(ItemsControl itemsControl, double pointerY)
        {
            int best = -1;
            double bestDist = double.MaxValue;

            foreach (var container in itemsControl.GetRealizedContainers())
            {
                if (container is not Control c) continue;

                var transform = c.TransformToVisual(itemsControl);
                if (transform is not { } matrix) continue;

                var topLeft = matrix.Transform(new Point(0, 0));
                double top = topLeft.Y;
                double bottom = top + c.Bounds.Height;
                double center = (top + bottom) / 2.0;

                if (pointerY >= top && pointerY <= bottom)
                    return itemsControl.IndexFromContainer(c);

                double dist = Math.Abs(pointerY - center);
                if (dist < bestDist)
                {
                    bestDist = dist;
                    best = itemsControl.IndexFromContainer(c);
                }
            }

            return best;
        }

        protected override void OnUnloaded(RoutedEventArgs e)
        {
            base.OnUnloaded(e);
        }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        private void Dispose(bool disposing)
        {
            if (_disposed)
                return;

            if (disposing)
            {
                _viewModel?.Dispose();
            }

            _disposed = true;
        }

        public static readonly StyledProperty<PhotoSide> PhotoPositionProperty =
            AvaloniaProperty.Register<AccountSelectorView, PhotoSide>(nameof(PhotoPosition), PhotoSide.Left);

        public PhotoSide PhotoPosition
        {
            get => GetValue(PhotoPositionProperty);
            set => SetValue(PhotoPositionProperty, value);
        }

        static AccountSelectorView()
        {
            PhotoPositionProperty.Changed.AddClassHandler<AccountSelectorView>((view, _) => view.UpdatePhotoPosition());
            DropdownDirectionProperty.Changed.AddClassHandler<AccountSelectorView>((view, _) => view.UpdateDropdownPlacement());
            LargeLayoutProperty.Changed.AddClassHandler<AccountSelectorView>((view, _) => view.UpdateLayoutMode());
            SidebarLayoutProperty.Changed.AddClassHandler<AccountSelectorView>((view, _) => view.UpdateLayoutMode());
            IsCompactProperty.Changed.AddClassHandler<AccountSelectorView>((view, _) => view.UpdateSidebarCompact());
        }

        public static readonly StyledProperty<DropdownSide> DropdownDirectionProperty =
            AvaloniaProperty.Register<AccountSelectorView, DropdownSide>(nameof(DropdownDirection), DropdownSide.Up);

        public DropdownSide DropdownDirection
        {
            get => GetValue(DropdownDirectionProperty);
            set => SetValue(DropdownDirectionProperty, value);
        }

        public static readonly StyledProperty<bool> LargeLayoutProperty =
            AvaloniaProperty.Register<AccountSelectorView, bool>(nameof(LargeLayout), false);

        public bool LargeLayout
        {
            get => GetValue(LargeLayoutProperty);
            set => SetValue(LargeLayoutProperty, value);
        }

        public static readonly StyledProperty<bool> SidebarLayoutProperty =
            AvaloniaProperty.Register<AccountSelectorView, bool>(nameof(SidebarLayout), false);

        public bool SidebarLayout
        {
            get => GetValue(SidebarLayoutProperty);
            set => SetValue(SidebarLayoutProperty, value);
        }

        public static readonly StyledProperty<bool> IsCompactProperty =
            AvaloniaProperty.Register<AccountSelectorView, bool>(nameof(IsCompact), false);

        public bool IsCompact
        {
            get => GetValue(IsCompactProperty);
            set => SetValue(IsCompactProperty, value);
        }
    }
}
