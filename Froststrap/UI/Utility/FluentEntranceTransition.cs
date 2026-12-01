// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Media;
using Avalonia.Styling;

namespace Froststrap.UI.Utility;

internal sealed class FluentEntranceTransition : IPageTransition
{
    public double VerticalOffset { get; set; } = 150;
    public TimeSpan Duration { get; set; } = TimeSpan.FromMilliseconds(350);

    public async Task Start(Visual? from, Visual? to, bool forward, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return;

        if (App.Settings.Prop.DisableAnimations)
        {
            if (from != null)
            {
                from.IsVisible = false;
                from.Opacity = 1;
                if (from.RenderTransform is TranslateTransform tt)
                    tt.Y = 0;
            }
            if (to != null)
            {
                to.IsVisible = true;
                to.Opacity = 1;
                if (to.RenderTransform is TranslateTransform tt)
                    tt.Y = 0;
            }
            return;
        }

        var fadeOut = new Animation
        {
            Duration = TimeSpan.FromMilliseconds(100),
            Easing = new CubicEaseOut(),
            FillMode = FillMode.Forward,
            Children =
            {
                new KeyFrame
                {
                    Setters = { new Setter(Visual.OpacityProperty, 0.0) },
                    Cue = new Cue(1d)
                }
            }
        };

        var slideIn = new Animation
        {
            Duration = Duration,
            Easing = new SplineEasing(0.1, 0.9, 0.2, 1.0),
            FillMode = FillMode.Forward,
            Children =
            {
                new KeyFrame
                {
                    Setters =
                    {
                        new Setter(Visual.OpacityProperty, 0.0),
                        new Setter(TranslateTransform.YProperty, VerticalOffset)
                    },
                    Cue = new Cue(0d)
                },
                new KeyFrame
                {
                    Setters =
                    {
                        new Setter(Visual.OpacityProperty, 1.0),
                        new Setter(TranslateTransform.YProperty, 0.0)
                    },
                    Cue = new Cue(1d)
                }
            }
        };

        if (to == null)
        {
            if (from != null)
                from.IsVisible = false;

            return;
        }

        to.IsVisible = true;

        if (from != null)
        {
            var fadeTask = fadeOut.RunAsync(from, cancellationToken);
            var slideTask = slideIn.RunAsync(to, cancellationToken);

            await Task.WhenAll(fadeTask, slideTask);
            from.IsVisible = false;
        }
        else
        {
            await slideIn.RunAsync(to, cancellationToken);
        }
    }
}

internal enum SlideDirection
{
    Left,
    Right
}

internal sealed class FluentSlideTransition : IPageTransition
{
    public double HorizontalOffset { get; set; } = 150;
    public SlideDirection Direction { get; set; } = SlideDirection.Right;
    public TimeSpan Duration { get; set; } = TimeSpan.FromMilliseconds(350);

    public async Task Start(Visual? from, Visual? to, bool forward, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return;

        if (App.Settings.Prop.DisableAnimations)
        {
            if (from != null)
            {
                from.IsVisible = false;
                from.Opacity = 1;
                if (from.RenderTransform is TranslateTransform tt)
                    tt.X = 0;
            }
            if (to != null)
            {
                to.IsVisible = true;
                to.Opacity = 1;
                if (to.RenderTransform is TranslateTransform tt)
                    tt.X = 0;
            }
            return;
        }

        double offsetSign = Direction == SlideDirection.Right ? 1 : -1;
        double startOffset = offsetSign * HorizontalOffset;

        var fadeOut = new Animation
        {
            Duration = TimeSpan.FromMilliseconds(100),
            Easing = new CubicEaseOut(),
            FillMode = FillMode.Forward,
            Children =
            {
                new KeyFrame
                {
                    Setters = { new Setter(Visual.OpacityProperty, 0.0) },
                    Cue = new Cue(1d)
                }
            }
        };

        var slideIn = new Animation
        {
            Duration = Duration,
            Easing = new SplineEasing(0.1, 0.9, 0.2, 1.0),
            FillMode = FillMode.Forward,
            Children =
            {
                new KeyFrame
                {
                    Setters =
                    {
                        new Setter(Visual.OpacityProperty, 0.0),
                        new Setter(TranslateTransform.XProperty, startOffset)
                    },
                    Cue = new Cue(0d)
                },
                new KeyFrame
                {
                    Setters =
                    {
                        new Setter(Visual.OpacityProperty, 1.0),
                        new Setter(TranslateTransform.XProperty, 0.0)
                    },
                    Cue = new Cue(1d)
                }
            }
        };

        if (to == null)
        {
            if (from != null)
                from.IsVisible = false;

            return;
        }

        to.IsVisible = true;

        if (from != null)
        {
            var fadeTask = fadeOut.RunAsync(from, cancellationToken);
            var slideTask = slideIn.RunAsync(to, cancellationToken);

            await Task.WhenAll(fadeTask, slideTask);
            from.IsVisible = false;
        }
        else
        {
            await slideIn.RunAsync(to, cancellationToken);
        }
    }
}
