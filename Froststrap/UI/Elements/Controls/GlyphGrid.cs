// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.Collections;
using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Froststrap.Models;

namespace Froststrap.UI.Elements.Controls;

internal sealed class GlyphGrid : Control
{
    public static readonly StyledProperty<IEnumerable?> ItemsSourceProperty =
        AvaloniaProperty.Register<GlyphGrid, IEnumerable?>(nameof(ItemsSource));

    public static readonly StyledProperty<double> TileSizeProperty =
        AvaloniaProperty.Register<GlyphGrid, double>(nameof(TileSize), 56);

    public static readonly StyledProperty<Thickness> TileMarginProperty =
        AvaloniaProperty.Register<GlyphGrid, Thickness>(nameof(TileMargin), new Thickness(4));

    public static readonly StyledProperty<Thickness> TilePaddingProperty =
        AvaloniaProperty.Register<GlyphGrid, Thickness>(nameof(TilePadding), new Thickness(8));

    public static readonly StyledProperty<CornerRadius> TileCornerRadiusProperty =
        AvaloniaProperty.Register<GlyphGrid, CornerRadius>(nameof(TileCornerRadius), new CornerRadius(4));

    public static readonly StyledProperty<IBrush?> TileBackgroundProperty =
        AvaloniaProperty.Register<GlyphGrid, IBrush?>(nameof(TileBackground));

    public static readonly StyledProperty<IBrush?> TileBorderBrushProperty =
        AvaloniaProperty.Register<GlyphGrid, IBrush?>(nameof(TileBorderBrush));

    public static readonly StyledProperty<Thickness> GlyphMarginProperty =
        AvaloniaProperty.Register<GlyphGrid, Thickness>(nameof(GlyphMargin));

    public static readonly StyledProperty<HorizontalAlignment> TileAlignmentProperty =
        AvaloniaProperty.Register<GlyphGrid, HorizontalAlignment>(nameof(TileAlignment), HorizontalAlignment.Left);

    private const double BorderThickness = 1;

    private readonly List<GlyphItem> items = [];
    private INotifyCollectionChanged? observed;
    private int columns = 1;

    static GlyphGrid()
    {
        AffectsMeasure<GlyphGrid>(ItemsSourceProperty, TileSizeProperty, TileMarginProperty);
        AffectsRender<GlyphGrid>(TilePaddingProperty, TileCornerRadiusProperty, TileBackgroundProperty,
            TileBorderBrushProperty, GlyphMarginProperty, TileAlignmentProperty);
    }

    public IEnumerable? ItemsSource
    {
        get => GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    public double TileSize
    {
        get => GetValue(TileSizeProperty);
        set => SetValue(TileSizeProperty, value);
    }

    public Thickness TileMargin
    {
        get => GetValue(TileMarginProperty);
        set => SetValue(TileMarginProperty, value);
    }

    public Thickness TilePadding
    {
        get => GetValue(TilePaddingProperty);
        set => SetValue(TilePaddingProperty, value);
    }

    public CornerRadius TileCornerRadius
    {
        get => GetValue(TileCornerRadiusProperty);
        set => SetValue(TileCornerRadiusProperty, value);
    }

    public IBrush? TileBackground
    {
        get => GetValue(TileBackgroundProperty);
        set => SetValue(TileBackgroundProperty, value);
    }

    public IBrush? TileBorderBrush
    {
        get => GetValue(TileBorderBrushProperty);
        set => SetValue(TileBorderBrushProperty, value);
    }

    public Thickness GlyphMargin
    {
        get => GetValue(GlyphMarginProperty);
        set => SetValue(GlyphMarginProperty, value);
    }

    public HorizontalAlignment TileAlignment
    {
        get => GetValue(TileAlignmentProperty);
        set => SetValue(TileAlignmentProperty, value);
    }

    private Size Cell => new(TileSize + TileMargin.Left + TileMargin.Right, TileSize + TileMargin.Top + TileMargin.Bottom);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == ItemsSourceProperty)
        {
            observed?.CollectionChanged -= OnCollectionChanged;
            observed = ItemsSource as INotifyCollectionChanged;
            observed?.CollectionChanged += OnCollectionChanged;
            Reload();
        }
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => Reload();

    private void Reload()
    {
        items.Clear();
        if (ItemsSource is not null)
            items.AddRange(ItemsSource.OfType<GlyphItem>());

        InvalidateMeasure();
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var cell = Cell;
        if (items.Count == 0 || cell.Width <= 0)
            return default;

        columns = double.IsInfinity(availableSize.Width)
            ? items.Count
            : Math.Clamp((int)(availableSize.Width / cell.Width), 1, items.Count);

        int rows = (items.Count + columns - 1) / columns;
        return new Size(columns * cell.Width, rows * cell.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var cell = Cell;
        if (items.Count > 0 && cell.Width > 0)
            columns = Math.Clamp((int)(finalSize.Width / cell.Width), 1, items.Count);

        return finalSize;
    }

    public override void Render(DrawingContext context)
    {
        if (items.Count == 0)
            return;

        var cell = Cell;
        var margin = TileMargin;
        var padding = TilePadding;
        var glyphMargin = GlyphMargin;
        var background = TileBackground;
        var border = TileBorderBrush is { } borderBrush ? new Pen(borderBrush, BorderThickness) : null;
        var radius = TileCornerRadius;

        double offsetX = TileAlignment == HorizontalAlignment.Center
            ? Math.Max(0, (Bounds.Width - columns * cell.Width) / 2)
            : 0;

        for (int i = 0; i < items.Count; i++)
        {
            var tile = new Rect(
                offsetX + (i % columns) * cell.Width + margin.Left,
                (i / columns) * cell.Height + margin.Top,
                TileSize,
                TileSize);

            var outline = tile.Deflate(BorderThickness / 2);
            context.DrawRectangle(background, border, new RoundedRect(outline, radius));

            if (items[i] is not { Data: { } geometry } item)
                continue;

            var inner = tile.Deflate(BorderThickness).Deflate(padding);

            var bounds = geometry.Bounds;
            double width = bounds.Right + glyphMargin.Left + glyphMargin.Right;
            double height = bounds.Bottom + glyphMargin.Top + glyphMargin.Bottom;
            if (width <= 0 || height <= 0 || inner.Width <= 0 || inner.Height <= 0)
                continue;

            double scale = Math.Min(inner.Width / width, inner.Height / height);
            double x = inner.X + (inner.Width - width * scale) / 2 + glyphMargin.Left * scale;
            double y = inner.Y + (inner.Height - height * scale) / 2 + glyphMargin.Top * scale;

            using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(x, y)))
                context.DrawGeometry(item.Brush, null, geometry);
        }
    }
}
