using VokalEdit.Core.Model;
using VokalEdit.Core.Pitch;

namespace VokalEdit.Tests;

public class PitchMathTests
{
    private const long Q = TestConstants.Quarter;

    [Fact]
    public void Tempo_map_converts_quarters_to_seconds()
    {
        var tempo = new TempoMap();

        Assert.Equal(120, tempo.InitialBpm);
        Assert.Equal(0.5, tempo.BlicksToSeconds(Q), 6);
        Assert.Equal(2.0, tempo.BlicksToSeconds(4 * Q), 6);
        Assert.Equal(2 * Q, tempo.SecondsToBlicks(1.0), 3);
    }

    [Fact]
    public void Tempo_map_handles_tempo_changes()
    {
        var tempo = new TempoMap(new[]
        {
            new TempoPoint(0, 120),
            new TempoPoint(4 * Q, 60)
        });

        // Four quarters at 120 BPM = 2 s, four more at 60 BPM = 4 s.
        Assert.Equal(2.0, tempo.BlicksToSeconds(4 * Q), 6);
        Assert.Equal(6.0, tempo.BlicksToSeconds(8 * Q), 6);
        Assert.Equal(8 * Q, tempo.SecondsToBlicks(6.0), 3);
        Assert.Equal(60, tempo.BpmAt(5 * Q));
    }

    [Fact]
    public void Curve_interpolates_between_points()
    {
        var curve = new PitchCurve(new[]
        {
            new CurvePoint(0, 0),
            new CurvePoint(Q, 100)
        });

        Assert.Equal(0, curve.Evaluate(-Q), 6);
        Assert.Equal(50, curve.Evaluate(Q / 2.0), 6);
        Assert.Equal(100, curve.Evaluate(10 * Q), 6);
    }

    [Fact]
    public void Flat_points_are_scaled_and_offset()
    {
        var curve = PitchCurve.FromFlatPoints(new double[] { 0, 0, 100, 2 }, offsetBlicks: 10, scale: 100);

        Assert.Equal(2, curve.Points.Count);
        Assert.Equal(0, curve.Evaluate(10), 6);
        Assert.Equal(100, curve.Evaluate(60), 6);
    }

    [Fact]
    public void Note_pitch_is_used_without_curves()
    {
        var track = new SongTrack();
        track.Notes.Add(new Note { Start = 0, Duration = Q, Pitch = 60 });
        var pitch = new PitchTrack(track, new TempoMap());

        Assert.Equal(60, pitch.GetPitch(0), 6);
        Assert.Equal(60, pitch.GetPitch(Q / 2.0), 6);
        Assert.False(pitch.IsInNote(2 * Q));
    }

    [Fact]
    public void Pitch_delta_curve_moves_the_note_pitch()
    {
        var track = new SongTrack
        {
            GroupPitchDelta = new PitchCurve(new[] { new CurvePoint(0, 0), new CurvePoint(Q, 200) }),
            TrackPitchDelta = new PitchCurve(new[] { new CurvePoint(0, -50), new CurvePoint(Q, -50) })
        };
        track.Notes.Add(new Note { Start = 0, Duration = Q, Pitch = 60 });
        var pitch = new PitchTrack(track, new TempoMap());

        Assert.Equal(59.5, pitch.GetPitch(0), 6);
        Assert.Equal(61.5, pitch.GetPitch(Q), 6); // at the exact end the previous note still applies
        Assert.Equal(60.5, pitch.GetPitch(Q / 2.0), 6);
    }

    [Fact]
    public void Portamento_glides_from_the_previous_note()
    {
        var track = new SongTrack();
        track.Notes.Add(new Note { Start = 0, Duration = Q, Pitch = 60, GlideInSeconds = 0.04 });
        track.Notes.Add(new Note { Start = Q, Duration = Q, Pitch = 64, GlideInSeconds = 0.04 });
        var tempo = new TempoMap();
        var pitch = new PitchTrack(track, tempo);

        long glideBlicks = (long)(0.04 * tempo.BlicksPerSecondAt(Q));
        Assert.True(glideBlicks > 1000, "the glide window must be a usable length");

        Assert.Equal(64, pitch.GetPitch(Q + glideBlicks + 1000), 6);
        Assert.True(pitch.GetPitch(Q + glideBlicks / 4) < 62, "pitch should still be near the previous note");
        Assert.True(pitch.GetPitch(Q + glideBlicks / 2) > 61.5, "pitch should move towards the new note");
    }

    [Fact]
    public void Portamento_glides_out_before_the_note_ends()
    {
        var track = new SongTrack();
        track.Notes.Add(new Note { Start = 0, Duration = Q, Pitch = 60, GlideOutSeconds = 0.04 });
        track.Notes.Add(new Note { Start = Q, Duration = Q, Pitch = 72, GlideInSeconds = 0.001, GlideOutSeconds = 0.001 });
        var tempo = new TempoMap();
        var pitch = new PitchTrack(track, tempo);

        double nearEnd = pitch.GetPitch(Q - 1000);
        Assert.True(nearEnd > 66, $"pitch at the end of the note should move towards the next note, got {nearEnd}");
    }

    [Fact]
    public void Absolute_pitch_controls_win_over_note_pitch()
    {
        var track = new SongTrack
        {
            PitchControls = new List<CurvePoint>
            {
                new(0, 63),
                new(2 * Q, 67)
            }
        };
        track.Notes.Add(new Note { Start = 0, Duration = 2 * Q, Pitch = 60 });
        var pitch = new PitchTrack(track, new TempoMap());

        Assert.Equal(63, pitch.GetPitch(0), 3);
        Assert.Equal(65, pitch.GetPitch(Q), 3);
        Assert.Equal(67, pitch.GetPitch(2 * Q), 3);
    }

    [Fact]
    public void Note_names_are_correct()
    {
        Assert.Equal("C4", PitchNames.Name(60));
        Assert.Equal("A4", PitchNames.Name(69));
        Assert.Equal("C#4", PitchNames.Name(61));
        Assert.Equal(440.0, PitchNames.Frequency(69), 6);
        Assert.True(PitchNames.IsBlackKey(61));
        Assert.False(PitchNames.IsBlackKey(60));
    }
}
