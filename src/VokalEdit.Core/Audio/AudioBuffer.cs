namespace VokalEdit.Core.Audio;

/// <summary>Mono audio samples in the range -1..1.</summary>
public sealed class AudioBuffer
{
    public AudioBuffer(float[] samples, int sampleRate)
    {
        if (sampleRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sampleRate));
        }

        Samples = samples ?? throw new ArgumentNullException(nameof(samples));
        SampleRate = sampleRate;
    }

    public float[] Samples { get; }
    public int SampleRate { get; }
    public double DurationSeconds => Samples.Length / (double)SampleRate;

    public AudioBuffer ResampleTo(int sampleRate)
    {
        if (sampleRate == SampleRate)
        {
            return this;
        }

        return new AudioBuffer(Resampler.Resample(Samples, SampleRate, sampleRate), sampleRate);
    }
}
