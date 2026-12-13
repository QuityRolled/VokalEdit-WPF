using System.Text.Json.Nodes;
using VokalEdit.Core.Model;

namespace VokalEdit.Core.Projects;

/// <summary>
/// VoiSona desktop/mobile projects. VoiSona stores a TSSolution tree (or the
/// equivalent tracks tree) in JSON in the files used by this editor. A ZIP
/// wrapper is also accepted. The original JSON is edited in place so unknown
/// keys survive a save.
/// </summary>
public sealed class VoiSonaProjectFile : IEditorProject
{
    public const int DefaultResolution = 960;

    private readonly List<JsonProjectEntry> _entries;
    private readonly bool _isZip;
    private readonly string _shape;
    private readonly List<VoiSonaTrack> _tracks = new();
    private readonly Dictionary<Note, VoiSonaNoteBinding> _bindings = new();

    private VoiSonaProjectFile(
        Song song,
        string path,
        bool isZip,
        string shape,
        List<JsonProjectEntry> entries,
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

    /// <summary>Human-readable description of the container and root shape.</summary>
    public string Shape => _shape;

    public static VoiSonaProjectFile Load(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        if (JsonProjectSupport.IsZip(bytes))
        {
            var entries = JsonProjectSupport.ReadZip(bytes);
            var projects = new List<JsonProjectEntry>();
            foreach (var entry in entries)
            {
                var root = JsonProjectSupport.TryParse(entry.Data);
                if (root is not null && IsVoiSonaRoot(root))
                {
                    entry.Project = root;
                    projects.Add(entry);
                }
            }

            if (projects.Count == 0)
            {
                throw new InvalidDataException(
                    "This ZIP has no VoiSona JSON project or solution entry. The file was not changed.");
            }

            var song = ParseSong(projects.Select(e => e.Project!).ToList(), out var bindings, out var tracks, out int resolution, out bool declared);
            string version = ReadVersion(projects[0].Project!) ?? "unknown";
            var project = new VoiSonaProjectFile(
                song, path, true,
                $"ZIP container with {projects.Count} VoiSona JSON entr{(projects.Count == 1 ? "y" : "ies")}",
                entries, version, resolution, declared);
            project._tracks.AddRange(tracks);
            foreach (var pair in bindings)
            {
                project._bindings[pair.Key] = pair.Value;
            }

            return project;
        }

        var plain = JsonProjectSupport.TryParse(bytes);
        if (plain is null || !IsVoiSonaRoot(plain))
        {
            throw new InvalidDataException(
                "This file has no VoiSona JSON root (TSSolution or a tracks tree). The file was not changed.");
        }

        var solution = JsonProjectSupport.Object(plain, "TSSolution") ?? plain;
        var entriesPlain = new List<JsonProjectEntry>
        {
            new()
            {
                Name = Path.GetFileName(path),
                Data = bytes,
                Project = plain
            }
        };
        var parsedSong = ParseSong(new[] { plain }, out var parsedBindings, out var parsedTracks, out int parsedResolution, out bool parsedDeclared);
        string plainVersion = ReadVersion(plain) ?? "unknown";
        string rootName = plain["TSSolution"] is null ? "tracks" : "TSSolution";
        var result = new VoiSonaProjectFile(
            parsedSong, path, false,
            $"plain JSON root {rootName}",
            entriesPlain, plainVersion, parsedResolution, parsedDeclared);
        result._tracks.AddRange(parsedTracks);
        foreach (var pair in parsedBindings)
        {
            result._bindings[pair.Key] = pair.Value;
        }

        return result;
    }

    public static ProjectFormat Detect(byte[] bytes)
    {
        if (VoiSonaValueTreeProjectFile.Detect(bytes))
        {
            return ProjectFormat.VoiSona;
        }

        var root = JsonProjectSupport.TryParse(bytes);
        return root is not null && IsVoiSonaRoot(root) ? ProjectFormat.VoiSona : ProjectFormat.Unknown;
    }

    public static ProjectFormat DetectZip(IEnumerable<byte[]> entries)
    {
        foreach (var data in entries)
        {
            var root = JsonProjectSupport.TryParse(data);
            if (root is not null && IsVoiSonaRoot(root))
            {
                return ProjectFormat.VoiSona;
            }
        }

        return ProjectFormat.Unknown;
    }

    public static bool IsVoiSonaRoot(JsonObject root)
    {
        if (root["TSSolution"] is JsonObject)
        {
            return true;
        }

        if (root["masterTrack"] is not null || root["library"] is not null)
        {
            return false;
        }

        if (root["Tracks"] is JsonArray upper)
        {
            return root["VersionOfAppFileSaved"] is not null ||
                   upper.OfType<JsonObject>().Any(t =>
                       t["PluginData"] is not null || t["Track"] is JsonArray || t["Type"] is not null);
        }

        if (root["tracks"] is JsonArray lower)
        {
            return root["VersionOfAppFileSaved"] is not null &&
                   lower.OfType<JsonObject>().Any(t =>
                       t["PluginData"] is not null || t["Track"] is JsonArray || t["Type"] is not null);
        }

        return false;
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
            File.WriteAllBytes(target, JsonProjectSupport.Serialize(_entries[0].Project!, _entries[0].HasBom));
        }

        FilePath = target;
        FileName = Path.GetFileName(target);
        FileExtension = Path.GetExtension(target).ToLowerInvariant();
    }

    private static Song ParseSong(
        IReadOnlyList<JsonObject> roots,
        out Dictionary<Note, VoiSonaNoteBinding> bindings,
        out List<VoiSonaTrack> tracks,
        out int resolution,
        out bool resolutionWasDeclared)
    {
        var song = new Song();
        bindings = new Dictionary<Note, VoiSonaNoteBinding>();
        tracks = new List<VoiSonaTrack>();

        int declaredResolution = 0;
        foreach (var root in roots)
        {
            int value = JsonProjectSupport.Resolution(root, 0);
            if (value > 0)
            {
                declaredResolution = value;
                break;
            }

            var solution = JsonProjectSupport.Object(root, "TSSolution") ?? root;
            value = (int)(JsonProjectSupport.Long(solution, "resolution", "Resolution", "ppq", "ticksPerQuarter", "TicksPerQuarter") ?? 0);
            if (value > 0)
            {
                declaredResolution = value;
                break;
            }
        }

        resolutionWasDeclared = declaredResolution > 0;
        resolution = resolutionWasDeclared ? declaredResolution : DefaultResolution;

        var tempos = new List<TempoPoint>();
        var timeSignatures = new List<TimeSignature>();

        foreach (var root in roots)
        {
            var solution = JsonProjectSupport.Object(root, "TSSolution") ?? root;
            var trackContainers = JsonProjectSupport.Array(solution, "Tracks", "tracks");
            if (trackContainers is null)
            {
                continue;
            }

            foreach (var container in trackContainers.OfType<JsonObject>())
            {
                var inner = JsonProjectSupport.Array(container, "Track");
                var items = inner is not null ? inner.OfType<JsonObject>() : new[] { container };
                foreach (var trackNode in items)
                {
                    if (IsAudioTrack(trackNode))
                    {
                        continue;
                    }

                    var plugin = JsonProjectSupport.Object(trackNode, "PluginData", "pluginData");
                    var state = JsonProjectSupport.Object(plugin, "StateInformation", "stateInformation") ?? plugin;
                    var voice = JsonProjectSupport.Array(state, "VoiceInformation", "voiceInformation")?
                        .OfType<JsonObject>().FirstOrDefault();
                    string name = JsonProjectSupport.Text(trackNode, "Name", "name") ?? $"Track {tracks.Count + 1}";
                    string? singer = JsonProjectSupport.Text(voice, "CharacterName", "characterName", "Singer");
                    var songNode = JsonProjectSupport.Array(state, "Song", "song");
                    var directNotes = JsonProjectSupport.Array(trackNode, "Notes", "notes");

                    var noteArrays = new List<JsonArray>();
                    if (directNotes is not null)
                    {
                        noteArrays.Add(directNotes);
                    }

                    if (songNode is not null)
                    {
                        foreach (var songItem in songNode.OfType<JsonObject>())
                        {
                            var scoreItems = JsonProjectSupport.Array(songItem, "Score", "score");
                            if (scoreItems is not null)
                            {
                                foreach (var score in scoreItems.OfType<JsonObject>())
                                {
                                    var notes = JsonProjectSupport.Array(score, "Note", "note", "Notes", "notes");
                                    if (notes is not null)
                                    {
                                        noteArrays.Add(notes);
                                    }
                                }
                            }

                            ReadTempo(songItem, resolution, tempos);
                            ReadTimeSignatures(songItem, resolution, timeSignatures);
                        }
                    }

                    ReadDirectTempoAndMeter(solution, resolution, tempos, timeSignatures);

                    var songTrack = new SongTrack
                    {
                        Name = name,
                        Singer = singer,
                        DisplayOrder = song.Tracks.Count
                    };
                    var track = new VoiSonaTrack
                    {
                        Node = trackNode,
                        Song = songTrack,
                        PrimaryNotes = noteArrays.FirstOrDefault()
                    };
                    track.NoteArrays.AddRange(noteArrays);

                    foreach (var noteArray in noteArrays)
                    {
                        foreach (var noteNode in noteArray.OfType<JsonObject>())
                        {
                            var binding = ReadNote(noteNode, noteArray, resolution);
                            binding.Track = track;
                            songTrack.Notes.Add(binding.Note);
                            bindings[binding.Note] = binding;
                        }
                    }

                    tracks.Add(track);
                    song.Tracks.Add(songTrack);
                }
            }
        }

        if (tracks.Count == 0)
        {
            throw new InvalidDataException(
                "This VoiSona file has no readable singer track. The file was not changed.");
        }

        song.Tempo = new TempoMap(UniqueTempos(tempos));
        if (timeSignatures.Count == 0)
        {
            timeSignatures.Add(new TimeSignature(0, 4, 4));
        }

        song.TimeSignatures.AddRange(timeSignatures
            .GroupBy(t => t.MeasureIndex)
            .Select(g => g.First())
            .OrderBy(t => t.MeasureIndex));
        return song;
    }

    private static IEnumerable<TempoPoint> UniqueTempos(IEnumerable<TempoPoint> points) =>
        points.GroupBy(p => p.PositionBlicks).Select(g => g.First());

    private static bool IsAudioTrack(JsonObject track)
    {
        var type = track["Type"] ?? track["type"];
        if (type is JsonValue value)
        {
            if (value.TryGetValue(out long number))
            {
                return number != 0;
            }

            if (value.TryGetValue(out int integer))
            {
                return integer != 0;
            }

            if (value.TryGetValue(out string? text))
            {
                return text.Contains("audio", StringComparison.OrdinalIgnoreCase);
            }
        }

        return false;
    }

    private static VoiSonaNoteBinding ReadNote(JsonObject node, JsonArray array, int resolution)
    {
        bool pascal = node["Clock"] is not null || node["Duration"] is not null;
        string startKey = pascal ? "Clock" : node["pos"] is not null ? "pos" : "start";
        string durationKey = pascal ? "Duration" : node["length"] is not null ? "length" : "duration";
        string pitchKey = pascal ? "Pitch" : "pitch";
        string lyricKey = pascal ? "Lyric" : "lyric";

        long? ticks = JsonProjectSupport.Long(node, startKey);
        long? duration = JsonProjectSupport.Long(node, durationKey);
        string? lyric = JsonProjectSupport.Text(node, lyricKey);
        if (ticks is null || duration is null || lyric is null)
        {
            throw new InvalidDataException(
                "This VoiSona note is missing its position, duration or lyric. " +
                "The note layout is not supported and the file was not changed.");
        }

        int? pitch = null;
        if (JsonProjectSupport.Long(node, pitchKey) is long direct)
        {
            pitch = (int)direct;
        }
        else if (JsonProjectSupport.Long(node, "PitchStep", "pitchStep") is long step &&
                 JsonProjectSupport.Long(node, "PitchOctave", "pitchOctave") is long octave)
        {
            pitch = (int)((octave + 1) * 12 + step);
        }

        if (pitch is null)
        {
            throw new InvalidDataException(
                "This VoiSona note has no readable pitch. The file was not changed.");
        }

        var note = new Note
        {
            Start = TicksToBlicks(ticks.Value, resolution),
            Duration = Math.Max(1, TicksToBlicks(duration.Value, resolution)),
            Pitch = Math.Clamp(pitch.Value, 0, 127),
            Lyric = lyric
        };

        return new VoiSonaNoteBinding
        {
            Node = node,
            Array = array,
            Pascal = pascal,
            StartKey = startKey,
            DurationKey = durationKey,
            PitchKey = pitchKey,
            LyricKey = lyricKey,
            Note = note
        };
    }

    private static void ReadTempo(JsonObject song, int resolution, List<TempoPoint> tempos)
    {
        var tempoItems = JsonProjectSupport.Array(song, "Tempo", "tempo");
        if (tempoItems is null)
        {
            return;
        }

        foreach (var tempoItem in tempoItems.OfType<JsonObject>())
        {
            var sounds = JsonProjectSupport.Array(tempoItem, "Sound", "sound");
            foreach (var sound in JsonProjectSupport.Objects(sounds))
            {
                long clock = JsonProjectSupport.Long(sound, "Clock", "clock") ?? 0;
                double? bpm = JsonProjectSupport.Double(sound, "Tempo", "tempo", "Bpm", "bpm");
                if (bpm is > 0)
                {
                    tempos.Add(new TempoPoint(TicksToBlicks(clock, resolution), bpm.Value));
                }
            }
        }
    }

    private static void ReadTimeSignatures(JsonObject song, int resolution, List<TimeSignature> signatures)
    {
        var beatItems = JsonProjectSupport.Array(song, "Beat", "beat");
        if (beatItems is null)
        {
            return;
        }

        long previousClock = 0;
        int measure = 0;
        int previousBeats = 4;
        foreach (var beatItem in beatItems.OfType<JsonObject>())
        {
            var times = JsonProjectSupport.Array(beatItem, "Time", "time");
            foreach (var time in JsonProjectSupport.Objects(times))
            {
                long clock = JsonProjectSupport.Long(time, "Clock", "clock") ?? 0;
                int beats = Math.Max(1, (int)(JsonProjectSupport.Long(time, "Beats", "beats") ?? 4));
                int beatType = Math.Max(1, (int)(JsonProjectSupport.Long(time, "BeatType", "beatType") ?? 4));
                if (clock > previousClock)
                {
                    measure += (int)Math.Round((clock - previousClock) /
                        (TempoMap.BlicksPerQuarter * previousBeats), MidpointRounding.AwayFromZero);
                }

                signatures.Add(new TimeSignature(measure, beats, beatType));
                previousClock = clock;
                previousBeats = beats;
            }
        }
    }

    private static void ReadDirectTempoAndMeter(
        JsonObject root,
        int resolution,
        List<TempoPoint> tempos,
        List<TimeSignature> signatures)
    {
        foreach (var tempo in JsonProjectSupport.Objects(JsonProjectSupport.Array(root, "tempos", "Tempos")))
        {
            long position = JsonProjectSupport.Long(tempo, "position", "Position", "pos") ?? 0;
            double? bpm = JsonProjectSupport.Double(tempo, "bpm", "Bpm", "value", "Value");
            if (bpm is > 0)
            {
                tempos.Add(new TempoPoint(TicksToBlicks(position, resolution), bpm.Value));
            }
        }

        foreach (var signature in JsonProjectSupport.Objects(JsonProjectSupport.Array(root, "timeSignatures", "TimeSignatures")))
        {
            int bar = (int)(JsonProjectSupport.Long(signature, "bar", "barPos", "Bar", "BarPos") ?? 0);
            int numerator = Math.Max(1, (int)(JsonProjectSupport.Long(signature, "numerator", "Numerator", "beats") ?? 4));
            int denominator = Math.Max(1, (int)(JsonProjectSupport.Long(signature, "denominator", "Denominator", "beatType") ?? 4));
            signatures.Add(new TimeSignature(bar, numerator, denominator));
        }
    }

    private static string? ReadVersion(JsonObject root)
    {
        var solution = JsonProjectSupport.Object(root, "TSSolution") ?? root;
        return JsonProjectSupport.Text(solution, "VersionOfAppFileSaved", "version", "Version") ??
               JsonProjectSupport.Text(root, "VersionOfAppFileSaved", "version", "Version");
    }

    private void ApplyNotes()
    {
        foreach (var track in _tracks)
        {
            var managed = _bindings
                .Where(pair => ReferenceEquals(pair.Value.Track, track))
                .ToDictionary(pair => pair.Value.Node, pair => pair.Key);

            foreach (var array in track.NoteArrays)
            {
                for (int i = array.Count - 1; i >= 0; i--)
                {
                    if (array[i] is JsonObject node &&
                        managed.TryGetValue(node, out var note) &&
                        !track.Song.Notes.Contains(note))
                    {
                        array.RemoveAt(i);
                        _bindings.Remove(note);
                    }
                }
            }

            foreach (var note in track.Song.Notes)
            {
                if (!_bindings.TryGetValue(note, out var binding))
                {
                    var model = track.NoteArrays.SelectMany(a => a.OfType<JsonObject>()).FirstOrDefault();
                    bool pascal = model is null || model["Clock"] is not null || model["Duration"] is not null;
                    binding = new VoiSonaNoteBinding
                    {
                        Node = CreateNote(track, note),
                        Array = track.PrimaryNotes ?? EnsureNotes(track),
                        Pascal = pascal,
                        StartKey = pascal ? "Clock" : model?["pos"] is not null ? "pos" : "start",
                        DurationKey = pascal ? "Duration" : model?["length"] is not null ? "length" : "duration",
                        PitchKey = pascal ? "Pitch" : "pitch",
                        LyricKey = pascal ? "Lyric" : "lyric",
                        Note = note,
                        Track = track
                    };
                    binding.Array.Add(binding.Node);
                    _bindings[note] = binding;
                }

                binding.Node[binding.StartKey] = BlicksToTicks(note.Start);
                binding.Node[binding.DurationKey] = Math.Max(1, BlicksToTicks(note.Duration));
                if (binding.Pascal && binding.Node["Pitch"] is null &&
                    binding.Node["PitchStep"] is not null && binding.Node["PitchOctave"] is not null)
                {
                    binding.Node["PitchStep"] = note.Pitch % 12;
                    binding.Node["PitchOctave"] = note.Pitch / 12 - 1;
                }
                else
                {
                    binding.Node[binding.PitchKey] = Math.Clamp(note.Pitch, 0, 127);
                }

                binding.Node[binding.LyricKey] = note.Lyric;
            }
        }
    }

    private static JsonObject CreateNote(VoiSonaTrack track, Note note)
    {
        var model = track.NoteArrays.SelectMany(a => a.OfType<JsonObject>()).FirstOrDefault();
        if (model is not null)
        {
            return (JsonObject)model.DeepClone();
        }

        return new JsonObject
        {
            ["Clock"] = 0,
            ["Duration"] = 0,
            ["PitchStep"] = note.Pitch % 12,
            ["PitchOctave"] = note.Pitch / 12 - 1,
            ["Lyric"] = note.Lyric
        };
    }

    private static JsonArray EnsureNotes(VoiSonaTrack track)
    {
        var plugin = JsonProjectSupport.Object(track.Node, "PluginData", "pluginData");
        var state = JsonProjectSupport.Object(plugin, "StateInformation", "stateInformation");
        if (state is null)
        {
            plugin ??= new JsonObject();
            if (track.Node["PluginData"] is null && track.Node["pluginData"] is null)
            {
                track.Node["PluginData"] = plugin;
            }

            state = new JsonObject();
            plugin["StateInformation"] = state;
        }

        var songs = JsonProjectSupport.Array(state, "Song", "song");
        if (songs is null)
        {
            songs = new JsonArray();
            state["Song"] = songs;
        }

        var song = songs.OfType<JsonObject>().FirstOrDefault();
        if (song is null)
        {
            song = new JsonObject();
            songs.Add(song);
        }

        var scores = JsonProjectSupport.Array(song, "Score", "score");
        if (scores is null)
        {
            scores = new JsonArray();
            song["Score"] = scores;
        }

        var score = scores.OfType<JsonObject>().FirstOrDefault();
        if (score is null)
        {
            score = new JsonObject();
            scores.Add(score);
        }

        var notes = JsonProjectSupport.Array(score, "Note", "note");
        if (notes is null)
        {
            notes = new JsonArray();
            score["Note"] = notes;
        }

        track.NoteArrays.Add(notes);
        track.PrimaryNotes ??= notes;
        return notes;
    }

    private static long TicksToBlicks(long ticks, int resolution) =>
        (long)Math.Round(ticks * (TempoMap.BlicksPerQuarter / resolution), MidpointRounding.AwayFromZero);

    private long BlicksToTicks(long blicks) =>
        (long)Math.Round(blicks * (Resolution / TempoMap.BlicksPerQuarter), MidpointRounding.AwayFromZero);

    private sealed class VoiSonaTrack
    {
        public required JsonObject Node { get; init; }
        public required SongTrack Song { get; init; }
        public List<JsonArray> NoteArrays { get; } = new();
        public JsonArray? PrimaryNotes { get; set; }
    }

    private sealed class VoiSonaNoteBinding
    {
        public required JsonObject Node { get; init; }
        public required JsonArray Array { get; init; }
        public required bool Pascal { get; init; }
        public required string StartKey { get; init; }
        public required string DurationKey { get; init; }
        public required string PitchKey { get; init; }
        public required string LyricKey { get; init; }
        public required Note Note { get; init; }
        public VoiSonaTrack? Track { get; set; }
    }
}
