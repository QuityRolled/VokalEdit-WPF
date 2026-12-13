using System.IO;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using VokalEdit.Core.Synth;

namespace VokalEdit.App.Services;

/// <summary>Plays one rendered buffer through the default Windows audio device.</summary>
public sealed class AudioPlayer : IDisposable
{
    private WaveOutEvent? _output;
    private VolumeSampleProvider? _volumeProvider;
    private RawSourceWaveStream? _rawStream;
    private MemoryStream? _pcmStream;
    private int _sampleRate;

    public bool IsPlaying => _output?.PlaybackState == PlaybackState.Playing;

    public double DurationSeconds { get; private set; }

    public double PositionSeconds
    {
        get
        {
            if (_output is null || _sampleRate <= 0)
            {
                return 0;
            }

            try
            {
                return _output.GetPosition() / 2.0 / _sampleRate; // 16-bit mono
            }
            catch (ObjectDisposedException)
            {
                return 0;
            }
        }
    }

    public void Play(RenderedAudio audio, double volume)
    {
        Stop();

        _sampleRate = audio.SampleRate;
        DurationSeconds = audio.DurationSeconds;

        byte[] pcm = ToPcm16(audio.Samples);
        _pcmStream = new MemoryStream(pcm, writable: false);
        _rawStream = new RawSourceWaveStream(_pcmStream, new WaveFormat(audio.SampleRate, 16, 1));
        _volumeProvider = new VolumeSampleProvider(_rawStream.ToSampleProvider())
        {
            Volume = (float)Math.Clamp(volume, 0, 1)
        };

        _output = new WaveOutEvent { DesiredLatency = 100 };
        _output.Init(_volumeProvider);
        _output.Play();
    }

    public void SetVolume(double volume)
    {
        if (_volumeProvider is not null)
        {
            _volumeProvider.Volume = (float)Math.Clamp(volume, 0, 1);
        }
    }

    public void Stop()
    {
        if (_output is not null)
        {
            try
            {
                _output.Stop();
            }
            catch (ObjectDisposedException)
            {
                // already gone
            }

            _output.Dispose();
            _output = null;
        }

        _volumeProvider = null;
        _rawStream?.Dispose();
        _rawStream = null;
        _pcmStream?.Dispose();
        _pcmStream = null;
    }

    public void Dispose() => Stop();

    private static byte[] ToPcm16(float[] samples)
    {
        var bytes = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
        {
            float value = Math.Clamp(samples[i], -1f, 1f);
            short pcm = (short)(value * short.MaxValue);
            bytes[i * 2] = (byte)(pcm & 0xFF);
            bytes[i * 2 + 1] = (byte)((pcm >> 8) & 0xFF);
        }

        return bytes;
    }
}
