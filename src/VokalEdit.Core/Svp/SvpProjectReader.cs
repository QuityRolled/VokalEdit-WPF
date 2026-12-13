using System.Text.Json.Nodes;
using VokalEdit.Core.Model;

namespace VokalEdit.Core.Svp;

internal static class SvpProjectReader
{
    public static int ReadVersion(JsonObject root)
    {
        var node = root["version"];
        if (node is JsonValue value)
        {
            if (value.TryGetValue<int>(out var version))
            {
                return version;
            }

            if (value.TryGetValue<string>(out var text) && int.TryParse(text, out var parsed))
            {
                return parsed;
            }
        }

        return 1;
    }

    public static Song Read(JsonObject root)
    {
        var song = new Song();

        var timeAxis = SvpJson.Object(root, "timeAxis") ?? SvpJson.Object(root, "time");

        var tempoPoints = new List<TempoPoint>();
        foreach (var tempo in SvpJson.Objects(SvpJson.Array(timeAxis, "tempo")))
        {
            double position = SvpJson.Number(tempo, "position") ?? 0;
            double bpm = SvpJson.Number(tempo, "beatPerMinute") ?? SvpJson.Number(tempo, "bpm") ?? 120;
            if (bpm > 0)
            {
                tempoPoints.Add(new TempoPoint(position, bpm));
            }
        }

        song.Tempo = new TempoMap(tempoPoints);

        foreach (var meter in SvpJson.Objects(SvpJson.Array(timeAxis, "measure")))
        {
            int index = SvpJson.Int(meter, "index") ?? 0;
            int numerator = Math.Max(1, SvpJson.Int(meter, "numerator") ?? 4);
            int denominator = Math.Max(1, SvpJson.Int(meter, "denominator") ?? 4);
            song.TimeSignatures.Add(new TimeSignature(index, numerator, denominator));
        }

        if (song.TimeSignatures.Count == 0)
        {
            song.TimeSignatures.Add(new TimeSignature(0, 4, 4));
        }

        var library = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var group in SvpJson.Objects(SvpJson.Array(root, "library")))
        {
            var uuid = SvpJson.String(group, "uuid") ?? SvpJson.String(group, "groupID");
            if (!string.IsNullOrEmpty(uuid))
            {
                library[uuid] = group;
            }
        }

        var tracks = SvpJson.Objects(SvpJson.Array(root, "tracks")).ToList();
        foreach (var trackNode in tracks)
        {
            song.Tracks.Add(ReadTrack(trackNode, library));
        }

        if (song.Tracks.Count == 0)
        {
            song.Tracks.Add(new SongTrack { Name = "Track 1" });
        }

        for (int i = 0; i < song.Tracks.Count; i++)
        {
            if (song.Tracks[i].DisplayOrder == 0)
            {
                song.Tracks[i].DisplayOrder = i;
            }
        }

        return song;
    }

    private static SongTrack ReadTrack(JsonObject trackNode, Dictionary<string, JsonObject> library)
    {
        var track = new SongTrack
        {
            Name = SvpJson.String(trackNode, "name") ?? "Track",
            Color = SvpJson.String(trackNode, "dispColor") ?? SvpJson.String(trackNode, "color") ?? "#4CC2FF",
            DisplayOrder = SvpJson.Int(trackNode, "dispOrder") ?? 0
        };

        var refs = CollectGroupReferences(trackNode, library);
        bool first = true;
        foreach (var reference in refs)
        {
            if (reference.Group is null)
            {
                continue;
            }

            var binding = new SvpNoteBinding
            {
                Group = reference.Group,
                StartBlicks = reference.StartBlicks,
                PitchOffset = reference.PitchOffset
            };

            track.PrimaryBinding ??= binding;
            if (first)
            {
                track.PitchOffsetSemitones = reference.PitchOffset;
                track.Singer = SvpJson.String(SvpJson.Object(reference.Reference, "database"), "name");

                // Curves are stored per note group. The first group is the one the
                // editor shows in detail; other groups keep their own data on save.
                ReadPitch(reference.Group, track, reference.StartBlicks);
                first = false;
            }

            ReadNotes(reference.Group, track, binding);
        }

        if (track.Notes.Count == 0)
        {
            // An instrumental or empty track: keep it visible, but do not edit its notes.
            track.IsInstrumental = refs.Count == 0 || IsInstrumentalRef(refs[0].Reference);
        }

        ReadTrackPitchCurve(trackNode, track);

        return track;
    }

    private static bool IsInstrumentalRef(JsonObject? reference) =>
        reference is not null && (SvpJson.Bool(reference, "isInstrumental") ?? false);

    private static List<(JsonObject? Group, JsonObject? Reference, long StartBlicks, int PitchOffset)> CollectGroupReferences(
        JsonObject trackNode,
        Dictionary<string, JsonObject> library)
    {
        var result = new List<(JsonObject?, JsonObject?, long, int)>();

        void AddReference(JsonObject? reference)
        {
            if (reference is null)
            {
                return;
            }

            var groupId = SvpJson.String(reference, "groupID");
            if (string.IsNullOrEmpty(groupId))
            {
                return;
            }

            if (!library.TryGetValue(groupId, out var group))
            {
                return;
            }

            long start = SvpJson.Long(reference, "blickOffset") ?? SvpJson.Long(reference, "timeOffset") ?? 0;
            int pitchOffset = SvpJson.Int(reference, "pitchOffset") ?? 0;

            if (result.Any(r => ReferenceEquals(r.Item1, group) && r.Item3 == start))
            {
                return;
            }

            result.Add((group, reference, start, pitchOffset));
        }

        var mainGroupNode = SvpJson.Object(trackNode, "mainGroup");
        if (mainGroupNode is not null && mainGroupNode["notes"] is JsonArray)
        {
            var mainRef = SvpJson.Object(trackNode, "mainRef");
            long start = SvpJson.Long(mainRef, "blickOffset") ?? 0;
            int pitchOffset = SvpJson.Int(mainRef, "pitchOffset") ?? 0;
            result.Add((mainGroupNode, mainRef, start, pitchOffset));
        }
        else if (mainGroupNode is not null && SvpJson.String(mainGroupNode, "groupID") is not null)
        {
            AddReference(mainGroupNode);
        }

        AddReference(SvpJson.Object(trackNode, "mainGroupSV2"));

        if (SvpJson.Array(trackNode, "groups") is { } groupArray)
        {
            foreach (var reference in SvpJson.Objects(groupArray))
            {
                AddReference(reference);
            }
        }

        return result;
    }

    private static void ReadNotes(JsonObject group, SongTrack track, SvpNoteBinding binding)
    {
        foreach (var noteNode in SvpJson.Objects(SvpJson.Array(group, "notes")))
        {
            var musicalType = SvpJson.String(noteNode, "musicalType");
            if (!string.IsNullOrEmpty(musicalType) && musicalType != "singing" && musicalType != "rap")
            {
                continue;
            }

            long onset = SvpJson.Long(noteNode, "onset") ?? 0;
            long duration = Math.Max(1, SvpJson.Long(noteNode, "duration") ?? 0);
            if (duration <= 0)
            {
                continue;
            }

            var attributes = SvpJson.Object(noteNode, "attributes") ?? SvpJson.Object(noteNode, "systemAttributes");

            var note = new Note
            {
                Start = onset + binding.StartBlicks,
                Duration = duration,
                Pitch = (SvpJson.Int(noteNode, "pitch") ?? 60) + binding.PitchOffset,
                Lyric = SvpJson.String(noteNode, "lyrics") ?? SvpJson.String(noteNode, "lyric") ?? "a",
                GlideInSeconds = SvpJson.Number(attributes, "tF0Left") ?? 0.04,
                GlideOutSeconds = SvpJson.Number(attributes, "tF0Right") ?? 0.04,
                Source = noteNode,
                Binding = binding
            };

            track.Notes.Add(note);
        }

        track.Notes.Sort((a, b) => a.Start.CompareTo(b.Start));
    }

    private static void ReadPitch(JsonObject group, SongTrack track, long startOffset)
    {
        var pitchDelta = SvpJson.Object(SvpJson.Object(group, "parameters"), "pitchDelta");
        if (pitchDelta is not null)
        {
            track.GroupPitchDelta = PitchCurve.FromFlatPoints(ReadFlatPoints(pitchDelta), startOffset);
        }

        var controls = SvpJson.Array(group, "pitchControls");
        if (controls is not null)
        {
            var points = new List<CurvePoint>();
            foreach (var control in SvpJson.Objects(controls))
            {
                long pos = SvpJson.Long(control, "pos") ?? 0;
                double pitch = SvpJson.Number(control, "pitch") ?? 0;
                points.Add(new CurvePoint(pos + startOffset, pitch));
            }

            if (points.Count >= 2)
            {
                track.PitchControls = points.OrderBy(p => p.PositionBlicks).ToList();
            }
        }
    }

    private static void ReadTrackPitchCurve(JsonObject trackNode, SongTrack track)
    {
        var pitchDelta = SvpJson.Object(SvpJson.Object(trackNode, "parameters"), "pitchDelta");
        if (pitchDelta is not null)
        {
            track.TrackPitchDelta = PitchCurve.FromFlatPoints(ReadFlatPoints(pitchDelta), 0, 1);
        }
    }

    internal static List<double> ReadFlatPoints(JsonObject curve)
    {
        var points = new List<double>();
        if (SvpJson.Array(curve, "points") is not { } array)
        {
            return points;
        }

        foreach (var node in array)
        {
            if (node is JsonValue value)
            {
                if (value.TryGetValue<double>(out var number))
                {
                    points.Add(number);
                }
                else if (value.TryGetValue<long>(out var integer))
                {
                    points.Add(integer);
                }
            }
        }

        return points;
    }
}
