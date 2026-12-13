using VokalEdit.Core.Model;

namespace VokalEdit.Core.Audio;

/// <summary>The editable result of one analysis. Nothing is committed until the caller applies it.</summary>
public sealed class AudioToNotesResult
{
    public AudioToNotesResult(
        IReadOnlyList<DetectedNote> notes,
        PitchCurveData pitchCurve,
        AudioBuffer audio,
        TempoMap tempo)
    {
        Notes = notes;
        PitchCurve = pitchCurve;
        Audio = audio;
        Tempo = tempo;
    }

    public IReadOnlyList<DetectedNote> Notes { get; }
    public PitchCurveData PitchCurve { get; }
    public AudioBuffer Audio { get; }
    public TempoMap Tempo { get; }

    public Song CreateSong(string trackName = "Audio to Notes")
    {
        var song = new Song
        {
            Tempo = new TempoMap(Tempo.Points)
        };
        song.TimeSignatures.Add(new TimeSignature(0, 4, 4));
        song.Tracks.Add(CreateTrack(trackName));
        return song;
    }

    public SongTrack CreateTrack(string trackName = "Audio to Notes")
    {
        var track = new SongTrack
        {
            Name = trackName,
            Color = "#F0A24C"
        };

        foreach (var detected in Notes.OrderBy(n => n.StartSeconds))
        {
            long start = (long)Tempo.SecondsToBlicks(detected.StartSeconds);
            long end = (long)Tempo.SecondsToBlicks(detected.EndSeconds);
            track.Notes.Add(new Note
            {
                Start = start,
                Duration = Math.Max(1, end - start),
                Pitch = Math.Clamp(detected.MidiPitch, 0, 127),
                Lyric = "a"
            });
        }

        track.GroupPitchDelta = BuildPitchDelta(track);
        return track;
    }

    private PitchCurve BuildPitchDelta(SongTrack track)
    {
        var points = new List<CurvePoint>();
        foreach (var note in track.Notes)
        {
            double startSeconds = Tempo.BlicksToSeconds(note.Start);
            double endSeconds = Tempo.BlicksToSeconds(note.End);
            var frames = PitchCurve.Frames
                .Where(f => f.TimeSeconds >= startSeconds && f.TimeSeconds <= endSeconds && f.Confidence > 0)
                .ToArray();

            if (frames.Length == 0)
            {
                continue;
            }

            foreach (var frame in frames)
            {
                long blicks = (long)Tempo.SecondsToBlicks(frame.TimeSeconds);
                points.Add(new CurvePoint(blicks, frame.Cents - note.Pitch * 100.0));
            }
        }

        return points.Count == 0
            ? VokalEdit.Core.Model.PitchCurve.Empty
            : new VokalEdit.Core.Model.PitchCurve(points);
    }
}
