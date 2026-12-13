using VokalEdit.Core.Model;

namespace VokalEdit.Core.Pitch;

/// <summary>
/// Gives the sounding pitch of a track at any time. It combines the note pitch,
/// the pitch offset curves of the project and the portamento between notes.
/// The result is a MIDI pitch that can be fractional (for example 60.42).
/// </summary>
public sealed class PitchTrack
{
    private readonly SongTrack _track;
    private readonly TempoMap _tempo;
    private readonly Note[] _notes;

    public PitchTrack(SongTrack track, TempoMap tempo)
    {
        _track = track;
        _tempo = tempo;
        _notes = track.Notes.OrderBy(n => n.Start).ThenBy(n => n.Pitch).ToArray();
    }

    public SongTrack Track => _track;

    public IReadOnlyList<Note> Notes => _notes;

    /// <summary>Pitch offset from the curves, in semitones.</summary>
    public double OffsetAt(double blicks)
    {
        double cents = _track.GroupPitchDelta.Evaluate(blicks) + _track.TrackPitchDelta.Evaluate(blicks);
        return cents / 100.0 + _track.PitchOffsetSemitones;
    }

    public double GetPitch(double blicks)
    {
        double offset = OffsetAt(blicks);
        int index = FindNoteIndex(blicks);

        if (_track.PitchControls.Count >= 2)
        {
            // Studio 2 writes an absolute pitch line. It already contains portamento.
            double absolute = EvaluateControls(blicks);
            return absolute + offset;
        }

        if (index < 0)
        {
            if (_notes.Length == 0)
            {
                return offset;
            }

            double edge = blicks < _notes[0].Start ? _notes[0].Pitch : _notes[^1].Pitch;
            return edge + offset;
        }

        var note = _notes[index];
        double basePitch = note.Pitch;

        // Glide in from the previous note.
        if (index > 0)
        {
            var previous = _notes[index - 1];
            double gap = _tempo.BlicksToSeconds(note.Start) - _tempo.BlicksToSeconds(previous.End);
            double glideBlicks = SecondsToBlicks(note.Start, note.GlideInSeconds);
            if (gap >= 0 && gap <= 0.35 && glideBlicks > 1 && blicks < note.Start + glideBlicks)
            {
                double t = (blicks - note.Start) / glideBlicks;
                basePitch = LerpSmooth(previous.Pitch, note.Pitch, t);
            }
        }

        // Glide out towards the next note.
        if (index + 1 < _notes.Length)
        {
            var next = _notes[index + 1];
            double gap = _tempo.BlicksToSeconds(next.Start) - _tempo.BlicksToSeconds(note.End);
            double glideBlicks = SecondsToBlicks(note.End, note.GlideOutSeconds);
            if (gap >= 0 && gap <= 0.35 && glideBlicks > 1 && blicks > note.End - glideBlicks)
            {
                double t = (blicks - (note.End - glideBlicks)) / glideBlicks;
                basePitch = LerpSmooth(note.Pitch, next.Pitch, t);
            }
        }

        return basePitch + offset;
    }

    /// <summary>Pitch movement in cents relative to the note pitch, for the pitch line display.</summary>
    public double GetCentOffset(double blicks)
    {
        int index = FindNoteIndex(blicks);
        if (index < 0)
        {
            return 0;
        }

        return (GetPitch(blicks) - _notes[index].Pitch) * 100.0;
    }

    public int? NoteIndexAt(double blicks)
    {
        int index = FindNoteIndex(blicks);
        return index < 0 ? null : index;
    }

    public bool IsInNote(double blicks) => FindNoteIndex(blicks) >= 0;

    private double SecondsToBlicks(long atBlicks, double seconds)
    {
        double perSecond = _tempo.BlicksPerSecondAt(atBlicks);
        return Math.Max(0, seconds * perSecond);
    }

    private static double LerpSmooth(double a, double b, double t)
    {
        double clamped = Math.Clamp(t, 0, 1);
        double smooth = clamped * clamped * (3 - 2 * clamped);
        return a + (b - a) * smooth;
    }

    private double EvaluateControls(double blicks)
    {
        var points = _track.PitchControls;
        if (points.Count == 0)
        {
            return 0;
        }

        if (blicks <= points[0].PositionBlicks)
        {
            return points[0].Value;
        }

        if (blicks >= points[^1].PositionBlicks)
        {
            return points[^1].Value;
        }

        int low = 0;
        int high = points.Count - 1;
        while (high - low > 1)
        {
            int mid = (low + high) / 2;
            if (points[mid].PositionBlicks <= blicks)
            {
                low = mid;
            }
            else
            {
                high = mid;
            }
        }

        var a = points[low];
        var b = points[high];
        double span = b.PositionBlicks - a.PositionBlicks;
        if (span <= 0)
        {
            return b.Value;
        }

        double t = (blicks - a.PositionBlicks) / span;
        return a.Value + (b.Value - a.Value) * t;
    }

    private int FindNoteIndex(double blicks)
    {
        for (int i = 0; i < _notes.Length; i++)
        {
            if (blicks >= _notes[i].Start && blicks < _notes[i].End)
            {
                return i;
            }
        }

        return -1;
    }
}
