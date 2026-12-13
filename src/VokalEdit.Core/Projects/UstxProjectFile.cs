using System.Globalization;
using System.Text;
using VokalEdit.Core.Model;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace VokalEdit.Core.Projects;

/// <summary>
/// An OpenUtau .ustx project (YAML). The YAML representation is edited in
/// place, so unknown keys, key order and unrelated sections survive a save.
/// Note positions and durations are ticks at the project resolution.
/// </summary>
public sealed class UstxProjectFile : IEditorProject
{
    private readonly YamlStream _yaml;
    private readonly YamlMappingNode _root;
    private readonly int _resolution;
    private readonly Encoding _encoding;
    private readonly bool _hasBom;
    private readonly string _newLine;
    private readonly bool _hadDocumentStart;
    private readonly List<UstxPart> _parts = new();
    private readonly Dictionary<Note, UstxNoteSource> _sources = new();

    private UstxProjectFile(byte[] bytes)
    {
        string text = TextEncodings.Decode(bytes, out var encoding, out bool hasBom, out _);
        _encoding = encoding;
        _hasBom = hasBom;
        _newLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        _hadDocumentStart = text.TrimStart().StartsWith("---", StringComparison.Ordinal);

        _yaml = new YamlStream();
        try
        {
            _yaml.Load(new StringReader(text));
        }
        catch (YamlException ex)
        {
            throw new InvalidDataException("The OpenUtau project is not valid YAML: " + ex.Message, ex);
        }

        if (_yaml.Documents.Count == 0 || _yaml.Documents[0].RootNode is not YamlMappingNode root)
        {
            throw new InvalidDataException("The OpenUtau project has no YAML mapping at its root.");
        }

        _root = root;
        _resolution = (int)(GetLong(_root, "resolution") ?? UstTiming.TicksPerQuarter);
        if (_resolution <= 0)
        {
            throw new InvalidDataException("The OpenUtau project has an invalid tick resolution.");
        }

        Song = new Song();
        ReadTempo();
        ReadTimeSignatures();
        ReadTracks();
        ReadParts();
    }

    public Song Song { get; }

    public string? FilePath { get; private set; }

    public string FileName => string.IsNullOrEmpty(FilePath) ? "Untitled.ustx" : Path.GetFileName(FilePath);

    public string FileExtension => ".ustx";

    public int Resolution => _resolution;

    public static UstxProjectFile Load(string path)
    {
        var project = new UstxProjectFile(File.ReadAllBytes(path)) { FilePath = path };
        return project;
    }

    public void Save(string? path = null)
    {
        string target = path ?? FilePath ?? throw new InvalidOperationException("No file path to save to.");
        ApplySong();

        using var writer = new StringWriter();
        _yaml.Save(writer, assignAnchors: false);
        string text = writer.ToString();

        if (!_hadDocumentStart)
        {
            if (text.StartsWith("---\r\n", StringComparison.Ordinal))
            {
                text = text[5..];
            }
            else if (text.StartsWith("---\n", StringComparison.Ordinal))
            {
                text = text[4..];
            }
        }

        if (_newLine == "\r\n")
        {
            text = text.Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace("\n", "\r\n", StringComparison.Ordinal);
        }

        File.WriteAllBytes(target, TextEncodings.Encode(text, _encoding, _hasBom));
        FilePath = target;
    }

    public long TicksToBlicks(long ticks) =>
        (long)Math.Round(ticks * (TempoMap.BlicksPerQuarter / _resolution), MidpointRounding.AwayFromZero);

    public long BlicksToTicks(long blicks) =>
        (long)Math.Round(blicks * (_resolution / TempoMap.BlicksPerQuarter), MidpointRounding.AwayFromZero);

    private void ReadTempo()
    {
        var tempos = new List<TempoPoint>();
        var sequence = GetSequence(_root, "tempos");
        if (sequence is not null)
        {
            foreach (var item in sequence.Children.OfType<YamlMappingNode>())
            {
                long position = GetLong(item, "position") ?? 0;
                double bpm = GetDouble(item, "bpm") ?? 120;
                if (bpm > 0)
                {
                    tempos.Add(new TempoPoint(TicksToBlicks(position), bpm));
                }
            }
        }

        if (tempos.Count == 0)
        {
            double bpm = GetDouble(_root, "bpm") ?? 120;
            tempos.Add(new TempoPoint(0, bpm > 0 ? bpm : 120));
        }

        Song.Tempo = new TempoMap(tempos);
    }

    private void ReadTimeSignatures()
    {
        var sequence = GetSequence(_root, "time_signatures");
        if (sequence is not null)
        {
            foreach (var item in sequence.Children.OfType<YamlMappingNode>())
            {
                int bar = (int)(GetLong(item, "bar_position") ?? 0);
                int numerator = Math.Max(1, (int)(GetLong(item, "beat_per_bar") ?? 4));
                int denominator = Math.Max(1, (int)(GetLong(item, "beat_unit") ?? 4));
                Song.TimeSignatures.Add(new TimeSignature(bar, numerator, denominator));
            }
        }

        if (Song.TimeSignatures.Count == 0)
        {
            int numerator = Math.Max(1, (int)(GetLong(_root, "beat_per_bar") ?? 4));
            int denominator = Math.Max(1, (int)(GetLong(_root, "beat_unit") ?? 4));
            Song.TimeSignatures.Add(new TimeSignature(0, numerator, denominator));
        }
    }

    private void ReadTracks()
    {
        string[] palette = { "#4CC2FF", "#B180FF", "#FF8A65", "#66BB6A", "#FFCA28", "#EC407A" };
        var sequence = GetSequence(_root, "tracks");
        int index = 0;

        if (sequence is not null)
        {
            foreach (var item in sequence.Children.OfType<YamlMappingNode>())
            {
                string name = GetText(item, "track_name") ?? $"Track {index + 1}";
                Song.Tracks.Add(new SongTrack
                {
                    Name = name,
                    Color = palette[index % palette.Length],
                    DisplayOrder = index,
                    Singer = GetText(item, "singer")
                });
                index++;
            }
        }

        if (Song.Tracks.Count == 0)
        {
            Song.Tracks.Add(new SongTrack { Name = "Track 1" });
        }
    }

    private void ReadParts()
    {
        var sequence = GetSequence(_root, "voice_parts");
        if (sequence is not null)
        {
            foreach (var item in sequence.Children.OfType<YamlMappingNode>())
            {
                ReadPart(item, null);
            }

            return;
        }

        // Older or hand-written files occasionally nest voice parts under a track.
        var tracks = GetSequence(_root, "tracks");
        if (tracks is null)
        {
            return;
        }

        int trackIndex = 0;
        foreach (var track in tracks.Children.OfType<YamlMappingNode>())
        {
            var nested = GetSequence(track, "voice_parts");
            if (nested is not null)
            {
                foreach (var item in nested.Children.OfType<YamlMappingNode>())
                {
                    ReadPart(item, trackIndex);
                }
            }

            trackIndex++;
        }
    }

    private void ReadPart(YamlMappingNode mapping, int? fallbackTrack)
    {
        int trackIndex = (int)(GetLong(mapping, "track_no") ?? fallbackTrack ?? 0);
        trackIndex = Math.Clamp(trackIndex, 0, Math.Max(0, Song.Tracks.Count - 1));

        long partPosition = GetLong(mapping, "position") ?? 0;
        var notes = GetSequence(mapping, "notes");
        var part = new UstxPart
        {
            Mapping = mapping,
            TrackIndex = trackIndex,
            PositionTicks = partPosition,
            Notes = notes
        };

        _parts.Add(part);

        if (notes is null)
        {
            return;
        }

        foreach (var noteNode in notes.Children.OfType<YamlMappingNode>())
        {
            long? position = GetLong(noteNode, "position");
            long? duration = GetLong(noteNode, "duration");
            if (position is null || duration is null || duration <= 0)
            {
                continue;
            }

            int pitch = (int)Math.Clamp(GetLong(noteNode, "tone") ?? 60, 0, 127);
            string lyric = GetText(noteNode, "lyric") ?? "a";

            var note = new Note
            {
                Start = TicksToBlicks(partPosition + position.Value),
                Duration = Math.Max(1, TicksToBlicks(duration.Value)),
                Pitch = pitch,
                Lyric = lyric
            };

            Song.Tracks[trackIndex].Notes.Add(note);
            part.ManagedNotes.Add(noteNode);
            _sources[note] = new UstxNoteSource { Part = part, Mapping = noteNode };
        }
    }

    private void ApplySong()
    {
        for (int trackIndex = 0; trackIndex < Song.Tracks.Count; trackIndex++)
        {
            var track = Song.Tracks[trackIndex];
            var trackParts = _parts.Where(p => p.TrackIndex == trackIndex).ToList();
            var primary = trackParts.FirstOrDefault();
            if (primary is null)
            {
                primary = EnsurePart(trackIndex);
                trackParts.Add(primary);
            }

            var byPart = new Dictionary<UstxPart, List<Note>>();
            foreach (var note in track.Notes)
            {
                var part = primary;
                if (_sources.TryGetValue(note, out var source) && source.Part.TrackIndex == trackIndex)
                {
                    part = source.Part;
                }

                if (!byPart.TryGetValue(part, out var notes))
                {
                    notes = new List<Note>();
                    byPart[part] = notes;
                }

                notes.Add(note);
            }

            foreach (var part in trackParts)
            {
                byPart.TryAdd(part, new List<Note>());
            }

            foreach (var (part, notes) in byPart)
            {
                WritePart(part, notes);
            }
        }

        // Parts for tracks that no longer exist keep their data; tracks are never
        // removed by the editor, so this is only a safeguard.
    }

    private void WritePart(UstxPart part, List<Note> notes)
    {
        long minTick = notes.Count > 0
            ? notes.Min(n => Math.Max(0, BlicksToTicks(n.Start)))
            : part.PositionTicks;

        long partPosition = notes.Count > 0
            ? Math.Max(0, Math.Min(part.PositionTicks, minTick))
            : part.PositionTicks;

        if (notes.Count > 0)
        {
            SetScalar(part.Mapping, "position", partPosition.ToString(CultureInfo.InvariantCulture));
        }

        part.PositionTicks = partPosition;

        var sequence = part.Notes ??= CreateNotesSequence(part);

        foreach (var managed in part.ManagedNotes)
        {
            sequence.Children.Remove(managed);
        }

        var newManaged = new List<YamlMappingNode>();
        var written = new Dictionary<Note, YamlMappingNode>();
        long maxEnd = partPosition;

        foreach (var note in notes.OrderBy(n => n.Start).ThenBy(n => n.Pitch))
        {
            var source = _sources.GetValueOrDefault(note);
            var mapping = source is not null && source.Part == part
                ? source.Mapping
                : new YamlMappingNode();

            long startTick = Math.Max(0, BlicksToTicks(note.Start));
            long relative = Math.Max(0, startTick - partPosition);
            long duration = Math.Max(1, BlicksToTicks(Math.Max(1, note.Duration)));

            SetScalar(mapping, "position", relative.ToString(CultureInfo.InvariantCulture));
            SetScalar(mapping, "duration", duration.ToString(CultureInfo.InvariantCulture));
            SetScalar(mapping, "tone", note.Pitch.ToString(CultureInfo.InvariantCulture));
            SetScalar(mapping, "lyric", note.Lyric);

            sequence.Children.Add(mapping);
            newManaged.Add(mapping);
            written[note] = mapping;
            maxEnd = Math.Max(maxEnd, partPosition + relative + duration);
        }

        if (GetNode(part.Mapping, "duration") is not null)
        {
            SetScalar(part.Mapping, "duration", (maxEnd - partPosition).ToString(CultureInfo.InvariantCulture));
        }

        part.ManagedNotes = newManaged;
        foreach (var (note, mapping) in written)
        {
            _sources[note] = new UstxNoteSource { Part = part, Mapping = mapping };
        }
    }

    private UstxPart EnsurePart(int trackIndex)
    {
        var sequence = GetSequence(_root, "voice_parts");
        if (sequence is null)
        {
            sequence = new YamlSequenceNode();
            SetNode(_root, "voice_parts", sequence);
        }

        var mapping = new YamlMappingNode();
        mapping.Add(new YamlScalarNode("name"), new YamlScalarNode("Part"));
        mapping.Add(new YamlScalarNode("comment"), new YamlScalarNode(string.Empty));
        mapping.Add(new YamlScalarNode("track_no"), new YamlScalarNode(trackIndex.ToString(CultureInfo.InvariantCulture)));
        mapping.Add(new YamlScalarNode("position"), new YamlScalarNode("0"));

        var notes = new YamlSequenceNode();
        mapping.Add(new YamlScalarNode("notes"), notes);

        sequence.Add(mapping);

        var part = new UstxPart
        {
            Mapping = mapping,
            TrackIndex = trackIndex,
            PositionTicks = 0,
            Notes = notes
        };

        _parts.Add(part);
        return part;
    }

    private YamlSequenceNode CreateNotesSequence(UstxPart part)
    {
        var sequence = new YamlSequenceNode();
        SetNode(part.Mapping, "notes", sequence);
        return sequence;
    }

    private static YamlNode? GetNode(YamlMappingNode mapping, string key)
    {
        foreach (var pair in mapping.Children)
        {
            if (pair.Key is YamlScalarNode scalar &&
                string.Equals(scalar.Value, key, StringComparison.Ordinal))
            {
                return pair.Value;
            }
        }

        return null;
    }

    private static void SetNode(YamlMappingNode mapping, string key, YamlNode value)
    {
        foreach (var pair in mapping.Children.ToList())
        {
            if (pair.Key is YamlScalarNode scalar &&
                string.Equals(scalar.Value, key, StringComparison.Ordinal))
            {
                mapping.Children[pair.Key] = value;
                return;
            }
        }

        mapping.Children.Add(new YamlScalarNode(key), value);
    }

    private static void SetScalar(YamlMappingNode mapping, string key, string value)
    {
        foreach (var pair in mapping.Children.ToList())
        {
            if (pair.Key is YamlScalarNode scalar &&
                string.Equals(scalar.Value, key, StringComparison.Ordinal))
            {
                mapping.Children[pair.Key] = new YamlScalarNode(value);
                return;
            }
        }

        mapping.Children.Add(new YamlScalarNode(key), new YamlScalarNode(value));
    }

    private static YamlSequenceNode? GetSequence(YamlMappingNode mapping, string key) =>
        GetNode(mapping, key) as YamlSequenceNode;

    private static string? GetText(YamlMappingNode mapping, string key) =>
        (GetNode(mapping, key) as YamlScalarNode)?.Value;

    private static long? GetLong(YamlMappingNode mapping, string key) =>
        long.TryParse(GetText(mapping, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out long value)
            ? value
            : null;

    private static double? GetDouble(YamlMappingNode mapping, string key) =>
        double.TryParse(GetText(mapping, key), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            ? value
            : null;

    private sealed class UstxPart
    {
        public required YamlMappingNode Mapping { get; init; }
        public required int TrackIndex { get; init; }
        public long PositionTicks { get; set; }
        public YamlSequenceNode? Notes { get; set; }
        public List<YamlMappingNode> ManagedNotes { get; set; } = new();
    }

    private sealed class UstxNoteSource
    {
        public required UstxPart Part { get; init; }
        public required YamlMappingNode Mapping { get; init; }
    }
}
