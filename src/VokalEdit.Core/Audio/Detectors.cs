namespace VokalEdit.Core.Audio;

public interface IPitchDetector
{
    Task<PitchCurveData> DetectAsync(
        AudioBuffer audio,
        AudioToNotesOptions options,
        IProgress<double>? progress,
        CancellationToken cancellationToken);
}

public interface INoteDetector
{
    Task<IReadOnlyList<DetectedNote>> DetectAsync(
        AudioBuffer audio,
        AudioToNotesOptions options,
        IProgress<double>? progress,
        CancellationToken cancellationToken);
}

/// <summary>
/// A deterministic autocorrelation pitch tracker. It is used by tests and as a
/// last-resort fallback when the CREPE model cannot be loaded.
/// </summary>
public sealed class DspPitchDetector : IPitchDetector
{
    public const int FrameSize = 1024;
    public const int HopSize = 160;

    public Task<PitchCurveData> DetectAsync(
        AudioBuffer audio,
        AudioToNotesOptions options,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        return Task.Run(() => Detect(audio, options, progress, cancellationToken), cancellationToken);
    }

    public PitchCurveData Detect(
        AudioBuffer audio,
        AudioToNotesOptions options,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var frames = new List<PitchFrame>();
        int minLag = Math.Max(2, audio.SampleRate / 1200);
        int maxLag = Math.Min(FrameSize - 2, audio.SampleRate / 50);
        int total = Math.Max(1, (audio.Samples.Length - FrameSize) / HopSize + 1);

        for (int frameIndex = 0; frameIndex < total; frameIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int start = frameIndex * HopSize;
            if (start + FrameSize > audio.Samples.Length)
            {
                break;
            }

            double rms = 0;
            for (int i = 0; i < FrameSize; i++)
            {
                rms += audio.Samples[start + i] * audio.Samples[start + i];
            }

            rms = Math.Sqrt(rms / FrameSize);
            double time = (start + FrameSize / 2.0) / audio.SampleRate;
            if (rms < 1e-4)
            {
                frames.Add(new PitchFrame(time, 0, 0));
                continue;
            }

            double best = 0;
            int bestLag = 0;
            var correlations = new double[maxLag + 2];
            for (int lag = minLag; lag <= maxLag; lag++)
            {
                double numerator = 0;
                double left = 0;
                double right = 0;
                for (int i = 0; i < FrameSize - lag; i++)
                {
                    double a = audio.Samples[start + i];
                    double b = audio.Samples[start + i + lag];
                    numerator += a * b;
                    left += a * a;
                    right += b * b;
                }

                double denominator = Math.Sqrt(left * right);
                double correlation = denominator <= 1e-12 ? 0 : numerator / denominator;
                correlations[lag] = correlation;
                if (correlation > best)
                {
                    best = correlation;
                    bestLag = lag;
                }
            }

            // A pure tone also correlates at 2x, 3x ... its period. Pick the
            // first strong local peak, otherwise the tracker reports an octave
            // or more below the real pitch.
            double threshold = best * 0.85;
            for (int lag = minLag + 1; lag < maxLag; lag++)
            {
                if (correlations[lag] >= threshold &&
                    correlations[lag] >= correlations[lag - 1] &&
                    correlations[lag] >= correlations[lag + 1])
                {
                    bestLag = lag;
                    best = correlations[lag];
                    break;
                }
            }

            if (bestLag == 0 || best < 0.15)
            {
                frames.Add(new PitchFrame(time, 0, Math.Max(0, best)));
                continue;
            }

            double frequency = audio.SampleRate / (double)bestLag;
            double cents = PitchCurveData.FrequencyToCents(frequency);
            frames.Add(new PitchFrame(time, cents, Math.Clamp(best, 0, 1)));
            if (frameIndex % 32 == 0)
            {
                progress?.Report(frameIndex / (double)total);
            }
        }

        progress?.Report(1);
        return new PitchCurveData(frames);
    }
}

/// <summary>
/// Energy-based note segmentation for tests and for a clear fallback when the
/// Basic Pitch model is not available.
/// </summary>
public sealed class EnergyNoteDetector : INoteDetector
{
    private readonly DspPitchDetector _pitch = new();

    public Task<IReadOnlyList<DetectedNote>> DetectAsync(
        AudioBuffer audio,
        AudioToNotesOptions options,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        return Task.Run(() => Detect(audio, options, progress, cancellationToken), cancellationToken);
    }

    public IReadOnlyList<DetectedNote> Detect(
        AudioBuffer audio,
        AudioToNotesOptions options,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var curve = _pitch.Detect(audio, options, progress, cancellationToken);
        var notes = new List<DetectedNote>();
        DetectedNote? current = null;

        foreach (var frame in curve.Frames)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool voiced = frame.Confidence >= 0.2 && frame.Cents > 0;
            if (!voiced)
            {
                if (current is not null)
                {
                    notes.Add(current);
                    current = null;
                }

                continue;
            }

            if (current is null)
            {
                current = new DetectedNote
                {
                    StartSeconds = frame.TimeSeconds,
                    EndSeconds = frame.TimeSeconds,
                    MidiPitch = (int)Math.Round(frame.MidiPitch),
                    Cents = frame.Cents,
                    Confidence = frame.Confidence
                };
            }
            else
            {
                current.EndSeconds = frame.TimeSeconds;
                current.Confidence = Math.Max(current.Confidence, frame.Confidence);
            }
        }

        if (current is not null)
        {
            notes.Add(current);
        }

        progress?.Report(1);
        return notes;
    }
}
