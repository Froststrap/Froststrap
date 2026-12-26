// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.VisualTree;
using Froststrap.Localisation;
using Froststrap.Models;
using LucideAvalonia.Enum;
using System.Globalization;
using System.Windows.Input;

namespace Froststrap.UI.Elements.Controls
{
    /// <summary>
    /// Shared command surface for the game card context menu. Page view models
    /// implement this so GameCard can drive their commands.
    /// </summary>
    internal interface IGameMenuActions
    {
        ICommand JoinGameCommand { get; }
        ICommand OpenGamePageCommand { get; }
        ICommand RejoinLastServerCommand { get; }
        ICommand JoinBestRegionCommand { get; }
        ICommand ViewServersCommand { get; }
        ICommand ViewRobloxServersCommand { get; }
        ICommand ViewReviewsCommand { get; }
        ICommand ShowPrivateServersCommand { get; }
        ICommand ViewSubplacesCommand { get; }
        ICommand VisitPageCommand { get; }

        bool CanJoinBestRegion { get; }
        bool HasActiveAccount { get; }
    }

    /// <summary>
    /// Reusable game card with thumbnail, live stats, hover play button and the
    /// game context menu: join/rejoin/best region, server lists, subplaces and
    /// the game page link.
    /// </summary>
    internal sealed partial class GameCard : UserControl
    {
        private const double PopScale = 1.08;
        private const double PlayBarHeight = 50;

        public static Thickness PopOverhang { get; } = new(8, 0, 8, 76);

        public static Thickness PopOverhangOffset { get; } = new(-8, 0, -8, 0);

        public static readonly StyledProperty<bool> ShowDetailsProperty =
            AvaloniaProperty.Register<GameCard, bool>(nameof(ShowDetails));

        private static readonly ITransform PopTransform = TransformOperations.Parse($"scale({PopScale})");
        private static readonly IEffect PopBlur = new ImmutableBlurEffect(20);

        private bool _popped;
        private bool _settingBarHeight;
        private readonly MenuFlyout _flyout;
        private readonly MenuItem _join;
        private readonly MenuItem _rejoin;
        private readonly MenuItem _joinBestRegion;
        private readonly MenuItem _trackedServers;
        private readonly MenuItem _robloxServers;
        private readonly MenuItem _reviews;
        private readonly MenuItem _privateServers;
        private readonly MenuItem _viewSubplaces;
        private readonly MenuItem _visitPage;

        public GameCard()
        {
            InitializeComponent();

            _join = CreateItem(LucideIconNames.Play, Strings.Menu_QuickPlay_JoinGame);
            _rejoin = CreateItem(LucideIconNames.RotateCcwClock, Strings.Menu_QuickPlay_RejoinLastServer);
            _joinBestRegion = CreateItem(LucideIconNames.Globe, Strings.Menu_QuickPlay_JoinBestRegion);
            _trackedServers = CreateItem(LucideIconNames.FileCode, Strings.Menu_QuickPlay_TrackedServers);
            _robloxServers = CreateItem(LucideIconNames.Server, Strings.Menu_QuickPlay_RobloxServers);
            _reviews = CreateItem(LucideIconNames.MessageSquareText, Strings.Menu_QuickPlay_Reviews);
            _privateServers = CreateItem(LucideIconNames.LockKeyholeOpen, Strings.Menu_QuickPlay_PrivateServers);
            _viewSubplaces = CreateItem(LucideIconNames.Layers, Strings.Menu_QuickPlay_ViewSubplaces);
            _visitPage = CreateItem(LucideIconNames.ExternalLink, Strings.Menu_QuickPlay_VisitPage);

            _flyout = new MenuFlyout
            {
                Placement = PlacementMode.Pointer,
                Items =
                {
                    _join,
                    _rejoin,
                    _joinBestRegion,
                    new Separator(),
                    _trackedServers,
                    _robloxServers,
                    _reviews,
                    _privateServers,
                    _viewSubplaces,
                    new Separator(),
                    _visitPage
                }
            };

            _flyout.Opening += (_, _) => RefreshItems();

            PlayButton.Click += OnPlayButtonClick;
            PlayBar.PropertyChanged += OnPlayBarPropertyChanged;

            AddHandler(PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel);
        }

        /// <summary>
        /// Shows creator, visits and source badges in addition to the basic card.
        /// </summary>
        public bool ShowDetails
        {
            get => GetValue(ShowDetailsProperty);
            set => SetValue(ShowDetailsProperty, value);
        }

        private static MenuItem CreateItem(LucideIconNames icon, string header)
        {
            return new MenuItem
            {
                Header = header,
                Icon = new LucideAvalonia.Lucide { Icon = icon, Height = 16, Width = 16 }
            };
        }

        private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (!e.GetCurrentPoint(this).Properties.IsRightButtonPressed)
                return;

            _flyout.ShowAt(this);
            e.Handled = true;
        }

        private void OnPlayButtonClick(object? sender, RoutedEventArgs e)
        {
            var actions = FindActions();
            if (actions != null && DataContext is QuickPlayGameItem item)
                actions.JoinGameCommand.Execute(item);

            ClosePop();
        }

        private void OnCardClick(object? sender, RoutedEventArgs e)
        {
            var actions = FindActions();
            if (actions != null && DataContext is QuickPlayGameItem item)
                actions.OpenGamePageCommand.Execute(item);
        }

        protected override void OnPointerEntered(PointerEventArgs e)
        {
            base.OnPointerEntered(e);
            OpenPop();
        }

        protected override void OnPointerExited(PointerEventArgs e)
        {
            base.OnPointerExited(e);
            ClosePop();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            var transitions = PlayBar.Transitions;
            PlayBar.Transitions = null;
            ClosePop();
            PlayBar.Transitions = transitions;

            base.OnDetachedFromVisualTree(e);
        }

        private void OpenPop()
        {
            if (_popped)
                return;

            _popped = true;

            PlayBar.IsVisible = true;
            CardSurface.BackdropEffect = PopBlur;
            SetBarHeight(PlayBarHeight);

            RenderTransform = PopTransform;
            SetContainerZIndex(100);
            SetSiblingsDimmed(true);
        }

        private void ClosePop()
        {
            if (!_popped)
                return;

            _popped = false;

            SetBarHeight(0);

            if (PlayBar.Height <= 0)
                FinishClose();

            RenderTransform = null;
            SetSiblingsDimmed(false);
        }

        private void SetBarHeight(double height)
        {
            _settingBarHeight = true;
            try
            {
                PlayBar.Height = height;
            }
            finally
            {
                _settingBarHeight = false;
            }
        }

        private void FinishClose()
        {
            PlayBar.IsVisible = false;
            CardSurface.BackdropEffect = null;
            SetContainerZIndex(0);
        }

        private void OnPlayBarPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property != HeightProperty)
                return;

            double height = PlayBar.Height;

            double scale = LayoutHelper.GetLayoutScale(this);
            double overhang = LayoutHelper.RoundLayoutValueUp(height, scale);
            Margin = new Thickness(0, 0, 0, -overhang);

            if (!_settingBarHeight && height <= 0 && !_popped)
                FinishClose();
        }

        private void SetSiblingsDimmed(bool dimmed)
        {
            if (Parent is not Visual container || container.Parent is not Panel panel)
                return;

            foreach (var child in panel.Children)
            {
                if (ReferenceEquals(child, container))
                    continue;

                if (child is StyledElement { DataContext: QuickPlayGameItem })
                    child.Opacity = dimmed ? 0.55 : 1;
            }
        }

        private void SetContainerZIndex(int value)
        {
            if (Parent is Visual parent)
                parent.ZIndex = value;
        }

        private void RefreshItems()
        {
            if (DataContext is not QuickPlayGameItem item)
                return;

            var actions = FindActions();
            if (actions == null)
                return;

            _join.Command = actions.JoinGameCommand;
            _rejoin.Command = actions.RejoinLastServerCommand;
            _joinBestRegion.Command = actions.JoinBestRegionCommand;
            _trackedServers.Command = actions.ViewServersCommand;
            _robloxServers.Command = actions.ViewRobloxServersCommand;
            _reviews.Command = actions.ViewReviewsCommand;
            _privateServers.Command = actions.ShowPrivateServersCommand;
            _viewSubplaces.Command = actions.ViewSubplacesCommand;
            _visitPage.Command = actions.VisitPageCommand;

            foreach (var menuItem in new[] { _join, _rejoin, _joinBestRegion, _trackedServers, _robloxServers, _reviews, _privateServers, _viewSubplaces, _visitPage })
                menuItem.CommandParameter = item;

            _joinBestRegion.IsEnabled = actions.CanJoinBestRegion;
            _privateServers.IsVisible = actions.HasActiveAccount;
            _trackedServers.IsVisible = item.Source == GameSource.Tracked;
            _trackedServers.Header = string.Format(
                CultureInfo.InvariantCulture,
                Strings.Menu_QuickPlay_TrackedServers,
                item.ServerCount);
        }

        private IGameMenuActions? FindActions()
        {
            foreach (var ancestor in this.GetVisualAncestors())
            {
                if (ancestor is StyledElement { DataContext: IGameMenuActions actions })
                    return actions;
            }

            return null;
        }
    }
}
