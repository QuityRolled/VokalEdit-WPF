using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using VokalEdit.Core.Model;

namespace VokalEdit.Core.Projects;

/// <summary>
/// AISingers .aisp project. The file is two JSON objects separated by one
/// newline: a project head and a body with tracks. Unknown fields are kept.
/// Source: LibreSVIP plugins/aisp/model.py, aisingers_parser.py and
/// aisingers_generator.py.
/// </summary>
public sealed class AiSingersProjectFile : IEditorProject
{
    public const int TicksPerQuarter = 480;
    private const double BlicksPerUnit = 15.0 * TempoMap.BlicksPerQuarter / TicksPerQuarter;

    private readonly byte[] _original;
    private readonly bool _hasBom;
    private readonly JsonObject _head;
    private readonly JsonObject _body;
    private readonly List<AisTrack> _tracks = new();
    private readonly Dictionary<Note, AisNoteBinding> _bindings = new();

    private AiSingersProjectFile(
        Song song,
        string path,
        byte[] original,
        bool hasBom,
        JsonObject head,
        JsonObject body)
    {
        Song = song;
        FilePath = path;
        FileName = Path.GetFileName(path);
        FileExtension = Path.GetExtension(path).ToLowerInvariant();
        _original = original;
        _hasBom = hasBom;
        _head = head;
        _body = body;
    }

    public Song Song { get; }
    public string? FilePath { get; private set; }
    public string FileName { get; private set; }
    public string FileExtension { get; private set; }
    public int Resolution => TicksPerQuarter;
    public bool ResolutionWasDeclared => false;
    public string Shape => "two concatenated JSON objects";

    public static bool Detect(byte[] bytes)
    {
        return TrySplit(bytes, out var head, out var body) &&
               head["tempo"] is JsonArray &&
               head["signature"] is JsonArray &&
               body["tracks"] is JsonArray;
    }

    public static AiSingersProjectFile Load(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        if (!TrySplit(bytes, out var head, out var body))
        {
            throw new InvalidDataException(
                "This AISingers file is not two readable JSON objects. The file was not changed.");
        }

        if (head["tempo"] is not JsonArray || head["signature"] is not JsonArray ||
            body["tracks"] is not JsonArray)
        {
            throw new InvalidDataException(
                "This AISingers file has no readable tempo, signature or track list. The file was not changed.");
        }

        var song = new Song();
        var tempos = new List<TempoPoint>();
        foreach (var tempoNode in (head["tempo"] as JsonArray)?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>())
        {
            double? bpm = JsonProjectSupport.Double(tempoNode, "tempo_float");
            long? start = JsonProjectSupport.Long(tempoNode, "start_128");
            if (bpm is null || bpm <= 0 || start is null)
            {
                throw new InvalidDataException(
                    "This AISingers tempo is incomplete. The file was not changed.");
            }

            tempos.Add(new TempoPoint(start.Value * BlicksPerUnit, bpm.Value));
        }

        song.Tempo = new TempoMap(tempos);
        foreach (var signatureNode in (head["signature"] as JsonArray)?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>())
        {
            int numerator = (int)(JsonProjectSupport.Long(signatureNode, "beat_zi") ?? 4);
            int denominator = (int)(JsonProjectSupport.Long(signatureNode, "beat_mu") ?? 4);
            int bar = (int)(JsonProjectSupport.Long(signatureNode, "start_bar") ?? 0);
            song.TimeSignatures.Add(new TimeSignature(Math.Max(0, bar), Math.Max(1, numerator), Math.Max(1, denominator)));
        }

        if (song.TimeSignatures.Count == 0)
        {
            song.TimeSignatures.Add(new TimeSignature(0, 4, 4));
        }

        var tracks = new List<AisTrack>();
        var bindings = new Dictionary<Note, AisNoteBinding>();
        foreach (var trackNode in (body["tracks"] as JsonArray)?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>())
        {
            long type = JsonProjectSupport.Long(trackNode, "t") ?? 0;
            if (type != 0)
            {
                continue;
            }

            var songTrack = new SongTrack
            {
                Name = JsonProjectSupport.Text(trackNode, "n") ?? $"Track {song.Tracks.Count + 1}",
                DisplayOrder = song.Tracks.Count,
                Singer = JsonProjectSupport.Text(trackNode, "sn", "se")
            };
            var track = new AisTrack { Node = trackNode, Song = songTrack };
            foreach (var patternNode in (trackNode["im"] as JsonArray)?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>())
            {
                long patternStart = JsonProjectSupport.Long(patternNode, "s") ?? 0;
                foreach (var noteNode in (patternNode["n"] as JsonArray)?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>())
                {
                    long? start = JsonProjectSupport.Long(noteNode, "s");
                    long? length = JsonProjectSupport.Long(noteNode, "l");
                    long? midi = JsonProjectSupport.Long(noteNode, "m");
                    if (start is null || length is null || midi is null || length <= 0)
                    {
                        throw new InvalidDataException(
                            "This AISingers note is missing start, length or pitch. The file was not changed.");
                    }

                    var note = new Note
                    {
                        Start = (long)Math.Round((patternStart + start.Value) * BlicksPerUnit,
                            MidpointRounding.AwayFromZero),
                        Duration = Math.Max(1, (long)Math.Round(length.Value * BlicksPerUnit,
                            MidpointRounding.AwayFromZero)),
                        Pitch = Math.Clamp((int)midi.Value + 12, 0, 127),
                        Lyric = JsonProjectSupport.Text(noteNode, "ly") ?? string.Empty
                    };
                    songTrack.Notes.Add(note);
                    bindings[note] = new AisNoteBinding
                    {
                        Note = note,
                        Node = noteNode,
                        Notes = (JsonArray)patternNode["n"]!,
                        Pattern = patternNode,
                        Track = track,
                        PatternStart = patternStart,
                        OriginalStart = note.Start,
                        OriginalDuration = note.Duration,
                        OriginalPitch = note.Pitch,
                        OriginalLyric = note.Lyric
                    };
                }
            }

            tracks.Add(track);
            song.Tracks.Add(songTrack);
        }

        if (tracks.Count == 0)
        {
            throw new InvalidDataException(
                "This AISingers project has no readable singing track. The file was not changed.");
        }

        var result = new AiSingersProjectFile(song, path, bytes, HasBom(bytes), head, body);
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

        if (!HasChanges())
        {
            File.WriteAllBytes(target, _original);
            SetPath(target);
            return;
        }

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
                var patterns = track.Node["im"] as JsonArray;
                if (patterns is null)
                {
                    patterns = new JsonArray();
                    track.Node["im"] = patterns;
                }

                var pattern = patterns.OfType<JsonObject>().FirstOrDefault();
                if (pattern is null)
                {
                    pattern = new JsonObject
                    {
                        ["s"] = 0,
                        ["l"] = 0,
                        ["n"] = new JsonArray()
                    };
                    patterns.Add(pattern);
                }

                var notes = pattern["n"] as JsonArray;
                if (notes is null)
                {
                    notes = new JsonArray();
                    pattern["n"] = notes;
                }

                var node = new JsonObject
                {
                    ["s"] = 0,
                    ["l"] = 1,
                    ["m"] = Math.Clamp(note.Pitch - 12, 0, 127),
                    ["ly"] = note.Lyric,
                    ["py"] = note.Lyric
                };
                notes.Add(node);
                _bindings[note] = new AisNoteBinding
                {
                    Note = note,
                    Node = node,
                    Notes = notes,
                    Pattern = pattern,
                    Track = track,
                    PatternStart = JsonProjectSupport.Long(pattern, "s") ?? 0,
                    OriginalStart = long.MinValue,
                    OriginalDuration = note.Duration,
                    OriginalPitch = note.Pitch,
                    OriginalLyric = string.Empty
                };
            }

            foreach (var binding in _bindings.Values.Where(b => ReferenceEquals(b.Track, track)))
            {
                if (!track.Song.Notes.Contains(binding.Note))
                {
                    continue;
                }

                long relativeStart = BlicksToUnits(binding.Note.Start) - binding.PatternStart;
                if (relativeStart < 0)
                {
                    throw new InvalidDataException(
                        "An AISingers note was moved before its pattern. The file was not saved.");
                }

                if (binding.Note.Start != binding.OriginalStart ||
                    binding.Note.Duration != binding.OriginalDuration ||
                    binding.Note.Pitch != binding.OriginalPitch)
                {
                    binding.Node["s"] = relativeStart;
                    binding.Node["l"] = Math.Max(1, BlicksToUnits(binding.Note.Duration));
                    binding.Node["m"] = Math.Clamp(binding.Note.Pitch - 12, 0, 127);
                }

                if (!string.Equals(binding.Note.Lyric, binding.OriginalLyric, StringComparison.Ordinal))
                {
                    binding.Node["ly"] = binding.Note.Lyric;
                }

                long patternEnd = relativeStart + Math.Max(1, BlicksToUnits(binding.Note.Duration));
                if ((JsonProjectSupport.Long(binding.Pattern, "l") ?? 0) < patternEnd)
                {
                    binding.Pattern["l"] = patternEnd;
                }
            }
        }

        if (_body["tracks"] is JsonArray bodyTracks)
        {
            _body["num_track"] = bodyTracks.Count;
        }

        string text = _head.ToJsonString() + "\n" + _body.ToJsonString();
        File.WriteAllBytes(target, TextEncodings.Encode(text, new UTF8Encoding(_hasBom), _hasBom));
        SetPath(target);
    }

    private void SetPath(string target)
    {
        FilePath = target;
        FileName = Path.GetFileName(target);
        FileExtension = Path.GetExtension(target).ToLowerInvariant();
    }

    private bool HasChanges()
    {
        foreach (var track in _tracks)
        {
            var notes = track.Song.Notes;
            var bound = _bindings.Where(p => ReferenceEquals(p.Value.Track, track)).ToList();
            if (notes.Count != bound.Count)
            {
                return true;
            }

            foreach (var binding in bound.Select(p => p.Value))
            {
                if (!notes.Contains(binding.Note) ||
                    binding.Note.Start != binding.OriginalStart ||
                    binding.Note.Duration != binding.OriginalDuration ||
                    binding.Note.Pitch != binding.OriginalPitch ||
                    !string.Equals(binding.Note.Lyric, binding.OriginalLyric, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static long BlicksToUnits(long blicks) =>
        (long)Math.Round(blicks / BlicksPerUnit, MidpointRounding.AwayFromZero);

    private static bool HasBom(byte[] bytes) =>
        bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;

    private static bool TrySplit(byte[] bytes, out JsonObject head, out JsonObject body)
    {
        head = new JsonObject();
        body = new JsonObject();
        int offset = HasBom(bytes) ? 3 : 0;
        if (offset >= bytes.Length)
        {
            return false;
        }

        string text;
        try
        {
            text = new UTF8Encoding(false, true).GetString(bytes, offset, bytes.Length - offset);
        }
        catch (DecoderFallbackException)
        {
            return false;
        }

        for (int i = text.IndexOf('\n'); i >= 0; i = text.IndexOf('\n', i + 1))
        {
            string headText = text[..i].Trim();
            string bodyText = text[(i + 1)..].Trim();
            if (headText.Length == 0 || bodyText.Length == 0)
            {
                continue;
            }

            try
            {
                if (JsonNode.Parse(headText) is JsonObject headObject &&
                    JsonNode.Parse(bodyText) is JsonObject bodyObject)
                {
                    head = headObject;
                    body = bodyObject;
                    return true;
                }
            }
            catch (JsonException)
            {
                // Try the next newline.
            }
        }

        return false;
    }

    private sealed class AisTrack
    {
        public required JsonObject Node { get; init; }
        public required SongTrack Song { get; init; }
    }

    private sealed class AisNoteBinding
    {
        public required Note Note { get; init; }
        public required JsonObject Node { get; init; }
        public required JsonArray Notes { get; init; }
        public required JsonObject Pattern { get; init; }
        public required AisTrack Track { get; init; }
        public long PatternStart { get; init; }
        public long OriginalStart { get; init; }
        public long OriginalDuration { get; init; }
        public int OriginalPitch { get; init; }
        public string OriginalLyric { get; init; } = string.Empty;
    }
}
