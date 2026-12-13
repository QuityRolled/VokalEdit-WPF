using System.Buffers.Binary;
using System.Text.Json.Nodes;
using VokalEdit.Core.Model;
using ZstdSharp;

namespace VokalEdit.Core.Projects;

/// <summary>
/// ACE Studio project (.acep) and template (.acet) files. ACEP2 files are a
/// binary header with a zstd-compressed CBOR project. JSON project objects and
/// ZIP-wrapped project entries are also accepted. ACEP2 CBOR is edited in place
/// so unknown keys, nested objects and byte strings survive.
/// </summary>
public sealed class AceProjectFile : IEditorProject
{
    public const int DefaultResolution = 480;

    private readonly List<JsonProjectEntry> _entries;
    private readonly JsonObject _root;
    private readonly byte[]? _acep2Header;
    private byte[]? _acep2Original;
    private readonly byte[] _acep2Trailing;
    private readonly bool _isZip;
    private readonly bool _isTemplate;
    private readonly string _shape;
    private readonly List<AceTrack> _tracks = new();
    private readonly Dictionary<Note, AceNoteBinding> _bindings = new();

    private AceProjectFile(
        Song song,
        string path,
        bool isZip,
        bool isTemplate,
        string shape,
        List<JsonProjectEntry> entries,
        JsonObject root,
        string version,
        int resolution,
        bool resolutionWasDeclared,
        byte[]? acep2Header = null,
        byte[]? acep2Original = null,
        byte[]? acep2Trailing = null)
    {
        Song = song;
        FilePath = path;
        FileName = Path.GetFileName(path);
        FileExtension = Path.GetExtension(path).ToLowerInvariant();
        _isZip = isZip;
        _isTemplate = isTemplate;
        _shape = shape;
        _entries = entries;
        _root = root;
        _acep2Header = acep2Header;
        _acep2Original = acep2Original;
        _acep2Trailing = acep2Trailing ?? Array.Empty<byte>();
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
    public bool IsTemplate => _isTemplate;
    public string Shape => _shape;

    public static bool IsAcep2(byte[] bytes) =>
        bytes.Length >= 5 && bytes.AsSpan(0, 5).SequenceEqual("ACEP2"u8);

    public static AceProjectFile Load(string path)
    {
        bool isTemplate = Path.GetExtension(path).Equals(".acet", StringComparison.OrdinalIgnoreCase);
        byte[] bytes = File.ReadAllBytes(path);

        if (IsAcep2(bytes))
        {
            return LoadAcep2(path, bytes, isTemplate);
        }

        if (JsonProjectSupport.IsZip(bytes))
        {
            var entries = JsonProjectSupport.ReadZip(bytes);
            var projects = new List<JsonProjectEntry>();
            foreach (var entry in entries)
            {
                var root = JsonProjectSupport.TryParse(entry.Data);
                if (root is not null && IsAceRoot(root))
                {
                    entry.Project = root;
                    projects.Add(entry);
                }
            }

            if (projects.Count == 0)
            {
                throw new InvalidDataException(
                    "This ZIP has no ACE Studio JSON project entry. The file was not changed.");
            }

            var song = ParseSong(projects[0].Project!, isTemplate, out var bindings, out var tracks,
                out int resolution, out bool declared);
            string version = ReadVersion(projects[0].Project!);
            var project = new AceProjectFile(
                song, path, true, isTemplate,
                $"ZIP container with {projects.Count} ACE Studio JSON entr{(projects.Count == 1 ? "y" : "ies")}",
                entries, projects[0].Project!, version, resolution, declared);
            project._tracks.AddRange(tracks);
            foreach (var pair in bindings)
            {
                project._bindings[pair.Key] = pair.Value;
            }

            return project;
        }

        var plain = JsonProjectSupport.TryParse(bytes);
        if (plain is null || !IsAceRoot(plain))
        {
            throw new InvalidDataException(
                "This file has no ACE Studio JSON root with tracks and tempo or meter settings. " +
                "The file was not changed.");
        }

        var parsedSong = ParseSong(plain, isTemplate, out var parsedBindings, out var parsedTracks,
            out int parsedResolution, out bool parsedDeclared);
        var plainEntry = new JsonProjectEntry
        {
            Name = Path.GetFileName(path),
            Data = bytes,
            Project = plain
        };
        var result = new AceProjectFile(
            parsedSong, path, false, isTemplate,
            isTemplate ? "plain JSON template root" : "plain JSON project root",
            new List<JsonProjectEntry> { plainEntry }, plain, ReadVersion(plain),
            parsedResolution, parsedDeclared);
        result._tracks.AddRange(parsedTracks);
        foreach (var pair in parsedBindings)
        {
            result._bindings[pair.Key] = pair.Value;
        }

        return result;
    }

    public static ProjectFormat Detect(byte[] bytes)
    {
        if (IsAcep2(bytes))
        {
            return ProjectFormat.AceStudio;
        }

        var root = JsonProjectSupport.TryParse(bytes);
        return root is not null && IsAceRoot(root) ? ProjectFormat.AceStudio : ProjectFormat.Unknown;
    }

    private static AceProjectFile LoadAcep2(string path, byte[] bytes, bool isTemplate)
    {
        if (bytes.Length < 51)
        {
            throw new InvalidDataException(
                "This ACE Studio ACEP2 header is too short. The file was not changed.");
        }

        int metadataLength = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(32, 2));
        int metadataFlagOffset = 34 + metadataLength;
        if (bytes[5] != 1 || metadataFlagOffset + 17 > bytes.Length ||
            bytes[metadataFlagOffset] != 1)
        {
            throw new InvalidDataException(
                "This ACE Studio ACEP2 header uses an unsupported layout. The file was not changed.");
        }

        long contentOffset = (long)BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(8, 8));
        long compressedSize = (long)BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(16, 8));
        long contentSize = (long)BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(24, 8));
        if (contentOffset < 51 || contentOffset > bytes.Length ||
            metadataFlagOffset + 17 > contentOffset ||
            compressedSize < 0 || contentOffset + compressedSize > bytes.Length)
        {
            throw new InvalidDataException(
                "This ACE Studio ACEP2 content block is truncated or invalid. The file was not changed.");
        }

        if (contentSize < 0 || contentSize > 256L * 1024 * 1024 || compressedSize > 256L * 1024 * 1024)
        {
            throw new InvalidDataException(
                "This ACE Studio ACEP2 content size is not supported. The file was not changed.");
        }

        byte[] compressed = bytes.AsSpan((int)contentOffset, (int)compressedSize).ToArray();
        byte[] raw;
        try
        {
            using var decompressor = new Decompressor();
            raw = decompressor.Unwrap(compressed).ToArray();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            throw new InvalidDataException(
                "This ACE Studio ACEP2 zstd payload cannot be decompressed. The file was not changed.", error);
        }

        if (contentSize > 0 && raw.LongLength != contentSize)
        {
            throw new InvalidDataException(
                "This ACE Studio ACEP2 payload size does not match its header. The file was not changed.");
        }

        if (!CborJson.TryRead(raw, out var root) || !IsAceRoot(root))
        {
            throw new InvalidDataException(
                "This ACE Studio ACEP2 payload is not a readable CBOR project. The file was not changed.");
        }

        var song = ParseSong(root, isTemplate, out var bindings, out var tracks,
            out int resolution, out bool declared);
        var header = bytes.AsSpan(0, (int)contentOffset).ToArray();
        var trailing = bytes.AsSpan((int)(contentOffset + compressedSize)).ToArray();
        var project = new AceProjectFile(
            song, path, false, isTemplate,
            "ACEP2 binary header with zstd-compressed CBOR",
            new List<JsonProjectEntry>(), root, ReadVersion(root),
            resolution, declared, header, bytes, trailing);
        project._tracks.AddRange(tracks);
        foreach (var pair in bindings)
        {
            project._bindings[pair.Key] = pair.Value;
        }

        return project;
    }

    public static ProjectFormat DetectZip(IEnumerable<byte[]> entries)
    {
        foreach (var data in entries)
        {
            var root = JsonProjectSupport.TryParse(data);
            if (root is not null && IsAceRoot(root))
            {
                return ProjectFormat.AceStudio;
            }
        }

        return ProjectFormat.Unknown;
    }

    public static bool IsAceRoot(JsonObject root)
    {
        if (root["masterTrack"] is not null || root["library"] is not null || root["TSSolution"] is not null)
        {
            return false;
        }

        if (root["tracks"] is not JsonArray tracks)
        {
            return false;
        }

        bool hasSettings = root["tempos"] is JsonArray ||
                           root["timeSignatures"] is JsonArray ||
                           root["beatsPerBar"] is JsonValue;
        if (!hasSettings)
        {
            return false;
        }

        return tracks.Count == 0 ||
               tracks.OfType<JsonObject>().Any(t =>
                   t["type"] is JsonValue || t["patterns"] is JsonArray || t["singers"] is JsonArray);
    }

    public void Save(string? path = null)
    {
        string target = path ?? FilePath ??
            throw new InvalidOperationException("The project has no file path.");
        if (_acep2Header is not null)
        {
            if (!HasNoteChanges() && _acep2Original is not null)
            {
                File.WriteAllBytes(target, _acep2Original);
            }
            else
            {
                ApplyNotes();
                byte[] raw = CborJson.Write(_root);
                byte[] compressed;
                using (var compressor = new Compressor(3))
                {
                    compressed = compressor.Wrap(raw).ToArray();
                }

                var header = (byte[])_acep2Header.Clone();
                BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(16, 8), (ulong)compressed.Length);
                BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(24, 8), (ulong)raw.Length);
                var output = new byte[header.Length + compressed.Length + _acep2Trailing.Length];
                header.CopyTo(output, 0);
                compressed.CopyTo(output, header.Length);
                _acep2Trailing.CopyTo(output, header.Length + compressed.Length);
                File.WriteAllBytes(target, output);
                _acep2Original = output;
                MarkSaved();
            }
        }
        else
        {
            ApplyNotes();
            if (_isZip)
            {
                File.WriteAllBytes(target, JsonProjectSupport.WriteZip(_entries));
            }
            else
            {
                File.WriteAllBytes(target, JsonProjectSupport.Serialize(_root, _entries[0].HasBom));
            }
        }

        FilePath = target;
        FileName = Path.GetFileName(target);
        FileExtension = Path.GetExtension(target).ToLowerInvariant();
    }

    private static Song ParseSong(
        JsonObject root,
        bool allowEmpty,
        out Dictionary<Note, AceNoteBinding> bindings,
        out List<AceTrack> tracks,
        out int resolution,
        out bool resolutionWasDeclared)
    {
        var song = new Song();
        bindings = new Dictionary<Note, AceNoteBinding>();
        tracks = new List<AceTrack>();

        int declared = (int)(JsonProjectSupport.Long(root, "resolution", "Resolution", "ppq", "ticksPerQuarter") ?? 0);
        resolutionWasDeclared = declared > 0;
        resolution = resolutionWasDeclared ? declared : DefaultResolution;

        var tempoPoints = new List<TempoPoint>();
        foreach (var tempo in JsonProjectSupport.Objects(JsonProjectSupport.Array(root, "tempos", "Tempos")))
        {
            double? bpm = JsonProjectSupport.Double(tempo, "bpm", "Bpm", "value");
            long position = JsonProjectSupport.Long(tempo, "position", "Position", "pos") ?? 0;
            if (bpm is > 0)
            {
                tempoPoints.Add(new TempoPoint(TicksToBlicks(position, resolution), bpm.Value));
            }
        }

        song.Tempo = new TempoMap(tempoPoints
            .GroupBy(p => p.PositionBlicks)
            .Select(g => g.First()));

        foreach (var signature in JsonProjectSupport.Objects(JsonProjectSupport.Array(root, "timeSignatures", "TimeSignatures")))
        {
            int bar = (int)(JsonProjectSupport.Long(signature, "barPos", "bar", "BarPos", "Bar") ?? 0);
            int numerator = Math.Max(1, (int)(JsonProjectSupport.Long(signature, "numerator", "Numerator") ?? 4));
            int denominator = Math.Max(1, (int)(JsonProjectSupport.Long(signature, "denominator", "Denominator") ?? 4));
            song.TimeSignatures.Add(new TimeSignature(bar, numerator, denominator));
        }

        if (song.TimeSignatures.Count == 0)
        {
            int beats = (int)(JsonProjectSupport.Long(root, "beatsPerBar", "BeatsPerBar") ?? 4);
            song.TimeSignatures.Add(new TimeSignature(0, Math.Max(1, beats), 4));
        }

        var trackArray = JsonProjectSupport.Array(root, "tracks", "Tracks");
        if (trackArray is not null)
        {
            foreach (var trackNode in trackArray.OfType<JsonObject>())
            {
                if (!IsVocalTrack(trackNode))
                {
                    continue;
                }

                var songTrack = new SongTrack
                {
                    Name = JsonProjectSupport.Text(trackNode, "name", "Name") ?? $"Track {song.Tracks.Count + 1}",
                    Singer = ReadSinger(trackNode),
                    DisplayOrder = song.Tracks.Count
                };
                var track = new AceTrack { Node = trackNode, Song = songTrack };
                var patterns = JsonProjectSupport.Array(trackNode, "patterns", "Patterns");

                foreach (var patternNode in JsonProjectSupport.Objects(patterns))
                {
                    double patternPos = JsonProjectSupport.Double(patternNode, "pos", "Pos") ?? 0;
                    double clipPos = JsonProjectSupport.Double(patternNode, "clipPos", "ClipPos") ?? 0;
                    double clipDur = JsonProjectSupport.Double(patternNode, "clipDur", "ClipDur") ?? 0;
                    var notes = JsonProjectSupport.Array(patternNode, "notes", "Notes");
                    var pattern = new AcePattern
                    {
                        Node = patternNode,
                        Pos = patternPos,
                        ClipPos = clipPos,
                        ClipDur = clipDur,
                        Notes = notes
                    };
                    track.Patterns.Add(pattern);

                    foreach (var noteNode in JsonProjectSupport.Objects(notes))
                    {
                        var binding = ReadNote(noteNode, pattern, resolution);
                        binding.Track = track;
                        songTrack.Notes.Add(binding.Note);
                        bindings[binding.Note] = binding;
                    }
                }

                tracks.Add(track);
                song.Tracks.Add(songTrack);
            }
        }

        if (song.Tracks.Count == 0)
        {
            if (!allowEmpty)
            {
                throw new InvalidDataException(
                    "This ACE Studio project has no readable singer track. The file was not changed.");
            }

            var emptyTrack = new SongTrack { Name = "Vocal", DisplayOrder = 0 };
            var track = new AceTrack { Node = null, Song = emptyTrack };
            tracks.Add(track);
            song.Tracks.Add(emptyTrack);
        }

        return song;
    }

    private static bool IsVocalTrack(JsonObject track)
    {
        var type = JsonProjectSupport.Text(track, "type", "Type");
        if (type is not null)
        {
            return type.Equals("sing", StringComparison.OrdinalIgnoreCase) ||
                   type.Equals("vocal", StringComparison.OrdinalIgnoreCase);
        }

        return track["patterns"] is JsonArray && track["singers"] is JsonArray;
    }

    private static string? ReadSinger(JsonObject track)
    {
        var singers = JsonProjectSupport.Array(track, "singers", "Singers");
        var singerConfig = singers?.OfType<JsonObject>().FirstOrDefault();
        var singer = JsonProjectSupport.Object(singerConfig, "singer", "Singer");
        string? name = JsonProjectSupport.Text(singer, "name", "Name");
        if (name is not null)
        {
            return name;
        }

        var direct = track["singer"];
        if (direct is JsonValue value && value.TryGetValue(out string? text))
        {
            return text;
        }

        return null;
    }

    private static AceNoteBinding ReadNote(JsonObject node, AcePattern pattern, int resolution)
    {
        long? pos = JsonProjectSupport.Long(node, "pos", "Pos");
        long? duration = JsonProjectSupport.Long(node, "dur", "Dur", "duration");
        long? pitch = JsonProjectSupport.Long(node, "pitch", "Pitch");
        string? lyric = JsonProjectSupport.Text(node, "lyric", "Lyric");
        if (pos is null || duration is null || pitch is null || lyric is null)
        {
            throw new InvalidDataException(
                "This ACE Studio note is missing pos, dur, pitch or lyric. " +
                "The note layout is not supported and the file was not changed.");
        }

        var note = new Note
        {
            Start = TicksToBlicks((long)Math.Round(pattern.Pos) + pos.Value, resolution),
            Duration = Math.Max(1, TicksToBlicks(duration.Value, resolution)),
            Pitch = Math.Clamp((int)pitch.Value, 0, 127),
            Lyric = lyric
        };

        return new AceNoteBinding
        {
            Node = node,
            Pattern = pattern,
            Note = note,
            OriginalStart = note.Start,
            OriginalDuration = note.Duration,
            OriginalPitch = note.Pitch,
            OriginalLyric = note.Lyric
        };
    }

    private static string ReadVersion(JsonObject root)
    {
        string? version = JsonProjectSupport.Text(root, "version", "Version");
        if (version is null)
        {
            long? number = JsonProjectSupport.Long(root, "version", "Version");
            version = number?.ToString() ?? "unknown";
        }

        long? revision = JsonProjectSupport.Long(root, "versionRevision", "VersionRevision");
        string? revisionText = JsonProjectSupport.Text(root, "versionRevision", "VersionRevision");
        if (revision is not null)
        {
            return version + "." + revision.Value;
        }

        return revisionText is null ? version : version + "." + revisionText;
    }

    private bool HasNoteChanges()
    {
        foreach (var track in _tracks)
        {
            var bindings = _bindings
                .Where(pair => ReferenceEquals(pair.Value.Track, track))
                .ToList();
            if (bindings.Count != track.Song.Notes.Count)
            {
                return true;
            }

            foreach (var pair in bindings)
            {
                if (!track.Song.Notes.Contains(pair.Key) ||
                    pair.Key.Start != pair.Value.OriginalStart ||
                    pair.Key.Duration != pair.Value.OriginalDuration ||
                    pair.Key.Pitch != pair.Value.OriginalPitch ||
                    !string.Equals(pair.Key.Lyric, pair.Value.OriginalLyric, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private void MarkSaved()
    {
        foreach (var pair in _bindings)
        {
            pair.Value.OriginalStart = pair.Key.Start;
            pair.Value.OriginalDuration = pair.Key.Duration;
            pair.Value.OriginalPitch = pair.Key.Pitch;
            pair.Value.OriginalLyric = pair.Key.Lyric;
        }
    }

    private void ApplyNotes()
    {
        foreach (var track in _tracks)
        {
            if (track.Node is null)
            {
                if (track.Song.Notes.Count == 0)
                {
                    continue;
                }

                track.Node = CreateTrackNode(track);
                if (_root["tracks"] is JsonArray rootTracks)
                {
                    rootTracks.Add(track.Node);
                }
                else
                {
                    rootTracks = new JsonArray(track.Node);
                    _root["tracks"] = rootTracks;
                }
            }

            var managed = _bindings
                .Where(pair => ReferenceEquals(pair.Value.Track, track))
                .ToDictionary(pair => pair.Value.Node, pair => pair.Key);

            foreach (var pattern in track.Patterns)
            {
                if (pattern.Notes is null)
                {
                    continue;
                }

                for (int i = pattern.Notes.Count - 1; i >= 0; i--)
                {
                    if (pattern.Notes[i] is JsonObject node &&
                        managed.TryGetValue(node, out var note) &&
                        !track.Song.Notes.Contains(note))
                    {
                        pattern.Notes.RemoveAt(i);
                        _bindings.Remove(note);
                    }
                }
            }

            foreach (var note in track.Song.Notes)
            {
                if (!_bindings.TryGetValue(note, out var binding))
                {
                    var pattern = ChoosePattern(track, note);
                    binding = new AceNoteBinding
                    {
                        Node = CreateNote(track, note),
                        Pattern = pattern,
                        Note = note,
                        Track = track,
                        OriginalStart = note.Start,
                        OriginalDuration = note.Duration,
                        OriginalPitch = note.Pitch,
                        OriginalLyric = note.Lyric
                    };
                    pattern.Notes ??= new JsonArray();
                    pattern.Notes.Add(binding.Node);
                    _bindings[note] = binding;
                }

                long absolute = BlicksToTicks(note.Start);
                long relative = Math.Max(0, absolute - (long)Math.Round(binding.Pattern.Pos));
                binding.Node["pos"] = relative;
                binding.Node["dur"] = Math.Max(1, BlicksToTicks(note.Duration));
                binding.Node["pitch"] = Math.Clamp(note.Pitch, 0, 127);
                binding.Node["lyric"] = note.Lyric;

                if (binding.Pattern.ClipDur < relative + BlicksToTicks(note.Duration))
                {
                    binding.Pattern.ClipDur = relative + Math.Max(1, BlicksToTicks(note.Duration));
                    binding.Pattern.Node["clipDur"] = binding.Pattern.ClipDur;
                }

                if ((JsonProjectSupport.Long(binding.Pattern.Node, "dur", "Dur") ?? 0) <
                    relative + Math.Max(1, BlicksToTicks(note.Duration)))
                {
                    binding.Pattern.Node["dur"] = relative + Math.Max(1, BlicksToTicks(note.Duration));
                }
            }
        }
    }

    private AcePattern ChoosePattern(AceTrack track, Note note)
    {
        long absolute = BlicksToTicks(note.Start);
        var pattern = track.Patterns.FirstOrDefault(p =>
            absolute >= p.Pos && absolute <= p.Pos + Math.Max(1, p.ClipDur));
        if (pattern is not null)
        {
            return pattern;
        }

        pattern = track.Patterns.FirstOrDefault(p => p.Notes is not null);
        if (pattern is not null)
        {
            return pattern;
        }

        var node = new JsonObject
        {
            ["name"] = "Pattern",
            ["pos"] = absolute,
            ["dur"] = 1,
            ["clipPos"] = 0,
            ["clipDur"] = 1,
            ["notes"] = new JsonArray()
        };
        if (track.Node is not null)
        {
            if (JsonProjectSupport.Array(track.Node, "patterns", "Patterns") is not JsonArray existing)
            {
                existing = new JsonArray();
                track.Node["patterns"] = existing;
            }

            existing.Add(node);
        }

        pattern = new AcePattern
        {
            Node = node,
            Pos = absolute,
            ClipPos = 0,
            ClipDur = 1,
            Notes = (JsonArray)node["notes"]!
        };
        track.Patterns.Add(pattern);
        return pattern;
    }

    private JsonObject CreateTrackNode(AceTrack track)
    {
        return new JsonObject
        {
            ["type"] = "sing",
            ["name"] = track.Song.Name,
            ["patterns"] = new JsonArray(),
            ["singers"] = new JsonArray()
        };
    }

    private JsonObject CreateNote(AceTrack track, Note note)
    {
        var model = track.Patterns
            .Where(p => p.Notes is not null)
            .SelectMany(p => p.Notes!.OfType<JsonObject>())
            .FirstOrDefault();
        return model is not null
            ? (JsonObject)model.DeepClone()
            : new JsonObject { ["pos"] = 0, ["dur"] = 1, ["pitch"] = note.Pitch, ["lyric"] = note.Lyric };
    }

    private static long TicksToBlicks(long ticks, int resolution) =>
        (long)Math.Round(ticks * (TempoMap.BlicksPerQuarter / resolution), MidpointRounding.AwayFromZero);

    private long BlicksToTicks(long blicks) =>
        (long)Math.Round(blicks * (Resolution / TempoMap.BlicksPerQuarter), MidpointRounding.AwayFromZero);

    private sealed class AceTrack
    {
        public required JsonObject? Node { get; set; }
        public required SongTrack Song { get; init; }
        public List<AcePattern> Patterns { get; } = new();
    }

    private sealed class AcePattern
    {
        public required JsonObject Node { get; init; }
        public required double Pos { get; init; }
        public required double ClipPos { get; init; }
        public double ClipDur { get; set; }
        public JsonArray? Notes { get; set; }
    }

    private sealed class AceNoteBinding
    {
        public required JsonObject Node { get; init; }
        public required AcePattern Pattern { get; init; }
        public required Note Note { get; init; }
        public AceTrack? Track { get; set; }
        public long OriginalStart { get; set; }
        public long OriginalDuration { get; set; }
        public int OriginalPitch { get; set; }
        public string OriginalLyric { get; set; } = string.Empty;
    }
}
