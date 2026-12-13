using System.Formats.Cbor;
using System.Text.Json.Nodes;
using VokalEdit.Core.Model;

namespace VokalEdit.Core.Projects;

/// <summary>
/// TuneLab project. The .tlp form is plain JSON; the .tlpx form is the same
/// model encoded as CBOR. Both are edited in place: unknown keys, tracks,
/// parts and note objects are kept and only note fields are changed.
/// Source: TuneLab's TuneLabProject.cs and LibreSVIP's tlp/tlpx plugins.
/// </summary>
public sealed class TuneLabProjectFile : IEditorProject
{
    public const int TicksPerQuarter = 480;

    private readonly JsonObject _root;
    private readonly bool _cbor;
    private readonly bool _hasBom;
    private readonly List<TuneLabTrack> _tracks = new();
    private readonly Dictionary<Note, TuneLabNoteBinding> _bindings = new();

    private TuneLabProjectFile(
        Song song,
        string path,
        JsonObject root,
        bool cbor,
        bool hasBom,
        string version)
    {
        Song = song;
        FilePath = path;
        FileName = Path.GetFileName(path);
        FileExtension = Path.GetExtension(path).ToLowerInvariant();
        _root = root;
        _cbor = cbor;
        _hasBom = hasBom;
        DeclaredVersion = version;
    }

    public Song Song { get; }
    public string? FilePath { get; private set; }
    public string FileName { get; private set; }
    public string FileExtension { get; private set; }
    public string DeclaredVersion { get; }
    public int Resolution => TicksPerQuarter;
    public bool ResolutionWasDeclared => false;
    public string Shape => _cbor ? "CBOR map" : "plain JSON object";

    public static bool LooksLike(JsonObject root)
    {
        // TuneLab keeps a song as tracks with parts (JSON), unlike Synthesizer V,
        // which stores notes in mainGroup/mainRef.
        return root["tracks"] is JsonArray tracks &&
               tracks.OfType<JsonObject>().Any(t => t["parts"] is JsonArray);
    }

    public static ProjectFormat Detect(byte[] bytes)
    {
        var root = JsonProjectSupport.TryParse(bytes);
        if (root is not null && LooksLike(root))
        {
            return ProjectFormat.TuneLabTlp;
        }

        if (CborJson.TryRead(bytes, out var cborRoot) && LooksLike(cborRoot))
        {
            return ProjectFormat.TuneLabTlpx;
        }

        return ProjectFormat.Unknown;
    }

    public static TuneLabProjectFile Load(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        bool cbor;
        JsonObject? root = JsonProjectSupport.TryParse(bytes);
        if (root is not null)
        {
            cbor = false;
        }
        else if (CborJson.TryRead(bytes, out var cborRoot))
        {
            root = cborRoot;
            cbor = true;
        }
        else
        {
            throw new InvalidDataException(
                "This is not a readable TuneLab JSON or CBOR project. The file was not changed.");
        }

        if (!LooksLike(root))
        {
            throw new InvalidDataException(
                "This TuneLab project has no readable tracks or timing data. The file was not changed.");
        }

        var song = new Song();
        var tempos = new List<TempoPoint>();
        foreach (var tempoNode in (root["tempos"] as JsonArray)?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>())
        {
            double? pos = JsonProjectSupport.Double(tempoNode, "pos");
            double? bpm = JsonProjectSupport.Double(tempoNode, "bpm");
            if (pos is null || bpm is null || bpm <= 0)
            {
                throw new InvalidDataException(
                    "This TuneLab tempo is incomplete. The file was not changed.");
            }

            tempos.Add(new TempoPoint(TicksToBlicksFromDouble(pos.Value), bpm.Value));
        }

        song.Tempo = new TempoMap(tempos.Count == 0
            ? new[] { new TempoPoint(0, 120) }
            : tempos);

        foreach (var signature in (root["timeSignatures"] as JsonArray)?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>())
        {
            int numerator = (int)(JsonProjectSupport.Long(signature, "numerator") ?? 4);
            int denominator = (int)(JsonProjectSupport.Long(signature, "denominator") ?? 4);
            int bar = (int)(JsonProjectSupport.Long(signature, "barIndex") ?? 0);
            song.TimeSignatures.Add(new TimeSignature(Math.Max(0, bar), Math.Max(1, numerator), Math.Max(1, denominator)));
        }

        if (song.TimeSignatures.Count == 0)
        {
            song.TimeSignatures.Add(new TimeSignature(0, 4, 4));
        }

        var tracks = new List<TuneLabTrack>();
        var bindings = new Dictionary<Note, TuneLabNoteBinding>();
        var trackArray = root["tracks"] as JsonArray;
        if (trackArray is not null)
        {
            foreach (var trackNode in trackArray.OfType<JsonObject>())
            {
                var parts = (trackNode["parts"] as JsonArray)?.OfType<JsonObject>().ToList()
                            ?? new List<JsonObject>();
                var midiParts = parts.Where(p => string.Equals(
                    JsonProjectSupport.Text(p, "type"), "midi", StringComparison.OrdinalIgnoreCase)).ToList();
                if (midiParts.Count == 0)
                {
                    continue;
                }

                var songTrack = new SongTrack
                {
                    Name = JsonProjectSupport.Text(trackNode, "name") ?? $"Track {song.Tracks.Count + 1}",
                    DisplayOrder = song.Tracks.Count,
                    Singer = midiParts
                        .Select(p => p["voice"] as JsonObject)
                        .Select(v => JsonProjectSupport.Text(v, "id"))
                        .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))
                };
                var track = new TuneLabTrack { Node = trackNode, Song = songTrack };
                foreach (var part in midiParts)
                {
                    double partPos = JsonProjectSupport.Double(part, "pos") ?? 0;
                    var notes = part["notes"] as JsonArray;
                    foreach (var noteNode in notes?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>())
                    {
                        var note = ReadNote(noteNode, partPos);
                        var binding = new TuneLabNoteBinding
                        {
                            Node = noteNode,
                            Notes = notes!,
                            Part = part,
                            Track = track,
                            PartPos = partPos,
                            Note = note,
                            OriginalStart = note.Start,
                            OriginalDuration = note.Duration,
                            OriginalPitch = note.Pitch,
                            OriginalLyric = note.Lyric
                        };
                        songTrack.Notes.Add(note);
                        bindings[note] = binding;
                    }
                }

                tracks.Add(track);
                song.Tracks.Add(songTrack);
            }
        }

        if (tracks.Count == 0)
        {
            throw new InvalidDataException(
                "This TuneLab project has no readable MIDI part. The file was not changed.");
        }

        var result = new TuneLabProjectFile(
            song, path, root, cbor,
            bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF,
            JsonProjectSupport.Long(root, "version")?.ToString() ?? "unknown");
        result._tracks.AddRange(tracks);
        foreach (var pair in bindings)
        {
            result._bindings[pair.Key] = pair.Value;
        }

        return result;
    }

    public void Save(string? path = null)
    {
        string target = path ?? FilePath ??
            throw new InvalidOperationException("The project has no file path.");
        ApplyNotes();

        if (_cbor)
        {
            File.WriteAllBytes(target, CborJson.Write(_root));
        }
        else
        {
            File.WriteAllBytes(target, JsonProjectSupport.Serialize(_root, _hasBom));
        }

        FilePath = target;
        FileName = Path.GetFileName(target);
        FileExtension = Path.GetExtension(target).ToLowerInvariant();
    }

    private static Note ReadNote(JsonObject node, double partPos)
    {
        double? pos = JsonProjectSupport.Double(node, "pos");
        double? dur = JsonProjectSupport.Double(node, "dur");
        long? pitch = JsonProjectSupport.Long(node, "pitch");
        string? lyric = JsonProjectSupport.Text(node, "lyric");
        if (pos is null || dur is null || pitch is null)
        {
            throw new InvalidDataException(
                "This TuneLab note is missing pos, dur or pitch. The file was not changed.");
        }

        return new Note
        {
            Start = TicksToBlicksFromDouble(partPos + pos.Value),
            Duration = Math.Max(1, TicksToBlicksFromDouble(dur.Value)),
            Pitch = Math.Clamp((int)pitch.Value, 0, 127),
            Lyric = lyric ?? string.Empty
        };
    }

    private void ApplyNotes()
    {
        foreach (var track in _tracks)
        {
            var trackBindings = _bindings
                .Where(pair => ReferenceEquals(pair.Value.Track, track))
                .ToList();

            foreach (var pair in trackBindings.Where(p => !track.Song.Notes.Contains(p.Key)))
            {
                pair.Value.Notes.Remove(pair.Value.Node);
                _bindings.Remove(pair.Key);
            }

            var boundNotes = trackBindings.Select(p => p.Key).ToHashSet();
            foreach (var note in track.Song.Notes.Where(n => !boundNotes.Contains(n)).ToList())
            {
                var part = track.Node["parts"] as JsonArray;
                var midiPart = part?.OfType<JsonObject>().FirstOrDefault(p =>
                    string.Equals(JsonProjectSupport.Text(p, "type"), "midi", StringComparison.OrdinalIgnoreCase));
                var notes = midiPart?["notes"] as JsonArray;
                if (midiPart is null || notes is null)
                {
                    throw new InvalidDataException(
                        "This TuneLab track has no MIDI part for a new note. The file was not saved.");
                }

                JsonObject node;
                if (notes.Count > 0 && notes[0] is JsonObject model)
                {
                    node = (JsonObject)model.DeepClone();
                    node.Remove("phonemes");
                }
                else
                {
                    node = new JsonObject
                    {
                        ["pos"] = 0.0,
                        ["dur"] = 480.0,
                        ["pitch"] = 60,
                        ["lyric"] = string.Empty,
                        ["pronunciation"] = string.Empty,
                        ["phonemes"] = new JsonArray(),
                        ["properties"] = new JsonObject()
                    };
                }

                notes.Add(node);
                var binding = new TuneLabNoteBinding
                {
                    Node = node,
                    Notes = notes,
                    Part = midiPart,
                    Track = track,
                    PartPos = JsonProjectSupport.Double(midiPart, "pos") ?? 0,
                    Note = note,
                    OriginalStart = long.MinValue,
                    OriginalDuration = note.Duration,
                    OriginalPitch = note.Pitch,
                    OriginalLyric = string.Empty
                };
                _bindings[note] = binding;
            }

            foreach (var binding in trackBindings.Select(p => p.Value)
                         .Concat(_bindings.Values.Where(b => ReferenceEquals(b.Track, track)))
                         .Distinct()
                         .Where(b => track.Song.Notes.Contains(b.Note)))
            {
                if (binding.Note.Start != binding.OriginalStart ||
                    binding.Note.Duration != binding.OriginalDuration ||
                    binding.Note.Pitch != binding.OriginalPitch)
                {
                    binding.Node["pos"] = BlicksToTicks(binding.Note.Start) - binding.PartPos;
                    binding.Node["dur"] = Math.Max(1, BlicksToTicks(binding.Note.Duration));
                    binding.Node["pitch"] = Math.Clamp(binding.Note.Pitch, 0, 127);
                }

                if (!string.Equals(binding.Note.Lyric, binding.OriginalLyric, StringComparison.Ordinal))
                {
                    binding.Node["lyric"] = binding.Note.Lyric;
                }
            }
        }
    }

    private static long TicksToBlicksFromDouble(double ticks) =>
        (long)Math.Round(ticks * (TempoMap.BlicksPerQuarter / TicksPerQuarter), MidpointRounding.AwayFromZero);

    private static long BlicksToTicks(long blicks) =>
        (long)Math.Round(blicks * (TicksPerQuarter / TempoMap.BlicksPerQuarter), MidpointRounding.AwayFromZero);

    private sealed class TuneLabTrack
    {
        public required JsonObject Node { get; init; }
        public required SongTrack Song { get; init; }
    }

    private sealed class TuneLabNoteBinding
    {
        public required JsonObject Node { get; init; }
        public required JsonArray Notes { get; init; }
        public required JsonObject Part { get; init; }
        public required TuneLabTrack Track { get; init; }
        public double PartPos { get; init; }
        public required Note Note { get; init; }
        public long OriginalStart { get; init; }
        public long OriginalDuration { get; init; }
        public int OriginalPitch { get; init; }
        public string OriginalLyric { get; init; } = string.Empty;
    }
}

internal static class CborJson
{
    public static bool TryRead(byte[] bytes, out JsonObject root)
    {
        root = new JsonObject();
        try
        {
            var reader = new CborReader(bytes);
            var value = ReadValue(reader);
            if (reader.BytesRemaining != 0 || value is not JsonObject obj)
            {
                return false;
            }

            root = obj;
            return true;
        }
        catch (Exception) when (bytes.Length > 0)
        {
            return false;
        }
    }

    private const string ByteStringKey = "$vokal_cbor_bytes";

    public static byte[] Write(JsonNode root)
    {
        var writer = new CborWriter(CborConformanceMode.Lax);
        WriteValue(writer, root);
        return writer.Encode();
    }

    private static JsonNode? ReadValue(CborReader reader)
    {
        return reader.PeekState() switch
        {
            CborReaderState.StartMap => ReadMap(reader),
            CborReaderState.StartArray => ReadArray(reader),
            CborReaderState.TextString => JsonValue.Create(reader.ReadTextString()),
            CborReaderState.ByteString => new JsonObject
            {
                [ByteStringKey] = Convert.ToBase64String(reader.ReadByteString())
            },
            CborReaderState.Boolean => JsonValue.Create(reader.ReadBoolean()),
            CborReaderState.Null => ReadNull(reader),
            CborReaderState.UnsignedInteger or CborReaderState.NegativeInteger =>
                JsonValue.Create(reader.ReadInt64()),
            CborReaderState.HalfPrecisionFloat or CborReaderState.SinglePrecisionFloat or
                CborReaderState.DoublePrecisionFloat => JsonValue.Create(reader.ReadDouble()),
            _ => throw new InvalidDataException("Unsupported CBOR value.")
        };
    }

    private static JsonNode? ReadNull(CborReader reader)
    {
        reader.ReadNull();
        return null;
    }

    private static JsonObject ReadMap(CborReader reader)
    {
        reader.ReadStartMap();
        var result = new JsonObject();
        while (reader.PeekState() != CborReaderState.EndMap)
        {
            string key = reader.ReadTextString();
            result[key] = ReadValue(reader);
        }

        reader.ReadEndMap();
        return result;
    }

    private static JsonArray ReadArray(CborReader reader)
    {
        reader.ReadStartArray();
        var result = new JsonArray();
        while (reader.PeekState() != CborReaderState.EndArray)
        {
            result.Add(ReadValue(reader));
        }

        reader.ReadEndArray();
        return result;
    }

    private static void WriteValue(CborWriter writer, JsonNode? node)
    {
        switch (node)
        {
            case null:
                writer.WriteNull();
                break;
            case JsonObject obj when obj.Count == 1 &&
                                     obj[ByteStringKey] is JsonValue bytes &&
                                     bytes.TryGetValue(out string? base64):
                writer.WriteByteString(Convert.FromBase64String(base64));
                break;
            case JsonObject obj:
                writer.WriteStartMap(obj.Count);
                foreach (var pair in obj)
                {
                    writer.WriteTextString(pair.Key);
                    WriteValue(writer, pair.Value);
                }

                writer.WriteEndMap();
                break;
            case JsonArray array:
                writer.WriteStartArray(array.Count);
                foreach (var item in array)
                {
                    WriteValue(writer, item);
                }

                writer.WriteEndArray();
                break;
            case JsonValue value:
                if (value.TryGetValue(out string? text))
                {
                    writer.WriteTextString(text);
                }
                else if (value.TryGetValue(out long integer))
                {
                    writer.WriteInt64(integer);
                }
                else if (value.TryGetValue(out int integer32))
                {
                    writer.WriteInt32(integer32);
                }
                else if (value.TryGetValue(out double real))
                {
                    writer.WriteDouble(real);
                }
                else if (value.TryGetValue(out bool flag))
                {
                    writer.WriteBoolean(flag);
                }
                else
                {
                    throw new InvalidDataException("Unsupported TuneLab CBOR value.");
                }

                break;
            default:
                throw new InvalidDataException("Unsupported TuneLab CBOR value.");
        }
    }
}
