using System.Text.Json.Nodes;

namespace VokalEdit.Core.Model;

/// <summary>A single editable note. Times are absolute blicks.</summary>
public sealed class Note
{
    public long Start { get; set; }
    public long Duration { get; set; }
    public int Pitch { get; set; } = 60;
    public string Lyric { get; set; } = "a";

    /// <summary>Pitch transition time at the start of the note, in seconds.</summary>
    public double GlideInSeconds { get; set; } = 0.04;

    /// <summary>Pitch transition time at the end of the note, in seconds.</summary>
    public double GlideOutSeconds { get; set; } = 0.04;

    public long End => Start + Math.Max(1, Duration);

    /// <summary>The JSON object this note came from, when the project was loaded.</summary>
    internal JsonObject? Source { get; set; }

    /// <summary>Where this note is stored in the project file.</summary>
    internal SvpNoteBinding? Binding { get; set; }

    /// <summary>Where this note is stored in a VOCALOID XML project.</summary>
    internal VocaloidNoteBinding? VocaloidBinding { get; set; }

    /// <summary>Where this note is stored in a CeVIO CCS/CCST document.</summary>
    internal CevioNoteBinding? CevioBinding { get; set; }

    public Note Clone() => new()
    {
        Start = Start,
        Duration = Duration,
        Pitch = Pitch,
        Lyric = Lyric,
        GlideInSeconds = GlideInSeconds,
        GlideOutSeconds = GlideOutSeconds,
        Source = Source,
        Binding = Binding,
        VocaloidBinding = VocaloidBinding,
        CevioBinding = CevioBinding
    };
}

/// <summary>Where a note lives in the original project file.</summary>
internal sealed class SvpNoteBinding
{
    public required JsonObject Group { get; init; }
    public long StartBlicks { get; init; }
    public int PitchOffset { get; init; }
}

public sealed class SongTrack
{
    public string Name { get; set; } = "Track 1";
    public string Color { get; set; } = "#4CC2FF";
    public int DisplayOrder { get; set; }
    public bool IsInstrumental { get; set; }
    public string? Singer { get; set; }

    public List<Note> Notes { get; } = new();

    /// <summary>Pitch offset curve stored on the note group, in cents, absolute blicks.</summary>
    public PitchCurve GroupPitchDelta { get; set; } = PitchCurve.Empty;

    /// <summary>Pitch offset curve stored on the track, in cents, absolute blicks.</summary>
    public PitchCurve TrackPitchDelta { get; set; } = PitchCurve.Empty;

    /// <summary>Absolute pitch control points (Synthesizer V Studio 2), in semitones.</summary>
    public List<CurvePoint> PitchControls { get; set; } = new();

    public int PitchOffsetSemitones { get; set; }

    /// <summary>Group used for new notes.</summary>
    internal SvpNoteBinding? PrimaryBinding { get; set; }

    /// <summary>Track and part used for new notes in a VOCALOID XML project.</summary>
    internal VocaloidTrackBinding? VocaloidBinding { get; set; }

    public long EndBlicks => Notes.Count == 0 ? 0 : Notes.Max(n => n.End);
}

public readonly record struct TimeSignature(int MeasureIndex, int Numerator, int Denominator)
{
    public double BeatsPerMeasure => Numerator;
}

public sealed class Song
{
    public List<SongTrack> Tracks { get; } = new();
    public TempoMap Tempo { get; set; } = new(Array.Empty<TempoPoint>());
    public List<TimeSignature> TimeSignatures { get; } = new();

    public long EndBlicks => Tracks.Count == 0 ? 0 : Tracks.Max(t => t.EndBlicks);

    /// <summary>Length shown in the piano roll, at least four bars.</summary>
    public long DisplayLengthBlicks
    {
        get
        {
            long end = EndBlicks;
            long bar = (long)(TempoMap.BlicksPerQuarter * BeatsPerMeasure);
            long minimum = bar * 4;
            return Math.Max(end + bar, minimum);
        }
    }

    public double BeatsPerMeasure => TimeSignatures.Count > 0 ? TimeSignatures[0].Numerator : 4;

    public double TempoBpm => Tempo.InitialBpm;

    public IEnumerable<Note> AllNotes => Tracks.SelectMany(t => t.Notes);

    public SongTrack EnsureTrack()
    {
        if (Tracks.Count == 0)
        {
            Tracks.Add(new SongTrack { Name = "Track 1" });
        }

        return Tracks[0];
    }
}
