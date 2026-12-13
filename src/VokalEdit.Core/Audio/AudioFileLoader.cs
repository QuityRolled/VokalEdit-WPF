using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using NAudio.Vorbis;

namespace VokalEdit.Core.Audio;

/// <summary>
/// Decodes WAV, MP3, FLAC and OGG with NAudio, downmixes to mono and resamples
/// to 16 kHz for the pitch and note models.
/// </summary>
public static class AudioFileLoader
{
    public const int ModelSampleRate = 16_000;

    public static AudioBuffer Load(string path, int targetSampleRate = ModelSampleRate)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Choose an audio file.", nameof(path));
        }

        if (!File.Exists(path))
        {
            throw new FileNotFoundException("The audio file was not found.", path);
        }

        string extension = Path.GetExtension(path).ToLowerInvariant();
        using WaveStream reader = CreateReader(path, extension);
        ISampleProvider provider = reader.ToSampleProvider();
        int channels = provider.WaveFormat.Channels;
        int sourceRate = provider.WaveFormat.SampleRate;

        var interleaved = ReadAll(provider);
        var mono = Resampler.Downmix(interleaved, channels);
        var resampled = Resampler.Resample(mono, sourceRate, targetSampleRate);
        return new AudioBuffer(resampled, targetSampleRate);
    }

    private static WaveStream CreateReader(string path, string extension)
    {
        try
        {
            return extension switch
            {
                ".wav" => new WaveFileReader(path),
                ".mp3" => new Mp3FileReader(path),
                ".ogg" => new VorbisWaveReader(path),
                ".flac" => new MediaFoundationReader(path),
                _ => new AudioFileReader(path)
            };
        }
        catch (Exception ex) when (ex is not IOException)
        {
            throw new InvalidDataException(
                $"Could not read this {extension} audio file. Try a WAV file. {ex.Message}", ex);
        }
    }

    private static float[] ReadAll(ISampleProvider provider)
    {
        var samples = new List<float>(Math.Max(4096, (int)(provider.WaveFormat.SampleRate * 2)));
        var buffer = new float[8192];
        int read;
        while ((read = provider.Read(buffer, 0, buffer.Length)) > 0)
        {
            samples.AddRange(buffer.AsSpan(0, read).ToArray());
        }

        return samples.ToArray();
    }
}
