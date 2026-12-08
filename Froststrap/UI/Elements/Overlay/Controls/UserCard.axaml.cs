// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Froststrap.UI.Elements.Overlay.Controls
{
    internal sealed partial class UserCard : UserControl
    {
        public static readonly StyledProperty<bool> DockVerticalProperty =
            AvaloniaProperty.Register<UserCard, bool>(nameof(DockVertical));

        public static readonly StyledProperty<bool> DockRightProperty =
            AvaloniaProperty.Register<UserCard, bool>(nameof(DockRight));

        public bool DockVertical
        {
            get => GetValue(DockVerticalProperty);
            set => SetValue(DockVerticalProperty, value);
        }

        public bool DockRight
        {
            get => GetValue(DockRightProperty);
            set => SetValue(DockRightProperty, value);
        }

        static UserCard()
        {
            DockVerticalProperty.Changed.AddClassHandler<UserCard>((card, e) =>
            {
                card.ApplyLayout(e.NewValue is true);
                card.UpdatePopups();
            });

            DockRightProperty.Changed.AddClassHandler<UserCard>((card, _) => card.UpdatePopups());
        }

        public UserCard()
        {
            InitializeComponent();

            ApplyLayout(false);
            UpdatePopups();
        }

        private void ApplyLayout(bool vertical)
        {
            CardRoot.Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal;
            CardRoot.Spacing = vertical ? 2 : 0;
            CardRoot.HorizontalAlignment = vertical ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
            CardRoot.VerticalAlignment = VerticalAlignment.Center;

            AccountLabels.IsVisible = !vertical;
            AccountChevron.IsVisible = !vertical;
            AccountButton.Padding = vertical ? new Thickness(4) : new Thickness(4, 4, 12, 4);
            AccountButton.HorizontalAlignment = vertical ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;

            GameGroup.Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal;
            GameGroup.HorizontalAlignment = vertical ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
            GameThumb.HorizontalAlignment = vertical ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;

            GameLabels.IsVisible = !vertical;
            GameChevron.IsVisible = !vertical;
            GameButton.Padding = vertical ? new Thickness(4) : new Thickness(4, 4, 12, 4);
            GameButton.HorizontalAlignment = vertical ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;

            GameDivider.Width = vertical ? 32 : 1;
            GameDivider.Height = vertical ? 1 : 28;
            GameDivider.Margin = vertical ? new Thickness(0, 8, 0, 14) : new Thickness(20, 0, 16, 0);
            GameDivider.HorizontalAlignment = vertical ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
            GameDivider.VerticalAlignment = VerticalAlignment.Center;

            GameFlagBelow.Width = vertical ? 28 : 15;
            GameFlagBelow.Height = vertical ? 9 : 0;
            GameFlagBelow.CornerRadius = new CornerRadius(vertical ? 3 : 2);
            GameFlagBelow.Opacity = vertical ? 1 : 0;
            GameFlagBelow.Margin = vertical ? new Thickness(0, 4, 0, 0) : new Thickness(0);
        }

        private void UpdatePopups()
        {
            bool vertical = DockVertical;
            bool right = DockRight;

            PlacementMode placement = !vertical
                ? PlacementMode.Top
                : right ? PlacementMode.Left : PlacementMode.Right;

            double horizontalOffset = !vertical ? 0 : right ? -6 : 6;
            double verticalOffset = vertical ? 0 : -6;

            PrivacyPopup.Placement = placement;
            PrivacyPopup.HorizontalOffset = horizontalOffset;
            PrivacyPopup.VerticalOffset = verticalOffset;

            GamePopup.Placement = placement;
            GamePopup.HorizontalOffset = horizontalOffset;
            GamePopup.VerticalOffset = verticalOffset;
        }
    }
}