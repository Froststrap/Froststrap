// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LucideAvalonia.Enum;

namespace Froststrap.UI.Elements.Onboarding;

/// <summary>A page's title, under an icon that fades back and forth between two.</summary>
internal sealed partial class PageHeader : UserControl
{
    private static readonly TimeSpan HoldDuration = TimeSpan.FromSeconds(2.5);
    private static readonly TimeSpan FadeDuration = TimeSpan.FromSeconds(0.5);

    [GeneratedStyledProperty]
    public partial string? Title { get; set; }
    [GeneratedStyledProperty]
    public partial LucideIconNames Icon { get; set; }
    [GeneratedStyledProperty]
    public partial LucideIconNames AlternateIcon { get; set; }

#pragma warning disable CA2213 // disposed when unloaded
    private CancellationTokenSource? _cycle;
#pragma warning restore CA2213

    public PageHeader() => InitializeComponent();

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == IconProperty)
            HeaderIcon.Icon = Icon;
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);

        _cycle = new CancellationTokenSource();
        _ = CycleIconsAsync(_cycle.Token);
    }

    protected override void OnUnloaded(RoutedEventArgs e)
    {
        _cycle?.Cancel();
        _cycle?.Dispose();
        _cycle = null;

        base.OnUnloaded(e);
    }

    private async Task CycleIconsAsync(CancellationToken token)
    {
        bool showAlternate = true;

        try
        {
            while (true)
            {
                await Task.Delay(HoldDuration, token);

                HeaderIcon.Opacity = 0;
                await Task.Delay(FadeDuration, token);

                HeaderIcon.Icon = showAlternate ? AlternateIcon : Icon;
                showAlternate = !showAlternate;

                HeaderIcon.Opacity = 1;
                await Task.Delay(FadeDuration, token);
            }
        }
        catch (OperationCanceledException) { }
    }
}
