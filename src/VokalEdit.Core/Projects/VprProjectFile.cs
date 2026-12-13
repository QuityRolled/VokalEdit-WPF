using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using VokalEdit.Core.Model;

namespace VokalEdit.Core.Projects;

/// <summary>
/// A VOCALOID 5/6 .vpr project. The ZIP container is kept in its original
/// entry order. Sequence JSON is edited in place, so unknown fields and all
/// non-note data stay unchanged.
/// </summary>
public sealed class VprProjectFile : IEditorProject
{
    private readonly List<VprEntry> _entries = new();
    private readonly List<VprSequence> _sequences = new();
    private readonly List<VprTrack> _tracks = new();
    private readonly Dictionary<Note, VprNoteBinding> _bindings = new();
    private readonly int _resolution;

    private VprProjectFile(byte[] bytes)
    {
        using var input = new MemoryStream(bytes, writable: false);
        using var archive = new ZipArchive(input, ZipArchiveMode.Read);

        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
            {
                continue;
            }

            using var stream = entry.Open();
            using var output = new MemoryStream();
            stream.CopyTo(output);
            var data = output.ToArray();
            _entries.Add(new VprEntry { Name = entry.FullName, Data = data });
        }

        if (_entries.Count == 0)
        {
            throw new InvalidDataException("The .vpr archive is empty.");
        }

        string? manifestVersion = null;
        foreach (var entry in _entries)
        {
            if (manifestVersion is null && LooksLikeManifest(entry.Data))
            {
                try
                {
                    int offset = entry.HasBom ? 3 : 0;
                    var manifest = JsonNode.Parse(entry.Data.AsSpan(offset)) as JsonObject;
                    manifestVersion = manifest is null ? null : GetText(manifest, "version");
                }
                catch (JsonException)
                {
                    // The manifest is optional; ignore a malformed one.
                }
            }

            if (!LooksLikeVpr(entry.Data))
            {
                continue;
            }

            JsonObject root;
            try
            {
                int offset = entry.HasBom ? 3 : 0;
                root = (JsonObject)JsonNode.Parse(entry.Data.AsSpan(offset))!;
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException("A .vpr sequence is not valid JSON: " + ex.Message, ex);
            }

            var sequence = new VprSequence { Entry = entry, Root = root };
            _sequences.Add(sequence);
            entry.Sequence = sequence;
        }

        if (_sequences.Count == 0)
        {
            throw new InvalidDataException("The .vpr archive has no sequence with tracks and a master track.");
        }

        string version = ReadVersion(_sequences[0].Root);
        DeclaredVersion = version.Contains('?') && manifestVersion is not null ? manifestVersion : version;
        _resolution = ReadResolution(_sequences[0].Root);
        if (_resolution <= 0)
        {
            throw new InvalidDataException("The .vpr file has an invalid position resolution.");
        }

        Song = new Song();
        ReadTempoAndMeter(_sequences[0].Root);
        foreach (var sequence in _sequences)
        {
            ReadTracks(sequence);
        }

        if (Song.Tracks.Count == 0)
        {
            Song.Tracks.Add(new SongTrack { Name = "Track 1" });
        }
    }

    public Song Song { get; }

    public string? FilePath { get; private set; }

    public string FileName => string.IsNullOrEmpty(FilePath) ? "Untitled.vpr" : Path.GetFileName(FilePath);

    public string FileExtension => ".vpr";

    public string DeclaredVersion { get; }

    public int Resolution => _resolution;

    public static VprProjectFile Load(string path)
    {
        var project = new VprProjectFile(File.ReadAllBytes(path)) { FilePath = path };
        return project;
    }

    public void Save(string? path = null)
    {
        string target = path ?? FilePath ?? throw new InvalidOperationException("No file path to save to.");
        ApplySong();

        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in _entries)
            {
                var zipEntry = archive.CreateEntry(entry.Name, CompressionLevel.Optimal);
                using var stream = zipEntry.Open();
                if (entry.Sequence is not null)
                {
                    var json = entry.Sequence.Root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
                    var data = TextEncodings.Encode(json + "\n", new UTF8Encoding(false), entry.HasBom);
                    stream.Write(data);
                }
                else
                {
                    stream.Write(entry.Data);
                }
            }
        }

        File.WriteAllBytes(target, output.ToArray());
        FilePath = target;
    }

    public long TicksToBlicks(long ticks) =>
        (long)Math.Round(ticks * (TempoMap.BlicksPerQuarter / _resolution), MidpointRounding.AwayFromZero);

    public long BlicksToTicks(long blicks) =>
        (long)Math.Round(blicks * (_resolution / TempoMap.BlicksPerQuarter), MidpointRounding.AwayFromZero);

    private static bool LooksLikeManifest(byte[] data)
    {
        if (data.Length == 0)
        {
            return false;
        }

        int offset = data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF ? 3 : 0;
        if (offset >= data.Length || data[offset] != (byte)'{')
        {
            return false;
        }

        try
        {
            var root = JsonNode.Parse(data.AsSpan(offset)) as JsonObject;
            return root is not null &&
                   root["masterTrack"] is null &&
                   root["version"] is JsonValue &&
                   (root["entries"] is JsonArray || root["files"] is JsonArray);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static bool LooksLikeVpr(byte[] data)
    {
        if (data.Length == 0)
        {
            return false;
        }

        int offset = data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF ? 3 : 0;
        if (offset >= data.Length || data[offset] != (byte)'{')
        {
            return false;
        }

        try
        {
            var root = JsonNode.Parse(data.AsSpan(offset)) as JsonObject;
            return root is not null &&
                   root["masterTrack"] is JsonObject &&
                   root["tracks"] is JsonArray;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string ReadVersion(JsonObject root)
    {
        if (root["version"] is JsonObject version)
        {
            string major = GetLong(version, "major")?.ToString() ?? GetText(version, "major") ?? "?";
            string minor = GetLong(version, "minor")?.ToString() ?? GetText(version, "minor") ?? "?";
            string revision = GetLong(version, "revision")?.ToString() ?? GetText(version, "revision") ?? "?";
            return $"{major}.{minor}.{revision}";
        }

        return GetText(root, "version") ?? "unknown";
    }

    private static int ReadResolution(JsonObject root)
    {
        foreach (var key in new[] { "resolution", "ppq", "ticksPerQuarter", "ticksPerBeat" })
        {
            if (GetLong(root, key) is > 0 and var value)
            {
                return (int)value;
            }
        }

        if (root["masterTrack"] is JsonObject master)
        {
            foreach (var key in new[] { "resolution", "ppq", "ticksPerQuarter", "ticksPerBeat" })
            {
                if (GetLong(master, key) is > 0 and var value)
                {
                    return (int)value;
                }
            }
        }

        // VOCALOID 5/6 files do not store a resolution field. The format uses
        // 480 ticks per quarter. A file that declares a resolution uses it.
        return 480;
    }

    private void ReadTempoAndMeter(JsonObject root)
    {
        var tempos = new List<TempoPoint>();
        if (root["masterTrack"] is JsonObject master &&
            master["tempo"] is JsonObject tempo &&
            tempo["events"] is JsonArray tempoEvents)
        {
            foreach (var item in tempoEvents.OfType<JsonObject>())
            {
                long tick = GetLong(item, "pos") ?? 0;
                double raw = GetDouble(item, "value") ?? 12000;
                double bpm = raw / 100.0;
                if (bpm > 0)
                {
                    tempos.Add(new TempoPoint(TicksToBlicks(tick), bpm));
                }
            }
        }

        Song.Tempo = new TempoMap(tempos);

        if (root["masterTrack"] is JsonObject masterTrack &&
            masterTrack["timeSig"] is JsonObject timeSig &&
            timeSig["events"] is JsonArray timeEvents)
        {
            foreach (var item in timeEvents.OfType<JsonObject>())
            {
                int bar = (int)(GetLong(item, "bar") ?? 0);
                int numerator = Math.Max(1, (int)(GetLong(item, "numer") ?? 4));
                int denominator = Math.Max(1, (int)(GetLong(item, "denom") ?? 4));
                Song.TimeSignatures.Add(new TimeSignature(bar, numerator, denominator));
            }
        }

        if (Song.TimeSignatures.Count == 0)
        {
            Song.TimeSignatures.Add(new TimeSignature(0, 4, 4));
        }
    }

    private void ReadTracks(VprSequence sequence)
    {
        if (sequence.Root["tracks"] is not JsonArray tracks)
        {
            throw new InvalidDataException("The .vpr sequence has no track list.");
        }

        string[] palette = { "#4CC2FF", "#B180FF", "#FF8A65", "#66BB6A", "#FFCA28", "#EC407A" };
        int index = Song.Tracks.Count;

        foreach (var trackNode in tracks.OfType<JsonObject>())
        {
            bool isVocal = IsVocalTrack(trackNode);
            var songTrack = new SongTrack
            {
                Name = GetText(trackNode, "name") ?? $"Track {index + 1}",
                Color = palette[index % palette.Length],
                DisplayOrder = index,
                IsInstrumental = !isVocal
            };

            var track = new VprTrack
            {
                Sequence = sequence,
                Node = trackNode,
                Song = songTrack
            };

            if (trackNode["parts"] is JsonArray parts)
            {
                foreach (var partNode in parts.OfType<JsonObject>())
                {
                    var part = new VprPart
                    {
                        Node = partNode,
                        Pos = GetLong(partNode, "pos") ?? 0,
                        Notes = partNode["notes"] as JsonArray
                    };

                    track.Parts.Add(part);

                    if (part.Notes is null)
                    {
                        continue;
                    }

                    foreach (var noteNode in part.Notes.OfType<JsonObject>())
                    {
                        long? relative = GetLong(noteNode, "pos");
                        long? duration = GetLong(noteNode, "duration");
                        long? pitch = GetLong(noteNode, "number");
                        string? lyric = GetText(noteNode, "lyric");
                        if (relative is null || duration is null || pitch is null || lyric is null)
                        {
                            throw new InvalidDataException(
                                "This .vpr note layout is not supported. A note is missing pos, duration, number or lyric. " +
                                "The file was not changed.");
                        }

                        if (duration <= 0)
                        {
                            continue;
                        }

                        long startTick = part.Pos + relative.Value;
                        long start = TicksToBlicks(startTick);
                        long end = TicksToBlicks(startTick + duration.Value);

                        var note = new Note
                        {
                            Start = start,
                            Duration = Math.Max(1, end - start),
                            Pitch = (int)Math.Clamp(pitch.Value, 0, 127),
                            Lyric = string.IsNullOrWhiteSpace(lyric) ? "a" : lyric
                        };

                        songTrack.Notes.Add(note);
                        _bindings[note] = new VprNoteBinding { Part = part, Note = noteNode };
                    }
                }
            }

            _tracks.Add(track);
            Song.Tracks.Add(songTrack);
            index++;
        }
    }

    private static bool IsVocalTrack(JsonObject track)
    {
        var type = track["type"];
        if (type is JsonValue value)
        {
            if (value.TryGetValue(out int number))
            {
                return number == 2;
            }

            if (value.TryGetValue(out string? text))
            {
                return text.Contains("vocal", StringComparison.OrdinalIgnoreCase);
            }
        }

        return track["parts"] is JsonArray;
    }

    private void ApplySong()
    {
        foreach (var track in _tracks)
        {
            foreach (var part in track.Parts)
            {
                if (part.Notes is null)
                {
                    continue;
                }

                var managed = _bindings
                    .Where(pair => ReferenceEquals(pair.Value.Part, part))
                    .Select(pair => pair.Value.Note)
                    .ToList();

                foreach (var noteNode in managed)
                {
                    part.Notes.Remove(noteNode);
                }
            }

            foreach (var note in track.Song.Notes.OrderBy(n => n.Start))
            {
                var binding = _bindings.GetValueOrDefault(note);
                var part = binding?.Part ?? ChoosePart(track, note);
                var noteNode = binding?.Note ?? new JsonObject();

                long absolute = Math.Max(0, BlicksToTicks(note.Start));
                if (absolute < part.Pos)
                {
                    long shift = part.Pos - absolute;
                    part.Pos = absolute;
                    if (part.Notes is not null)
                    {
                        foreach (var other in part.Notes.OfType<JsonObject>())
                        {
                            if (GetLong(other, "pos") is { } otherPos)
                            {
                                other["pos"] = otherPos + shift;
                            }
                        }
                    }
                }

                long relative = Math.Max(0, absolute - part.Pos);
                long duration = Math.Max(1, BlicksToTicks(note.Duration));

                noteNode["pos"] = relative;
                noteNode["duration"] = duration;
                noteNode["number"] = Math.Clamp(note.Pitch, 0, 127);
                noteNode["lyric"] = note.Lyric;
                if (noteNode["phoneme"] is null)
                {
                    noteNode["phoneme"] = string.Empty;
                }

                if (noteNode["velocity"] is null)
                {
                    noteNode["velocity"] = 64;
                }

                part.Notes ??= new JsonArray();
                part.Notes.Add(noteNode);
                _bindings[note] = new VprNoteBinding { Part = part, Note = noteNode };
            }

            foreach (var part in track.Parts)
            {
                if (part.Notes is null || part.Notes.Count == 0)
                {
                    continue;
                }

                long maxEnd = 0;
                foreach (var noteNode in part.Notes.OfType<JsonObject>())
                {
                    long pos = GetLong(noteNode, "pos") ?? 0;
                    long duration = GetLong(noteNode, "duration") ?? 0;
                    maxEnd = Math.Max(maxEnd, pos + duration);
                }

                if (maxEnd > (GetLong(part.Node, "duration") ?? 0))
                {
                    part.Node["duration"] = maxEnd;
                }
            }
        }
    }

    private VprPart ChoosePart(VprTrack track, Note note)
    {
        long tick = Math.Max(0, BlicksToTicks(note.Start));
        var part = track.Parts.FirstOrDefault(p =>
            p.Notes is not null &&
            tick >= p.Pos &&
            tick <= p.Pos + (GetLong(p.Node, "duration") ?? 0));
        part ??= track.Parts.FirstOrDefault(p => p.Notes is not null);
        if (part is not null)
        {
            return part;
        }

        var node = new JsonObject
        {
            ["name"] = "Part",
            ["pos"] = tick,
            ["duration"] = 0,
            ["notes"] = new JsonArray()
        };

        if (track.Node["parts"] is not JsonArray parts)
        {
            parts = new JsonArray();
            track.Node["parts"] = parts;
        }

        parts.Add(node);
        part = new VprPart { Node = node, Pos = 0, Notes = (JsonArray)node["notes"]! };
        track.Parts.Add(part);
        return part;
    }

    private static string? GetText(JsonObject node, string key)
    {
        var value = node[key];
        return value is JsonValue jsonValue && jsonValue.TryGetValue(out string? text) ? text : null;
    }

    private static long? GetLong(JsonObject node, string key)
    {
        var value = node[key];
        return value is JsonValue jsonValue && jsonValue.TryGetValue(out long number) ? number : null;
    }

    private static double? GetDouble(JsonObject node, string key)
    {
        var value = node[key];
        return value is JsonValue jsonValue && jsonValue.TryGetValue(out double number) ? number : null;
    }

    private sealed class VprEntry
    {
        public required string Name { get; init; }
        public required byte[] Data { get; init; }
        public VprSequence? Sequence { get; set; }
        public bool HasBom => Data.Length >= 3 && Data[0] == 0xEF && Data[1] == 0xBB && Data[2] == 0xBF;
    }

    private sealed class VprSequence
    {
        public required VprEntry Entry { get; init; }
        public required JsonObject Root { get; init; }
    }

    private sealed class VprTrack
    {
        public required VprSequence Sequence { get; init; }
        public required JsonObject Node { get; init; }
        public required SongTrack Song { get; init; }
        public List<VprPart> Parts { get; } = new();
    }

    private sealed class VprPart
    {
        public required JsonObject Node { get; init; }
        public long Pos { get; set; }
        public JsonArray? Notes { get; set; }
    }

    private sealed class VprNoteBinding
    {
        public required VprPart Part { get; init; }
        public required JsonObject Note { get; init; }
    }
}
