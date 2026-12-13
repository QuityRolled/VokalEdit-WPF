namespace VokalEdit.Core.Audio;

/// <summary>
/// Sample-rate conversion and channel downmix. The resampler uses a windowed
/// sinc kernel so that pitch and timing stay accurate for the models.
/// </summary>
public static class Resampler
{
    private const int Taps = 16;

    public static float[] Downmix(float[] interleaved, int channels)
    {
        if (channels <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(channels));
        }

        if (channels == 1)
        {
            return interleaved.ToArray();
        }

        int frames = interleaved.Length / channels;
        var mono = new float[frames];
        for (int frame = 0; frame < frames; frame++)
        {
            double sum = 0;
            for (int channel = 0; channel < channels; channel++)
            {
                sum += interleaved[frame * channels + channel];
            }

            mono[frame] = (float)(sum / channels);
        }

        return mono;
    }

    public static float[] Resample(float[] input, int inputRate, int outputRate)
    {
        if (inputRate <= 0 || outputRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(inputRate));
        }

        if (inputRate == outputRate || input.Length == 0)
        {
            return input.ToArray();
        }

        double ratio = outputRate / (double)inputRate;
        int outputLength = Math.Max(1, (int)Math.Round(input.Length * ratio));
        var output = new float[outputLength];
        double cutoff = Math.Min(1.0, ratio) * 0.96;
        double scale = Math.Min(1.0, ratio);

        for (int i = 0; i < outputLength; i++)
        {
            double center = i / ratio;
            int first = (int)Math.Floor(center) - Taps + 1;
            int last = (int)Math.Floor(center) + Taps;
            double sum = 0;
            double weightSum = 0;

            for (int j = first; j <= last; j++)
            {
                if (j < 0 || j >= input.Length)
                {
                    continue;
                }

                double distance = center - j;
                double x = distance * cutoff;
                double sinc = Math.Abs(x) < 1e-9 ? 1.0 : Math.Sin(Math.PI * x) / (Math.PI * x);
                double window = 0.5 + 0.5 * Math.Cos(Math.PI * distance / Taps);
                if (Math.Abs(distance) > Taps)
                {
                    window = 0;
                }

                double weight = sinc * window;
                sum += input[j] * weight;
                weightSum += weight;
            }

            output[i] = weightSum == 0 ? 0 : (float)(sum / weightSum * scale);
        }

        return output;
    }
}
