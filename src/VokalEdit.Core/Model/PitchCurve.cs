namespace VokalEdit.Core.Model;

public readonly record struct CurvePoint(double PositionBlicks, double Value);

/// <summary>
/// A value curve with linear interpolation, used for pitch deltas (in cents)
/// and for absolute pitch control points (in semitones).
/// </summary>
public sealed class PitchCurve
{
    private readonly CurvePoint[] _points;

    public PitchCurve(IEnumerable<CurvePoint> points, double defaultValue = 0)
    {
        _points = points
            .Where(p => !double.IsNaN(p.PositionBlicks) && !double.IsNaN(p.Value))
            .OrderBy(p => p.PositionBlicks)
            .ToArray();
        DefaultValue = defaultValue;
    }

    public static PitchCurve Empty { get; } = new(Array.Empty<CurvePoint>(), 0);

    public IReadOnlyList<CurvePoint> Points => _points;

    public double DefaultValue { get; }

    public bool IsEmpty => _points.Length == 0;

    /// <summary>
    /// Parses the flat point array Synthesizer V uses: [x, y, x, y, ...].
    /// </summary>
    public static PitchCurve FromFlatPoints(IEnumerable<double>? flatPoints, double offsetBlicks = 0, double scale = 1)
    {
        if (flatPoints is null)
        {
            return Empty;
        }

        var values = flatPoints.ToArray();
        var points = new List<CurvePoint>(values.Length / 2);
        for (int i = 0; i + 1 < values.Length; i += 2)
        {
            points.Add(new CurvePoint(values[i] + offsetBlicks, values[i + 1] * scale));
        }

        return new PitchCurve(points);
    }

    public double Evaluate(double positionBlicks)
    {
        if (_points.Length == 0)
        {
            return DefaultValue;
        }

        if (positionBlicks <= _points[0].PositionBlicks)
        {
            return _points[0].Value;
        }

        if (positionBlicks >= _points[^1].PositionBlicks)
        {
            return _points[^1].Value;
        }

        int low = 0;
        int high = _points.Length - 1;
        while (high - low > 1)
        {
            int mid = (low + high) / 2;
            if (_points[mid].PositionBlicks <= positionBlicks)
            {
                low = mid;
            }
            else
            {
                high = mid;
            }
        }

        var a = _points[low];
        var b = _points[high];
        double span = b.PositionBlicks - a.PositionBlicks;
        if (span <= 0)
        {
            return b.Value;
        }

        double t = (positionBlicks - a.PositionBlicks) / span;
        return a.Value + (b.Value - a.Value) * t;
    }

    /// <summary>True when the curve has at least one point inside the range.</summary>
    public bool Covers(double startBlicks, double endBlicks)
    {
        return _points.Any(p => p.PositionBlicks >= startBlicks && p.PositionBlicks <= endBlicks);
    }
}
