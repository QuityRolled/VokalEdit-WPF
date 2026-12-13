using VokalEdit.Core.Model;
using VokalEdit.Core.Synth;

namespace VokalEdit.Tests;

public class SynthTests
{
    private const long Q = TestConstants.Quarter;

    private static Song SongWithNote(int pitch = 69, double detuneCents = 0)
    {
        var song = new Song { Tempo = new TempoMap() };
        var track = new SongTrack();
        track.Notes.Add(new Note { Start = 0, Duration = Q, Pitch = pitch });
        if (detuneCents != 0)
        {
            track.GroupPitchDelta = new PitchCurve(new[]
            {
                new CurvePoint(0, detuneCents),
                new CurvePoint(Q, detuneCents)
            });
        }

        song.Tracks.Add(track);
        return song;
    }

    [Fact]
    public void Rendered_audio_is_not_silent_inside_the_note()
    {
        var audio = new PulseSynth().Render(SongWithNote(), 44100);

        Assert.True(audio.DurationSeconds > 0.5);
        int end = (int)(0.4 * audio.SampleRate);
        float peak = audio.Samples.Take(end).Select(Math.Abs).Max();
        Assert.True(peak > 0.1f, $"peak was {peak}");
        Assert.All(audio.Samples.Take(end), sample => Assert.False(float.IsNaN(sample)));
    }

    [Fact]
    public void Sound_stops_after_the_note_and_release()
    {
        var audio = new PulseSynth().Render(SongWithNote(), 44100);
        int start = (int)(0.58 * audio.SampleRate);

        float peak = audio.Samples.Skip(start).Select(Math.Abs).Max();
        Assert.True(peak < 0.001f, $"tail peak was {peak}");
    }

    [Fact]
    public void Silence_for_a_song_without_notes()
    {
        var audio = new PulseSynth().Render(new Song { Tempo = new TempoMap() }, 22050);

        Assert.NotEmpty(audio.Samples);
        Assert.All(audio.Samples, sample => Assert.Equal(0f, sample));
    }

    [Fact]
    public void Pitch_curve_changes_the_rendered_frequency()
    {
        float[] normal = new PulseSynth().Render(SongWithNote(69), 44100).Samples;
        float[] bent = new PulseSynth().Render(SongWithNote(69, 1200), 44100).Samples;

        static int ZeroCrossings(float[] samples, int count)
        {
            int crossings = 0;
            for (int i = 1; i < count; i++)
            {
                if ((samples[i - 1] < 0 && samples[i] >= 0) || (samples[i - 1] >= 0 && samples[i] < 0))
                {
                    crossings++;
                }
            }

            return crossings;
        }

        int window = (int)(0.3 * 44100);
        int plain = ZeroCrossings(normal, window);
        int doubled = ZeroCrossings(bent, window);

        Assert.True(plain > 100, $"plain crossings {plain}");
        Assert.True(doubled > plain * 1.7, $"bent crossings {doubled} vs plain {plain}");
    }

    [Fact]
    public void Higher_pitches_produce_more_cycles()
    {
        static float[] Render(int pitch) => new PulseSynth().Render(SongWithNote(pitch), 44100).Samples;

        static int ZeroCrossings(float[] samples, int count)
        {
            int crossings = 0;
            for (int i = 1; i < count; i++)
            {
                if ((samples[i - 1] < 0 && samples[i] >= 0) || (samples[i - 1] >= 0 && samples[i] < 0))
                {
                    crossings++;
                }
            }

            return crossings;
        }

        int count = (int)(0.3 * 44100);
        Assert.True(ZeroCrossings(Render(81), count) > ZeroCrossings(Render(57), count));
    }
}
