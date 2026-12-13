using System.Text.Json.Nodes;
using VokalEdit.Core.Model;

namespace VokalEdit.Core.Projects;

/// <summary>
/// Piapro Studio NT project. Real NT files are ZIP archives with a ppsf.json
/// project entry; a plain ppsf.json is accepted too. The JSON is edited in
/// place so unknown keys and all other archive entries survive a save.
/// Old binary Piapro Studio files are rejected, never rewritten.
/// </summary>
public sealed class PpsfProjectFile : IEditorProject
{
    public const int DefaultResolution = 480;

    private readonly List<JsonProjectEntry> _entries;
    private readonly JsonObject _root;
    private readonly bool _isZip;
    private readonly string _shape;
    private readonly List<PpsfTrack> _tracks = new();
    private readonly Dictionary<Note, PpsfNoteBinding> _bindings = new();

    private PpsfProjectFile(
        Song song,
        string path,
        bool isZip,
        string shape,
        List<JsonProjectEntry> entries,
        JsonObject root,
        string version,
        int resolution,
        bool resolutionWasDeclared)
    {
        Song = song;
        FilePath = path;
        FileName = Path.GetFileName(path);
        FileExtension = Path.GetExtension(path).ToLowerInvariant();
        _isZip = isZip;
        _shape = shape;
        _entries = entries;
        _root = root;
        DeclaredVersion = version;
        Resolution = resolution;
        ResolutionWasDeclared = resolutionWasDeclared;
    }

    public Song Song { get; }
    public string? FilePath { get; private set; }
    public string FileName { get; private set; }
    public string FileExtension { get; private set; }
    public string DeclaredVersion { get; }
    public int Resolution { get; }
    public bool ResolutionWasDeclared { get; }
    public string Shape => _shape;

    public static PpsfProjectFile Load(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        if (JsonProjectSupport.IsZip(bytes))
        {
            var entries = JsonProjectSupport.ReadZip(bytes);
            var projects = new List<JsonProjectEntry>();
            foreach (var entry in entries)
            {
                var root = JsonProjectSupport.TryParse(entry.Data);
                if (root is not null && IsPpsfRoot(root))
                {
                    entry.Project = root;
                    projects.Add(entry);
                }
            }

            if (projects.Count == 0)
            {
                throw new InvalidDataException(
                    "This ZIP has no Piapro Studio NT ppsf.json project entry. " +
                    "Old binary .ppsf files are not supported. The file was not changed.");
            }

            var project = Parse(projects[0].Project!, path, true,
                "ZIP container with ppsf.json", entries);
            return project;
        }

        var plain = JsonProjectSupport.TryParse(bytes);
        if (plain is null || !IsPpsfRoot(plain))
        {
            throw new InvalidDataException(
                "This is not a readable Piapro Studio NT project. " +
                "Old binary .ppsf files are not supported. The file was not changed.");
        }

        var plainEntry = new JsonProjectEntry
        {
            Name = Path.GetFileName(path),
            Data = bytes,
            Project = plain
        };
        return Parse(plain, path, false, "plain JSON root ppsf",
            new List<JsonProjectEntry> { plainEntry });
    }

    public static ProjectFormat Detect(byte[] bytes)
    {
        var root = JsonProjectSupport.TryParse(bytes);
        return root is not null && IsPpsfRoot(root) ? ProjectFormat.PiaproPpsf : ProjectFormat.Unknown;
    }

    public static ProjectFormat DetectZip(IEnumerable<byte[]> entries)
    {
        foreach (var data in entries)
        {
            var root = JsonProjectSupport.TryParse(data);
            if (root is not null && IsPpsfRoot(root))
            {
                return ProjectFormat.PiaproPpsf;
            }
        }

        return ProjectFormat.Unknown;
    }

    public static bool IsLegacyBinary(byte[] bytes) =>
        bytes.Length > 0 && !JsonProjectSupport.IsZip(bytes) &&
        JsonProjectSupport.TryParse(bytes) is null;

    public static bool IsPpsfRoot(JsonObject root)
    {
        return root["ppsf"] is JsonObject ppsf &&
               ppsf["project"] is JsonObject project &&
               (project["dvl_track"] is JsonArray || project["meter"] is JsonObject);
    }

    public void Save(string? path = null)
    {
        string target = path ?? FilePath ??
            throw new InvalidOperationException("The project has no file path.");
        ApplyNotes();

        if (_isZip)
        {
            File.WriteAllBytes(target, JsonProjectSupport.WriteZip(_entries));
        }
        else
        {
            File.WriteAllBytes(target, JsonProjectSupport.Serialize(_root, _entries[0].HasBom));
        }

        FilePath = target;
        FileName = Path.GetFileName(target);
        FileExtension = Path.GetExtension(target).ToLowerInvariant();
    }

    private static PpsfProjectFile Parse(
        JsonObject root,
        string path,
        bool isZip,
        string shape,
        List<JsonProjectEntry> entries)
    {
        var song = new Song();
        var bindings = new Dictionary<Note, PpsfNoteBinding>();
        var tracks = new List<PpsfTrack>();
        var ppsf = (JsonObject)root["ppsf"]!;
        var project = (JsonObject)ppsf["project"]!;

        int declared = (int)(JsonProjectSupport.Long(project, "resolution", "Resolution", "ppq", "ticksPerQuarter") ?? 0);
        bool declaredResolution = declared > 0;
        int resolution = declaredResolution ? declared : DefaultResolution;

        ReadTempo(project, resolution, song);
        ReadMeter(project, song);

        var trackArray = JsonProjectSupport.Array(project, "dvl_track", "dvlTrack");
        if (trackArray is not null)
        {
            foreach (var trackNode in trackArray.OfType<JsonObject>())
            {
                var events = JsonProjectSupport.Array(trackNode, "events", "Events");
                var songTrack = new SongTrack
                {
                    Name = JsonProjectSupport.Text(trackNode, "name", "Name") ??
                           $"Track {song.Tracks.Count + 1}",
                    Singer = ReadSinger(trackNode),
                    DisplayOrder = song.Tracks.Count
                };
                var track = new PpsfTrack { Node = trackNode, Song = songTrack, Events = events };

                foreach (var eventNode in JsonProjectSupport.Objects(events))
                {
                    if (JsonProjectSupport.Bool(eventNode, "enabled", "Enabled") == false)
                    {
                        continue;
                    }

                    var binding = ReadNote(eventNode, events!, resolution);
                    binding.Track = track;
                    songTrack.Notes.Add(binding.Note);
                    bindings[binding.Note] = binding;
                }

                tracks.Add(track);
                song.Tracks.Add(songTrack);
            }
        }

        if (tracks.Count == 0)
        {
            throw new InvalidDataException(
                "This Piapro Studio project has no readable vocal track. The file was not changed.");
        }

        var result = new PpsfProjectFile(
            song, path, isZip, shape, entries, root,
            JsonProjectSupport.Text(ppsf, "app_ver", "appVer", "ppsf_ver", "ppsfVer") ?? "unknown",
            resolution, declaredResolution);
        result._tracks.AddRange(tracks);
        foreach (var pair in bindings)
        {
            result._bindings[pair.Key] = pair.Value;
        }

        return result;
    }

    private static void ReadTempo(JsonObject project, int resolution, Song song)
    {
        var points = new List<TempoPoint>();
        var tempo = JsonProjectSupport.Object(project, "tempo", "Tempo");
        if (tempo is not null)
        {
            bool sequence = JsonProjectSupport.Bool(tempo, "use_sequence", "useSequence") == true;
            double constant = (JsonProjectSupport.Double(tempo, "const") ?? 1_200_000) / 10_000.0;
            if (!sequence)
            {
                points.Add(new TempoPoint(0, constant));
            }
            else
            {
                var events = JsonProjectSupport.Array(tempo, "sequence", "Sequence");
                if (events is null || events.Count == 0)
                {
                    points.Add(new TempoPoint(0, constant));
                }
                else
                {
                    foreach (var item in events.OfType<JsonObject>())
                    {
                        long tick = JsonProjectSupport.Long(item, "tick", "Tick") ?? 0;
                        double bpm = (JsonProjectSupport.Double(item, "value", "Value") ?? 1_200_000) / 10_000.0;
                        if (bpm > 0)
                        {
                            points.Add(new TempoPoint(TicksToBlicks(tick, resolution), bpm));
                        }
                    }
                }
            }
        }

        song.Tempo = new TempoMap(points.GroupBy(p => p.PositionBlicks).Select(g => g.First()));
    }

    private static void ReadMeter(JsonObject project, Song song)
    {
        var meter = JsonProjectSupport.Object(project, "meter", "Meter");
        if (meter is null)
        {
            song.TimeSignatures.Add(new TimeSignature(0, 4, 4));
            return;
        }

        var constant = JsonProjectSupport.Object(meter, "const", "Const");
        int numerator = Math.Max(1, (int)(JsonProjectSupport.Long(constant, "nume", "numerator") ?? 4));
        int denominator = Math.Max(1, (int)(JsonProjectSupport.Long(constant, "denomi", "denominator") ?? 4));
        bool sequence = JsonProjectSupport.Bool(meter, "use_sequence", "useSequence") == true;
        var signatures = new List<TimeSignature>();

        if (sequence)
        {
            foreach (var item in JsonProjectSupport.Objects(JsonProjectSupport.Array(meter, "sequence", "Sequence")))
            {
                int measure = (int)(JsonProjectSupport.Long(item, "measure", "Measure") ?? 0);
                int num = Math.Max(1, (int)(JsonProjectSupport.Long(item, "nume", "numerator") ?? numerator));
                int den = Math.Max(1, (int)(JsonProjectSupport.Long(item, "denomi", "denominator") ?? denominator));
                signatures.Add(new TimeSignature(Math.Max(0, measure), num, den));
            }
        }

        if (signatures.Count == 0)
        {
            signatures.Add(new TimeSignature(0, numerator, denominator));
        }

        song.TimeSignatures.AddRange(signatures
            .GroupBy(s => s.MeasureIndex)
            .Select(g => g.First())
            .OrderBy(s => s.MeasureIndex));
    }

    private static string? ReadSinger(JsonObject track)
    {
        var singer = track["singer"] ?? track["Singer"];
        if (singer is JsonValue value && value.TryGetValue(out string? text))
        {
            return text;
        }

        if (singer is JsonObject singerObject)
        {
            return JsonProjectSupport.Text(singerObject, "name", "Name", "singer_name", "singerName");
        }

        return null;
    }

    private static PpsfNoteBinding ReadNote(JsonObject node, JsonArray array, int resolution)
    {
        long? pos = JsonProjectSupport.Long(node, "pos", "Pos");
        long? length = JsonProjectSupport.Long(node, "length", "Length");
        long? pitch = JsonProjectSupport.Long(node, "note_number", "noteNumber", "pitch", "Pitch");
        string? lyric = JsonProjectSupport.Text(node, "lyric", "Lyric");
        if (pos is null || length is null || pitch is null || lyric is null)
        {
            throw new InvalidDataException(
                "This Piapro Studio note is missing pos, length, note_number or lyric. " +
                "The note layout is not supported and the file was not changed.");
        }

        var note = new Note
        {
            Start = TicksToBlicks(pos.Value, resolution),
            Duration = Math.Max(1, TicksToBlicks(length.Value, resolution)),
            Pitch = Math.Clamp((int)pitch.Value, 0, 127),
            Lyric = lyric
        };

        return new PpsfNoteBinding { Node = node, Array = array, Note = note };
    }

    private void ApplyNotes()
    {
        foreach (var track in _tracks)
        {
            if (track.Events is null)
            {
                continue;
            }

            var managed = _bindings
                .Where(pair => ReferenceEquals(pair.Value.Track, track))
                .ToDictionary(pair => pair.Value.Node, pair => pair.Key);

            for (int i = track.Events.Count - 1; i >= 0; i--)
            {
                if (track.Events[i] is JsonObject node &&
                    managed.TryGetValue(node, out var note) &&
                    !track.Song.Notes.Contains(note))
                {
                    track.Events.RemoveAt(i);
                    _bindings.Remove(note);
                }
            }

            foreach (var note in track.Song.Notes)
            {
                if (!_bindings.TryGetValue(note, out var binding))
                {
                    var model = track.Events.OfType<JsonObject>().FirstOrDefault();
                    var node = model is not null
                        ? (JsonObject)model.DeepClone()
                        : new JsonObject { ["enabled"] = true };
                    binding = new PpsfNoteBinding
                    {
                        Node = node,
                        Array = track.Events,
                        Note = note,
                        Track = track
                    };
                    track.Events.Add(node);
                    _bindings[note] = binding;
                }

                binding.Node["pos"] = BlicksToTicks(note.Start);
                binding.Node["length"] = Math.Max(1, BlicksToTicks(note.Duration));
                binding.Node["note_number"] = Math.Clamp(note.Pitch, 0, 127);
                binding.Node["lyric"] = note.Lyric;
            }
        }
    }

    private static long TicksToBlicks(long ticks, int resolution) =>
        (long)Math.Round(ticks * (TempoMap.BlicksPerQuarter / resolution), MidpointRounding.AwayFromZero);

    private long BlicksToTicks(long blicks) =>
        (long)Math.Round(blicks * (Resolution / TempoMap.BlicksPerQuarter), MidpointRounding.AwayFromZero);

    private sealed class PpsfTrack
    {
        public required JsonObject Node { get; init; }
        public required SongTrack Song { get; init; }
        public JsonArray? Events { get; init; }
    }

    private sealed class PpsfNoteBinding
    {
        public required JsonObject Node { get; init; }
        public required JsonArray Array { get; init; }
        public required Note Note { get; init; }
        public PpsfTrack? Track { get; set; }
    }
}
