namespace VokalEdit.Core.Audio;

/// <summary>One pitch estimate. Cents use MIDI note 69 = 6900 cents.</summary>
public readonly record struct PitchFrame(double TimeSeconds, double Cents, double Confidence)
{
    public double MidiPitch => Cents / 100.0;
}

/// <summary>A continuous pitch curve with a confidence value for every frame.</summary>
public sealed class PitchCurveData
{
    public PitchCurveData(IEnumerable<PitchFrame> frames)
    {
        Frames = frames.OrderBy(f => f.TimeSeconds).ToArray();
    }

    public IReadOnlyList<PitchFrame> Frames { get; }

    public bool IsEmpty => Frames.Count == 0;

    public double? CentsAt(double seconds)
    {
        if (Frames.Count == 0)
        {
            return null;
        }

        if (seconds <= Frames[0].TimeSeconds)
        {
            return Frames[0].Cents;
        }

        if (seconds >= Frames[^1].TimeSeconds)
        {
            return Frames[^1].Cents;
        }

        int low = 0;
        int high = Frames.Count - 1;
        while (high - low > 1)
        {
            int mid = (low + high) / 2;
            if (Frames[mid].TimeSeconds <= seconds)
            {
                low = mid;
            }
            else
            {
                high = mid;
            }
        }

        var a = Frames[low];
        var b = Frames[high];
        double span = b.TimeSeconds - a.TimeSeconds;
        if (span <= 0)
        {
            return b.Cents;
        }

        double t = (seconds - a.TimeSeconds) / span;
        return a.Cents + (b.Cents - a.Cents) * t;
    }

    public double? MedianCents(double startSeconds, double endSeconds, double minimumConfidence)
    {
        var values = Frames
            .Where(f => f.TimeSeconds >= startSeconds && f.TimeSeconds <= endSeconds &&
                        f.Confidence >= minimumConfidence)
            .Select(f => f.Cents)
            .OrderBy(c => c)
            .ToArray();

        if (values.Length == 0)
        {
            return null;
        }

        return values[values.Length / 2];
    }

    /// <summary>Moving average smoothing. Strength 0 keeps the curve unchanged.</summary>
    public PitchCurveData Smooth(double strength)
    {
        double amount = Math.Clamp(strength, 0, 1);
        return SmoothByRadius(amount <= 0 ? 0 : (int)Math.Round(amount * 8));
    }

    /// <summary>Wider smoothing that removes vibrato while keeping the note centre.</summary>
    public PitchCurveData SmoothVibrato(double strength)
    {
        double amount = Math.Clamp(strength, 0, 1);
        return SmoothByRadius(amount <= 0 ? 0 : (int)Math.Round(amount * 24));
    }

    private PitchCurveData SmoothByRadius(int radius)
    {
        if (radius <= 0 || Frames.Count < 3)
        {
            return this;
        }

        var smoothed = new PitchFrame[Frames.Count];
        for (int i = 0; i < Frames.Count; i++)
        {
            double sum = 0;
            double weight = 0;
            for (int j = Math.Max(0, i - radius); j <= Math.Min(Frames.Count - 1, i + radius); j++)
            {
                double w = 1.0 - Math.Abs(i - j) / (double)(radius + 1);
                sum += Frames[j].Cents * w;
                weight += w;
            }

            var frame = Frames[i];
            smoothed[i] = frame with { Cents = weight > 0 ? sum / weight : frame.Cents };
        }

        return new PitchCurveData(smoothed);
    }

    public static double MidiToCents(double midi) => midi * 100.0;

    public static double CentsToMidi(double cents) => cents / 100.0;

    public static double FrequencyToCents(double frequency) =>
        frequency <= 0 ? 0 : 6900 + 1200 * Math.Log2(frequency / 440.0);
}
