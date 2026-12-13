using VokalEdit.Core.Model;
using VokalEdit.Core.Pitch;

namespace VokalEdit.Core.Synth;

public sealed class RenderedAudio
{
    public RenderedAudio(float[] samples, int sampleRate)
    {
        Samples = samples;
        SampleRate = sampleRate;
    }

    public float[] Samples { get; }
    public int SampleRate { get; }
    public double DurationSeconds => SampleRate <= 0 ? 0 : Samples.Length / (double)SampleRate;
}

/// <summary>
/// A very small square/pulse wave synth. It plays the notes of a song as
/// 8-bit style tones and follows the pitch curve of each track.
/// </summary>
public sealed class PulseSynth
{
    public const int DefaultSampleRate = 44100;
    public const double DutyCycle = 0.25;
    public const double AttackSeconds = 0.008;
    public const double ReleaseSeconds = 0.05;

    public RenderedAudio Render(Song song, int sampleRate = DefaultSampleRate)
    {
        if (song is null)
        {
            throw new ArgumentNullException(nameof(song));
        }

        if (sampleRate < 8000)
        {
            throw new ArgumentOutOfRangeException(nameof(sampleRate));
        }

        double durationSeconds = song.Tempo.BlicksToSeconds(song.EndBlicks) + ReleaseSeconds + 0.05;
        int totalSamples = Math.Max(1, (int)Math.Ceiling(durationSeconds * sampleRate));
        var buffer = new float[totalSamples];

        foreach (var track in song.Tracks)
        {
            if (track.Notes.Count == 0)
            {
                continue;
            }

            var pitch = new PitchTrack(track, song.Tempo);
            foreach (var note in track.Notes.OrderBy(n => n.Start))
            {
                RenderNote(song.Tempo, pitch, note, buffer, sampleRate);
            }
        }

        // Soft clip so that overlapping notes do not click.
        for (int i = 0; i < buffer.Length; i++)
        {
            buffer[i] = (float)Math.Tanh(buffer[i]);
        }

        return new RenderedAudio(buffer, sampleRate);
    }

    private static void RenderNote(TempoMap tempo, PitchTrack pitchTrack, Note note, float[] buffer, int sampleRate)
    {
        double startSeconds = tempo.BlicksToSeconds(note.Start);
        double endSeconds = tempo.BlicksToSeconds(note.End);
        int firstSample = (int)Math.Floor(startSeconds * sampleRate);
        int lastSample = (int)Math.Ceiling((endSeconds + ReleaseSeconds) * sampleRate);
        lastSample = Math.Min(lastSample, buffer.Length - 1);

        double noteSeconds = Math.Max(0.001, endSeconds - startSeconds);
        double phase = 0;

        for (int sample = Math.Max(0, firstSample); sample <= lastSample; sample++)
        {
            double seconds = sample / (double)sampleRate;
            double blicks = tempo.SecondsToBlicks(seconds);
            double frequency = PitchNames.Frequency(pitchTrack.GetPitch(blicks));

            phase += frequency / sampleRate;
            if (phase >= 1)
            {
                phase -= Math.Floor(phase);
            }

            float wave = phase < DutyCycle ? 1f : -1f;

            double local = seconds - startSeconds;
            double envelope = 1;
            if (local < AttackSeconds)
            {
                envelope = local / AttackSeconds;
            }
            else if (seconds > endSeconds)
            {
                envelope = 1 - (seconds - endSeconds) / ReleaseSeconds;
            }
            else if (local > noteSeconds - 0.02)
            {
                // Small fade at the end of the note body to avoid a click.
                envelope = Math.Max(0, (noteSeconds - local) / 0.02);
            }

            if (envelope <= 0)
            {
                continue;
            }

            // Keep the level low; several notes can sound at the same time.
            buffer[sample] += wave * (float)(envelope * 0.18);
        }
    }
}
