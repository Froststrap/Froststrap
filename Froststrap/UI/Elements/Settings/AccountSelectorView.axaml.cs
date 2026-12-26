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
