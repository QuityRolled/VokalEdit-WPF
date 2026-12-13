namespace VokalEdit.Core.Model;

/// <summary>
/// One tempo change. Positions and durations use Synthesizer V "blicks".
/// </summary>
public readonly record struct TempoPoint(double PositionBlicks, double Bpm);

/// <summary>
/// Converts between blicks and seconds, honouring tempo changes.
/// Synthesizer V uses 705600000 blicks per quarter note.
/// </summary>
public sealed class TempoMap
{
    public const double BlicksPerQuarter = 705_600_000d;

    private readonly List<TempoPoint> _points;

    public TempoMap(IEnumerable<TempoPoint>? points = null)
    {
        var list = (points ?? Enumerable.Empty<TempoPoint>())
            .Where(p => p.Bpm > 0 && !double.IsNaN(p.PositionBlicks))
            .OrderBy(p => p.PositionBlicks)
            .ToList();

        if (list.Count == 0)
        {
            list.Add(new TempoPoint(0, 120));
        }
        else if (list[0].PositionBlicks > 0)
        {
            list.Insert(0, new TempoPoint(0, list[0].Bpm));
        }

        _points = list;
    }

    public IReadOnlyList<TempoPoint> Points => _points;

    public double InitialBpm => _points[0].Bpm;

    /// <summary>Tempo at a blick position (steps apply from their own position onwards).</summary>
    public double BpmAt(double blicks)
    {
        var index = FindSegment(blicks);
        return _points[index].Bpm;
    }

    /// <summary>Blicks that pass in one second at the given position.</summary>
    public double BlicksPerSecondAt(double blicks) => BpmAt(blicks) * BlicksPerQuarter / 60.0;

    public double BlicksToSeconds(double blicks)
    {
        if (blicks <= 0)
        {
            return 0;
        }

        double seconds = 0;
        for (int i = 0; i < _points.Count; i++)
        {
            double segmentStart = _points[i].PositionBlicks;
            if (segmentStart >= blicks)
            {
                break;
            }

            double segmentEnd = i + 1 < _points.Count ? Math.Min(_points[i + 1].PositionBlicks, blicks) : blicks;
            double length = segmentEnd - segmentStart;
            if (length <= 0)
            {
                continue;
            }

            seconds += length / (BlicksPerQuarter * _points[i].Bpm / 60.0);
        }

        return seconds;
    }

    public double SecondsToBlicks(double seconds)
    {
        if (seconds <= 0)
        {
            return 0;
        }

        double remaining = seconds;
        for (int i = 0; i < _points.Count; i++)
        {
            double segmentStart = _points[i].PositionBlicks;
            double blicksPerSecond = _points[i].Bpm * BlicksPerQuarter / 60.0;
            double segmentEnd = i + 1 < _points.Count ? _points[i + 1].PositionBlicks : double.PositiveInfinity;
            double segmentSeconds = (segmentEnd - segmentStart) / blicksPerSecond;

            if (remaining <= segmentSeconds || double.IsInfinity(segmentSeconds))
            {
                return segmentStart + remaining * blicksPerSecond;
            }

            remaining -= segmentSeconds;
        }

        return _points[^1].PositionBlicks;
    }

    private int FindSegment(double blicks)
    {
        int index = 0;
        for (int i = 0; i < _points.Count; i++)
        {
            if (_points[i].PositionBlicks <= blicks)
            {
                index = i;
            }
            else
            {
                break;
            }
        }

        return index;
    }
}
