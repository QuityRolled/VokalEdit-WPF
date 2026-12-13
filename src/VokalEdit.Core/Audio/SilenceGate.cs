namespace VokalEdit.Core.Audio;

/// <summary>Mutes quiet parts of the audio before analysis.</summary>
public static class SilenceGate
{
    public static AudioBuffer Apply(AudioBuffer audio, double thresholdDb)
    {
        if (double.IsNaN(thresholdDb) || thresholdDb >= 0)
        {
            return audio;
        }

        int frameSize = Math.Max(1, audio.SampleRate / 50); // 20 ms
        var samples = audio.Samples.ToArray();
        for (int start = 0; start < samples.Length; start += frameSize)
        {
            int end = Math.Min(samples.Length, start + frameSize);
            double sum = 0;
            for (int i = start; i < end; i++)
            {
                sum += samples[i] * samples[i];
            }

            double rms = Math.Sqrt(sum / Math.Max(1, end - start));
            double db = rms <= 1e-9 ? -120 : 20 * Math.Log10(rms);
            if (db < thresholdDb)
            {
                Array.Clear(samples, start, end - start);
            }
        }

        return new AudioBuffer(samples, audio.SampleRate);
    }
}
