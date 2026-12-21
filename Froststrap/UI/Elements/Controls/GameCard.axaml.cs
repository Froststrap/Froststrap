// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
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

        public static readonly StyledProperty<bool> ShowDetailsProperty =
            AvaloniaProperty.Register<GameCard, bool>(nameof(ShowDetails));

        private static readonly ITransform PopTransform = TransformOperations.Parse($"scale({PopScale})");

        private readonly DispatcherTimer _closeTimer;
        private readonly Panel? _playBarHost;
        private bool _barOpen;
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

            _playBarHost = PlayBar.Parent as Panel;
            PlayBar.PointerEntered += (_, _) => StopCloseTimer();
            PlayBar.PointerExited += (_, _) => StartCloseTimer();
            PlayButton.Click += OnPlayButtonClick;

            _closeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
            _closeTimer.Tick += (_, _) =>
            {
                StopCloseTimer();
                if (!IsPointerOver && !PlayBar.IsPointerOver)
                    ClosePop();
            };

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
            StopCloseTimer();
            RenderTransform = PopTransform;
            SetContainerZIndex(100);
            SetSiblingsDimmed(true);
            OpenPlayBar();
        }

        protected override void OnPointerExited(PointerEventArgs e)
        {
            base.OnPointerExited(e);
            StartCloseTimer();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            ClosePop();
            base.OnDetachedFromVisualTree(e);
        }

        private void OpenPlayBar()
        {
            var layer = OverlayLayer.GetOverlayLayer(this);
            if (layer == null)
                return;

            double width = CardButton.Bounds.Width;
            if (width <= 0 || CardButton.TranslatePoint(new Point(0, CardButton.Bounds.Height), layer) is not { } anchor)
                return;

            if (!_barOpen)
            {
                _playBarHost?.Children.Remove(PlayBar);
                layer.Children.Add(PlayBar);
                _barOpen = true;
            }

            PlayBar.Width = width * PopScale;
            PlayBar.Height = 58 * PopScale;
            Canvas.SetLeft(PlayBar, anchor.X);
            Canvas.SetTop(PlayBar, anchor.Y - 1);
            PlayBar.IsVisible = true;
        }

        private void ClosePop()
        {
            StopCloseTimer();
            PlayBar.IsVisible = false;

            if (_barOpen)
            {
                if (PlayBar.Parent is Panel layer)
                    layer.Children.Remove(PlayBar);

                _playBarHost?.Children.Add(PlayBar);
                _barOpen = false;
            }

            RenderTransform = null;
            SetContainerZIndex(0);
            SetSiblingsDimmed(false);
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

        private void StartCloseTimer()
        {
            _closeTimer.Stop();
            _closeTimer.Start();
        }

        private void StopCloseTimer()
        {
            _closeTimer.Stop();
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
