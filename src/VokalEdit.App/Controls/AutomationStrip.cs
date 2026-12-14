using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using VokalEdit.Core.Model;

namespace VokalEdit.App.Controls;

/// <summary>
/// Five parameter lanes (loudness, tension, breathiness, gender, tone shift)
/// lined up with the piano roll. Drag in a lane to paint its curve; the curve
/// is replaced between the drag start and the drag end.
/// </summary>
public sealed class AutomationStrip : FrameworkElement
{
    public static readonly string[] LaneNames = { "Loudness", "Tension", "Breathiness", "Gender", "Tone shift" };
    private static readonly Color[] LaneColors = new[] { "#4CC2FF", "#E8A33D", "#7BD87B", "#C58BE8", "#E86A6A" }
        .Select(code => (Color)ColorConverter.ConvertFromString(code)).ToArray();

    private static readonly Dictionary<string, (long Blicks, double Value)[][]> Store = new();
    private static readonly Dictionary<string, int> SelectedLane = new();

    private const double Gutter = PianoRoll.KeyboardWidth;
    private readonly (long Blicks, double Value)[][] _lanes = new (long, double)[LaneNames.Length][];
    private string _key = "track-0";
    private int _active;
    private bool _drawing;
    private long _dragFrom;
    private long _dragTo;

    public AutomationStrip()
    {
        ClipToBounds = true;
        SnapsToDevicePixels = true;
        for (int i = 0; i < _lanes.Length; i++)
        {
            _lanes[i] = Array.Empty<(long, double)>();
        }

        MouseLeftButtonDown += OnDown;
        MouseMove += OnMove;
        MouseLeftButtonUp += OnUp;
        MouseWheel += (_, e) =>
        {
            int next = Math.Clamp(_active + (e.Delta > 0 ? -1 : 1), 0, LaneNames.Length - 1);
            _active = next;
            SelectedLane[_key] = next;
            InvalidateVisual();
        };
    }

    public double PixelsPerQuarter { get; set; } = 40;

    public double OffsetX { get; set; }

    public double Bpm { get; set; } = 120;

    public int ActiveLane => _active;

    /// <summary>Points for the lane the user last touched, for status text.</summary>
    public string DescribeActive() => $"{LaneNames[_active]} · {_lanes[_active].Length} points";

    /// <summary>Switches to another track's stored curves.</summary>
    public void Bind(string key)
    {
        _key = key;
        if (!Store.TryGetValue(_key, out var stored))
        {
            stored = new (long, double)[LaneNames.Length][];
            for (int i = 0; i < stored.Length; i++)
            {
                stored[i] = Array.Empty<(long, double)>();
            }

            Store[_key] = stored;
        }

        for (int i = 0; i < _lanes.Length; i++)
        {
            _lanes[i] = stored[i];
        }

        _active = SelectedLane.TryGetValue(_key, out int lane) ? lane : 0;
        InvalidateVisual();
    }

    private static double BlicksPerQuarter => TempoMap.BlicksPerQuarter;

    private double LaneHeight => Math.Max(8, ActualHeight / LaneNames.Length);

    private double ToX(double blicks) => Gutter + blicks / BlicksPerQuarter * PixelsPerQuarter - OffsetX;

    private long ToBlicks(double x) =>
        (long)Math.Max(0, (x - Gutter + OffsetX) / Math.Max(1, PixelsPerQuarter) * BlicksPerQuarter);

    private int LaneAt(double y) => Math.Clamp((int)(y / LaneHeight), 0, LaneNames.Length - 1);

    private double ToY(int lane, double value) =>
        lane * LaneHeight + LaneHeight - 3 - value * (LaneHeight - 8);

    private double ValueAt(double y, int lane) =>
        Math.Clamp(1 - (y - lane * LaneHeight - 3) / Math.Max(1, LaneHeight - 8), 0, 1);

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        var p = e.GetPosition(this);
        _active = LaneAt(p.Y);
        SelectedLane[_key] = _active;
        if (p.X < Gutter)
        {
            InvalidateVisual();
            return;
        }

        _drawing = true;
        CaptureMouse();
        _dragFrom = _dragTo = ToBlicks(p.X);
        Paint(ValueAt(p.Y, _active));
        e.Handled = true;
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (!_drawing)
        {
            return;
        }

        var p = e.GetPosition(this);
        _dragTo = ToBlicks(p.X);
        Paint(ValueAt(e.GetPosition(this).Y, _active));
    }

    private void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (!_drawing)
        {
            return;
        }

        _drawing = false;
        ReleaseMouseCapture();
        e.Handled = true;
    }

    /// <summary>Replaces the curve between drag start and drag end with one flat value.</summary>
    private void Paint(double value)
    {
        long from = Math.Min(_dragFrom, _dragTo);
        long to = Math.Max(_dragFrom, _dragTo);
        long step = (long)(BlicksPerQuarter / 4);
        var points = new List<(long Blicks, double Value)>();
        foreach (var point in _lanes[_active])
        {
            if (point.Blicks < from || point.Blicks > to)
            {
                points.Add(point);
            }
        }

        points.Add((from, value));
        for (long b = from + step; b < to; b += step)
        {
            points.Add((b, value));
        }

        points.Add((to, value));
        _lanes[_active] = points.OrderBy(p => p.Blicks).ToArray();
        if (Store.TryGetValue(_key, out var stored))
        {
            stored[_active] = _lanes[_active];
        }

        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double width = ActualWidth;
        double height = ActualHeight;
        var typeface = new Typeface("Segoe UI");
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var text = new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0x9A));
        var faint = new SolidColorBrush(Color.FromRgb(0x33, 0x33, 0x33));
        var gutterBrush = new SolidColorBrush(Color.FromRgb(0x23, 0x23, 0x23));

        dc.DrawRectangle(gutterBrush, null, new Rect(0, 0, Gutter, height));
        dc.DrawLine(new Pen(faint, 1), new Point(Gutter, 0), new Point(Gutter, height));

        double laneHeight = LaneHeight;
        double quarter = PixelsPerQuarter;
        double barPixels = quarter * 4;

        for (int lane = 0; lane < LaneNames.Length; lane++)
        {
            double top = lane * laneHeight;
            if (lane == _active)
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(18, 0x4C, 0xC2, 0xFF)), null,
                    new Rect(Gutter, top, Math.Max(0, width - Gutter), laneHeight));
            }

            if (lane > 0)
            {
                dc.DrawLine(new Pen(new SolidColorBrush(Color.FromRgb(0x2B, 0x2B, 0x2B)), 1),
                    new Point(0, top), new Point(width, top));
            }

            var label = new FormattedText(LaneNames[lane], System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, typeface, 10.5, lane == _active ? Brushes.White : text, dpi);
            dc.DrawText(label, new Point(6, top + laneHeight / 2 - label.Height / 2));

            // Grid aligned with the roll.
            if (barPixels > 6)
            {
                double firstBlick = Math.Max(0, OffsetX) / Math.Max(1, quarter) * BlicksPerQuarter;
                long b = (long)(firstBlick / BlicksPerQuarter / 4) * (long)(BlicksPerQuarter * 4);
                for (; ToX(b) < width; b += (long)(BlicksPerQuarter * 4))
                {
                    double x = ToX(b);
                    if (x >= Gutter)
                    {
                        dc.DrawLine(new Pen(faint, 1), new Point(x, top), new Point(x, top + laneHeight));
                    }
                }
            }

            var points = _lanes[lane];
            var color = new SolidColorBrush(LaneColors[lane]);
            if (points.Length == 0)
            {
                double y = ToY(lane, 0.5);
                dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(60, LaneColors[lane].R, LaneColors[lane].G, LaneColors[lane].B)), 1)
                {
                    DashStyle = DashStyles.Dot
                }, new Point(Gutter, y), new Point(width, y));
                continue;
            }

            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                ctx.BeginFigure(new Point(ToX(points[0].Blicks), ToY(lane, points[0].Value)), false, false);
                for (int i = 1; i < points.Length; i++)
                {
                    ctx.LineTo(new Point(ToX(points[i].Blicks), ToY(lane, points[i].Value)), true, false);
                }
            }

            geometry.Freeze();
            dc.DrawGeometry(null, new Pen(color, 1.4), geometry);
            foreach (var point in points)
            {
                double x = ToX(point.Blicks);
                if (x >= Gutter - 1 && x <= width + 1)
                {
                    dc.DrawEllipse(color, null, new Point(x, ToY(lane, point.Value)), 1.8, 1.8);
                }
            }
        }
    }
}
