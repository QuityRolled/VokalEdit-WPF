using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using VokalEdit.Core.Model;

namespace VokalEdit.Core.Projects;

/// <summary>
/// UtaFormatix Data (.ufdata). The format version 1 shape has a single
/// project; the projects array shape is also accepted and its first project
/// is edited. Unknown JSON keys stay in place.
/// </summary>
public sealed class UfDataProjectFile : IEditorProject
{
    private readonly JsonObject _root;
    private readonly JsonObject _project;
    private readonly JsonArray _tracks;
    private readonly int _version;
    private readonly int _resolution;
    private readonly bool _hasBom;
    private readonly Encoding _encoding;
    private readonly Dictionary<Note, JsonObject> _noteSources = new();
    private readonly List<UfTrack> _ufTracks = new();

    private UfDataProjectFile(byte[] bytes)
    {
        _hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        _encoding = new UTF8Encoding(_hasBom);
        string text = new UTF8Encoding(false).GetString(bytes, _hasBom ? 3 : 0, bytes.Length - (_hasBom ? 3 : 0));

        JsonNode? node;
        try
        {
            node = JsonNode.Parse(text);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("The UtaFormatix data is not valid JSON: " + ex.Message, ex);
        }

        _root = node as JsonObject
            ?? throw new InvalidDataException("The UtaFormatix data has no JSON object at its root.");
        _version = (int)(GetLong(_root, "formatVersion") ?? 0);
        if (_version <= 0)
        {
            throw new InvalidDataException("The UtaFormatix data has no valid formatVersion.");
        }

        _project = _root["project"] as JsonObject
            ?? (_root["projects"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault()
            ?? throw new InvalidDataException("The UtaFormatix data has no project.");

        _tracks = _project["tracks"] as JsonArray ?? new JsonArray();
        _resolution = (int)(GetLong(_project, "resolution") ?? 480);
        if (_resolution <= 0)
        {
            _resolution = 480;
        }

        Song = new Song();
        ReadTempoAndMeter();
        ReadTracks();
    }

    public Song Song { get; }

    public string? FilePath { get; private set; }

    public string FileName => string.IsNullOrEmpty(FilePath) ? "Untitled.ufdata" : Path.GetFileName(FilePath);

    public string FileExtension => ".ufdata";

    public int FormatVersion => _version;

    public static UfDataProjectFile Load(string path)
    {
        var project = new UfDataProjectFile(File.ReadAllBytes(path)) { FilePath = path };
        return project;
    }

    public void Save(string? path = null)
    {
        string target = path ?? FilePath ?? throw new InvalidOperationException("No file path to save to.");
        ApplySong();
        var options = new JsonSerializerOptions { WriteIndented = true };
        string text = _root.ToJsonString(options) + "\n";
        File.WriteAllBytes(target, TextEncodings.Encode(text, _encoding, _hasBom));
        FilePath = target;
    }

    public long TicksToBlicks(long ticks) =>
        (long)Math.Round(ticks * (TempoMap.BlicksPerQuarter / _resolution), MidpointRounding.AwayFromZero);

    public long BlicksToTicks(long blicks) =>
        (long)Math.Round(blicks * (_resolution / TempoMap.BlicksPerQuarter), MidpointRounding.AwayFromZero);

    private void ReadTempoAndMeter()
    {
        var tempos = new List<TempoPoint>();
        if (_project["tempos"] is JsonArray tempoArray)
        {
            foreach (var item in tempoArray.OfType<JsonObject>())
            {
                long tick = GetLong(item, "tickPosition") ?? GetLong(item, "position") ?? GetLong(item, "tick") ?? 0;
                double bpm = GetDouble(item, "bpm") ?? 120;
                if (bpm > 0)
                {
                    tempos.Add(new TempoPoint(TicksToBlicks(tick), bpm));
                }
            }
        }

        Song.Tempo = new TempoMap(tempos);

        if (_project["timeSignatures"] is JsonArray signatures)
        {
            foreach (var item in signatures.OfType<JsonObject>())
            {
                int measure = (int)(GetLong(item, "measurePosition") ?? GetLong(item, "measure") ?? 0);
                int numerator = Math.Max(1, (int)(GetLong(item, "numerator") ?? 4));
                int denominator = Math.Max(1, (int)(GetLong(item, "denominator") ?? 4));
                Song.TimeSignatures.Add(new TimeSignature(measure, numerator, denominator));
            }
        }

        if (Song.TimeSignatures.Count == 0)
        {
            Song.TimeSignatures.Add(new TimeSignature(0, 4, 4));
        }
    }

    private void ReadTracks()
    {
        string[] palette = { "#4CC2FF", "#B180FF", "#FF8A65", "#66BB6A", "#FFCA28", "#EC407A" };
        int index = 0;

        foreach (var trackNode in _tracks.OfType<JsonObject>())
        {
            var track = new SongTrack
            {
                Name = GetText(trackNode, "name") ?? $"Track {index + 1}",
                Color = palette[index % palette.Length],
                DisplayOrder = index
            };

            var notes = trackNode["notes"] as JsonArray;
            if (notes is not null)
            {
                foreach (var noteNode in notes.OfType<JsonObject>())
                {
                    long start = GetLong(noteNode, "tickOn") ?? GetLong(noteNode, "start") ?? 0;
                    long end = GetLong(noteNode, "tickOff") ??
                               (start + (GetLong(noteNode, "duration") ?? 0));
                    if (end <= start)
                    {
                        continue;
                    }

                    int pitch = (int)Math.Clamp(GetLong(noteNode, "key") ?? GetLong(noteNode, "pitch") ?? 60, 0, 127);
                    string lyric = GetText(noteNode, "lyric") ?? "a";
                    var note = new Note
                    {
                        Start = TicksToBlicks(start),
                        Duration = Math.Max(1, TicksToBlicks(end) - TicksToBlicks(start)),
                        Pitch = pitch,
                        Lyric = string.IsNullOrWhiteSpace(lyric) ? "a" : lyric
                    };

                    track.Notes.Add(note);
                    _noteSources[note] = noteNode;
                }
            }

            Song.Tracks.Add(track);
            _ufTracks.Add(new UfTrack { Node = trackNode, Notes = trackNode["notes"] as JsonArray, Song = track });
            index++;
        }

        if (Song.Tracks.Count == 0)
        {
            Song.Tracks.Add(new SongTrack { Name = "Track 1" });
        }
    }

    private void ApplySong()
    {
        foreach (var track in _ufTracks)
        {
            var sequence = track.Notes ??= new JsonArray();
            var managed = _noteSources
                .Where(pair => ReferenceEquals(pair.Value.Parent, sequence))
                .Select(pair => pair.Value)
                .ToList();

            foreach (var noteNode in managed)
            {
                sequence.Remove(noteNode);
            }

            foreach (var note in track.Song.Notes.OrderBy(n => n.Start))
            {
                var noteNode = _noteSources.GetValueOrDefault(note) ?? new JsonObject();
                noteNode["key"] = Math.Clamp(note.Pitch, 0, 127);
                noteNode["tickOn"] = Math.Max(0, BlicksToTicks(note.Start));
                noteNode["tickOff"] = Math.Max(1, BlicksToTicks(note.End));
                noteNode["lyric"] = note.Lyric;
                if (noteNode["phoneme"] is null && noteNode.Parent is null)
                {
                    noteNode["phoneme"] = null;
                }

                sequence.Add(noteNode);
                _noteSources[note] = noteNode;
            }
        }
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

    private sealed class UfTrack
    {
        public required JsonObject Node { get; init; }
        public JsonArray? Notes { get; set; }
        public required SongTrack Song { get; init; }
    }
}
