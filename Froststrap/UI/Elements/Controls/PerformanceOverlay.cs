// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Froststrap.Startup;
using Froststrap.UI.ViewModels;

namespace Froststrap.UI.Elements.Controls;

internal sealed class PerformanceOverlay : Control
{
    private static readonly TimeSpan IdleInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan ActiveInterval = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan ActivityLinger = TimeSpan.FromSeconds(1);

    private const int FrameHistory = 120;
    private const int SampleHistory = 120;

    private const double PanelWidth = 300;
    private const double Padding = 14;
    private const double HeadingSize = 14;
    private const double LabelSize = 10.5;
    private const double DetailSize = 11;
    private const double GraphHeight = 30;
    private const double SectionGap = 12;
    private const double GraphWidth = PanelWidth - Padding * 2;

    private static readonly Typeface Regular = new("fonts:Inter#Inter");
    private static readonly Typeface Bold = new("fonts:Inter#Inter", FontStyle.Normal, FontWeight.SemiBold);

    private static readonly IBrush PanelBrush = new SolidColorBrush(Color.FromArgb(230, 0, 0, 0)); // 90% opaque
    private static readonly IPen PanelBorder = new Pen(new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)), 1);
    private static readonly IBrush HeadingBrush = Brushes.White;
    private static readonly IBrush LabelBrush = new SolidColorBrush(Color.FromArgb(140, 255, 255, 255));
    private static readonly IBrush DetailBrush = new SolidColorBrush(Color.FromArgb(185, 255, 255, 255));
    private static readonly IBrush WarnBrush = new SolidColorBrush(Color.FromRgb(255, 170, 60));
    private static readonly IBrush GraphFill = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255));
    private static readonly IPen GraphLine = new Pen(new SolidColorBrush(Color.FromArgb(220, 255, 255, 255)), 1.2);
    private static readonly IPen GuideLine = new Pen(new SolidColorBrush(Color.FromArgb(45, 255, 255, 255)), 1, new DashStyle([3, 3], 0));
    private static readonly IPen DividerLine = new Pen(new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)), 1);

    private const double FrameGuide = 1000.0 / 60;

    private readonly TopLevel _topLevel;
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private bool _running;

    private readonly History _frameTimes = new(FrameHistory);
    private readonly Queue<(TimeSpan Time, double Sum, int Count, double Max)> _lastSecondBuckets = new();
    private TimeSpan _lastActivity;
    private TimeSpan? _lastFrame;
    private double _bucketSum, _bucketMax;
    private int _bucketCount;

    private readonly History _visualsHistory = new(SampleHistory);
    private readonly History _layoutHistory = new(SampleHistory);
    private readonly History _heapHistory = new(SampleHistory);

    private TimeSpan _lastSample;
    private int _layoutPasses, _lastLayoutPasses;
    private long _lastAllocated;
    private readonly int[] _lastCollections = new int[3];

    private Section[] _sampledSections = [];

    private readonly List<(FormattedText Text, Point Origin)> _texts = [];
    private readonly List<GraphGeometry> _graphs = [];
    private readonly List<double> _dividers = [];
    private double _height = 1;

    private sealed record GraphGeometry(Point[] Points, double? GuideY, Rect Area);

    private sealed record Section(string Label, string Heading, bool Warn, History Graph, double? Guide, (string Text, bool Warn)[] Details);

    private PerformanceOverlay(TopLevel topLevel)
    {
        _topLevel = topLevel;

        IsHitTestVisible = false;
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Top;
        Margin = new Thickness(0, GlobalViewModel.TitlebarHeight + 10, 12, 0);
        ZIndex = 3000;
        Width = PanelWidth;

        _timer = new DispatcherTimer(IdleInterval, DispatcherPriority.Background, (_, _) => Sample());
        _lastAllocated = GC.GetTotalAllocatedBytes();
        for (int gen = 0; gen < 3; gen++)
            _lastCollections[gen] = GC.CollectionCount(gen);
    }

    public static void Toggle(TopLevel topLevel, Panel host)
    {
        if (host.Children.OfType<PerformanceOverlay>().FirstOrDefault() is { } existing)
        {
            existing.Stop();
            host.Children.Remove(existing);
            return;
        }

        var overlay = new PerformanceOverlay(topLevel);
        if (host is Grid grid)
        {
            Grid.SetRowSpan(overlay, Math.Max(1, grid.RowDefinitions.Count));
            Grid.SetColumnSpan(overlay, Math.Max(1, grid.ColumnDefinitions.Count));
        }

        host.Children.Add(overlay);
        overlay.Start();
    }

    private static readonly RoutedEvent[] ActivityEvents =
    [
        PointerWheelChangedEvent, PointerMovedEvent, PointerPressedEvent, PointerReleasedEvent, KeyDownEvent,
    ];

    private void Start()
    {
        _running = true;
        _topLevel.LayoutUpdated += OnLayoutUpdated;

        foreach (var routedEvent in ActivityEvents)
            _topLevel.AddHandler(routedEvent, OnActivity, RoutingStrategies.Tunnel, handledEventsToo: true);

        Sample();
        _timer.Start();
        _topLevel.RequestAnimationFrame(OnFrame);
    }

    private void Stop()
    {
        _running = false;
        _timer.Stop();
        _topLevel.LayoutUpdated -= OnLayoutUpdated;

        foreach (var routedEvent in ActivityEvents)
            _topLevel.RemoveHandler(routedEvent, OnActivity);
    }

    private void OnLayoutUpdated(object? sender, EventArgs e)
    {
        _layoutPasses++;
        MarkActive();
    }

    private void OnActivity(object? sender, RoutedEventArgs e) => MarkActive();

    private void MarkActive()
    {
        _lastActivity = _clock.Elapsed;

        if (_timer.Interval != ActiveInterval)
        {
            _timer.Interval = ActiveInterval;
            _timer.Stop();
            _timer.Start();
        }
    }

    private void OnFrame(TimeSpan time)
    {
        if (!_running)
            return;

        if (_lastFrame is { } last)
        {
            double frameTime = (time - last).TotalMilliseconds;
            _bucketSum += frameTime;
            _bucketMax = Math.Max(_bucketMax, frameTime);
            _bucketCount++;
        }
        _lastFrame = time;

        _topLevel.RequestAnimationFrame(OnFrame);
    }

    private void FlushFrames()
    {
        if (_bucketCount == 0)
            return;

        _frameTimes.Add(_bucketMax);

        TimeSpan now = _clock.Elapsed;
        _lastSecondBuckets.Enqueue((now, _bucketSum, _bucketCount, _bucketMax));
        while (_lastSecondBuckets.Count > 0 && now - _lastSecondBuckets.Peek().Time > TimeSpan.FromSeconds(1))
            _lastSecondBuckets.Dequeue();

        _bucketSum = _bucketMax = 0;
        _bucketCount = 0;
    }

    #region Sampling

    private void Sample()
    {
        TimeSpan now = _clock.Elapsed;
        double seconds = Math.Max(0.001, (now - _lastSample).TotalSeconds);
        _lastSample = now;

        FlushFrames();

        var elements = CountElements();
        _visualsHistory.Add(elements.OnScreen);

        double layoutsPerSecond = (_layoutPasses - _lastLayoutPasses) / seconds;
        _lastLayoutPasses = _layoutPasses;
        _layoutHistory.Add(layoutsPerSecond);

        long allocated = GC.GetTotalAllocatedBytes();
        double allocPerSecond = (allocated - _lastAllocated) / seconds;
        _lastAllocated = allocated;

        var gcPerSecond = new double[3];
        for (int gen = 0; gen < 3; gen++)
        {
            int count = GC.CollectionCount(gen);
            gcPerSecond[gen] = (count - _lastCollections[gen]) / seconds;
            _lastCollections[gen] = count;
        }

        long heap = GC.GetTotalMemory(false);
        _heapHistory.Add(heap / 1048576.0);
        var gcInfo = GC.GetGCMemoryInfo();
        var failedBackends = AvaloniaNLogSink.FailedGraphicsBackends;

        _sampledSections =
        [
            new("ELEMENTS", $"{elements.OnScreen:N0} on screen", false, _visualsHistory, null,
            [
                ($"{elements.Visuals:N0} visuals · {elements.Templated:N0} templated", false),
            ]),
            new("LAYOUT", $"{layoutsPerSecond:F1} passes/s", layoutsPerSecond > 30, _layoutHistory, null,
            [
                ($"{_layoutPasses:N0} total", false),
            ]),
            new("MEMORY", $"{Mb(heap)} heap", false, _heapHistory, null,
            [
                ($"committed {Mb(gcInfo.TotalCommittedBytes)} · RSS {Mb(Environment.WorkingSet)}", false),
                ($"alloc {Mb((long)allocPerSecond)}/s", allocPerSecond > 10 * 1048576),
                ($"GC {gcPerSecond[0]:F1} / {gcPerSecond[1]:F1} / {gcPerSecond[2]:F1} /s · {_lastCollections[0]:N0} total", gcPerSecond[2] > 1),
                (failedBackends.Count == 0
                    ? "GPU ok"
                    : $"GPU failed: {string.Join(", ", failedBackends)}", failedBackends.Count > 0),
            ]),
        ];

        Rebuild();

        if (_timer.Interval != IdleInterval && now - _lastActivity > ActivityLinger)
            _timer.Interval = IdleInterval;
    }

    private Section FramesSection()
    {
        int frames = 0;
        double sum = 0, worst = 0;
        foreach (var (_, bucketSum, count, max) in _lastSecondBuckets)
        {
            frames += count;
            sum += bucketSum;
            worst = Math.Max(worst, max);
        }

        double average = frames > 0 ? sum / frames : 0;
        double fps = sum > 0 ? frames * 1000 / sum : 0;

        return new("FRAMES", $"{fps:F0} FPS", fps is > 0 and < 30, _frameTimes, FrameGuide,
        [
            ($"{average:F1} ms avg · {worst:F1} ms max", worst > 50),
        ]);
    }

    private void Rebuild()
    {
        double previousHeight = _height;
        LayOut([FramesSection(), .. _sampledSections]);

        if (_height != previousHeight)
            InvalidateMeasure();
        InvalidateVisual();
    }

    private static string Mb(long bytes) => $"{bytes / 1048576.0:F1} MB";

    private (int Visuals, int OnScreen, int Templated) CountElements()
    {
        int visuals = 0, onScreen = 0, templated = 0;

        var stack = new Stack<(Visual Visual, Rect Clip, bool Visible)>();
        stack.Push((_topLevel, new Rect(_topLevel.Bounds.Size), true));

        while (stack.Count > 0)
        {
            var (visual, clip, parentVisible) = stack.Pop();

            if (visual == this)
                continue;

            visuals++;
            if (visual is TemplatedControl { Template: not null })
                templated++;

            bool visible = parentVisible && visual.IsVisible && visual.Opacity > 0;
            Rect childClip = clip;

            if (visible && visual.TransformToVisual(_topLevel) is { } toWindow)
            {
                Rect inWindow = new Rect(visual.Bounds.Size).TransformToAABB(toWindow);

                if (inWindow.Intersects(clip) && inWindow.Width > 0 && inWindow.Height > 0)
                    onScreen++;

                if (visual.ClipToBounds)
                    childClip = clip.Intersect(inWindow);
            }

            foreach (var child in visual.GetVisualChildren())
                stack.Push((child, childClip, visible));
        }

        return (visuals, onScreen, templated);
    }

    #endregion

    #region Drawing

    private void LayOut(Section[] sections)
    {
        _texts.Clear();
        _graphs.Clear();
        _dividers.Clear();

        double y = Padding;

        for (int i = 0; i < sections.Length; i++)
        {
            var section = sections[i];

            if (i > 0)
            {
                y += SectionGap;
                _dividers.Add(y);
                y += SectionGap;
            }

            var heading = Text(section.Heading, Bold, HeadingSize, section.Warn ? WarnBrush : HeadingBrush);
            var label = Text(section.Label, Bold, LabelSize, LabelBrush);
            _texts.Add((heading, new Point(Padding, y)));
            _texts.Add((label, new Point(Padding + GraphWidth - label.Width, y + (heading.Height - label.Height) / 2)));
            y += heading.Height + 6;

            _graphs.Add(BuildGraph(section.Graph, section.Guide, new Rect(Padding, y, GraphWidth, GraphHeight)));
            y += GraphHeight + 6;

            foreach (var (text, warn) in section.Details)
            {
                _texts.Add((Text(text, Regular, DetailSize, warn ? WarnBrush : DetailBrush), new Point(Padding, y)));
                y += DetailSize + 5;
            }
        }

        _height = y + Padding;
    }

    protected override Size MeasureOverride(Size availableSize) => new(PanelWidth, _height);

    public override void Render(DrawingContext context)
    {
        context.DrawRectangle(PanelBrush, PanelBorder, new Rect(Bounds.Size).Deflate(0.5), 8, 8);

        foreach (double y in _dividers)
            context.DrawLine(DividerLine, new Point(Padding, y), new Point(Padding + GraphWidth, y));

        foreach (var (text, origin) in _texts)
            context.DrawText(text, origin);

        foreach (var graph in _graphs)
            DrawGraph(context, graph);
    }

    private static void DrawGraph(DrawingContext context, GraphGeometry graph)
    {
        var area = graph.Area;

        if (graph.GuideY is { } guideY)
            context.DrawLine(GuideLine, new Point(area.Left, guideY), new Point(area.Right, guideY));

        var points = graph.Points;
        if (points.Length < 2)
            return;

        for (int i = 0; i < points.Length; i++)
        {
            double right = i + 1 < points.Length ? points[i + 1].X : area.Right;
            context.FillRectangle(GraphFill, new Rect(points[i].X, points[i].Y, Math.Max(0, right - points[i].X), area.Bottom - points[i].Y));

            if (i > 0)
                context.DrawLine(GraphLine, points[i - 1], points[i]);
        }
    }

    private static GraphGeometry BuildGraph(History history, double? guide, Rect area)
    {
        double peak = Math.Max(history.Max(), guide * 2 ?? 0);
        double scale = peak > 0 ? area.Height / (peak * 1.1) : 0;
        double? guideY = guide is { } value && scale > 0 ? area.Bottom - value * scale : null;

        double step = area.Width / (history.Capacity - 1);
        double x0 = area.Right - (history.Count - 1) * step;

        var points = new Point[history.Count];
        for (int i = 0; i < history.Count; i++)
            points[i] = new Point(x0 + i * step, area.Bottom - Math.Min(history[i] * scale, area.Height));

        return new GraphGeometry(points, guideY, area);
    }

    private readonly Dictionary<(string Text, bool Bold, double Size, IBrush Brush), FormattedText> _textCache = [];

    private FormattedText Text(string text, Typeface typeface, double size, IBrush brush)
    {
        var key = (text, typeface == Bold, size, brush);
        if (_textCache.TryGetValue(key, out var cached))
            return cached;

        if (_textCache.Count > 256)
            _textCache.Clear();

        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, size, brush);
        _textCache[key] = formatted;
        return formatted;
    }

    #endregion

    private sealed class History(int capacity)
    {
        private readonly double[] _values = new double[capacity];
        private int _start;

        public int Capacity => capacity;
        public int Count { get; private set; }

        public double this[int index] => _values[(_start + index) % capacity];

        public void Add(double value)
        {
            if (Count < capacity)
            {
                _values[(_start + Count) % capacity] = value;
                Count++;
            }
            else
            {
                _values[_start] = value;
                _start = (_start + 1) % capacity;
            }
        }

        public double Max()
        {
            double max = 0;
            for (int i = 0; i < Count; i++)
                max = Math.Max(max, this[i]);
            return max;
        }
    }
}
