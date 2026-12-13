using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using VokalEdit.Core.Model;

namespace VokalEdit.Core.Projects;

/// <summary>
/// DiffSinger .ds project. The file is a JSON array of phrase segments.
/// Each segment stores note names and durations as space-separated strings.
/// The format has no tempo or time-signature field, so 120 BPM and 4/4 are
/// used. Source: DiffSinger docs, OpenUtau DiffSingerScript.cs and LibreSVIP
/// plugins/ds.
/// </summary>
public sealed class DiffSingerProjectFile : IEditorProject
{
    public const int TicksPerQuarter = 480;
    private const double DefaultBpm = 120;
    private const double BlicksPerSecond = TempoMap.BlicksPerQuarter * DefaultBpm / 60.0;
    private static readonly Regex NoteNamePattern = new(
        @"^([A-Ga-g])([#b]?)(-?\d+)([+-]\d+)?$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly byte[] _original;
    private readonly bool _hasBom;
    private readonly JsonArray _root;
    private readonly List<DsNoteBinding> _bindings = new();

    private DiffSingerProjectFile(Song song, string path, byte[] original, bool hasBom, JsonArray root)
    {
        Song = song;
        FilePath = path;
        FileName = Path.GetFileName(path);
        FileExtension = Path.GetExtension(path).ToLowerInvariant();
        _original = original;
        _hasBom = hasBom;
        _root = root;
    }

    public Song Song { get; }
    public string? FilePath { get; private set; }
    public string FileName { get; private set; }
    public string FileExtension { get; private set; }
    public int Resolution => TicksPerQuarter;
    public bool ResolutionWasDeclared => false;
    public string Shape => "JSON array of DiffSinger segments";

    public static bool Detect(byte[] bytes)
    {
        var root = TryParse(bytes);
        return root is not null &&
               root.OfType<JsonObject>().Any(segment =>
                   segment["note_seq"] is not null &&
                   segment["note_dur"] is not null &&
                   (segment["text"] is not null || segment["ph_seq"] is not null));
    }

    public static DiffSingerProjectFile Load(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        var root = TryParse(bytes);
        if (root is null)
        {
            throw new InvalidDataException(
                "This DiffSinger file is not a readable JSON array. The file was not changed.");
        }

        var song = new Song
        {
            Tempo = new TempoMap(new[] { new TempoPoint(0, DefaultBpm) })
        };
        song.TimeSignatures.Add(new TimeSignature(0, 4, 4));
        var track = new SongTrack { Name = "DiffSinger", DisplayOrder = 0 };
        song.Tracks.Add(track);

        var bindings = new List<DsNoteBinding>();
        foreach (var segment in root.OfType<JsonObject>())
        {
            var noteNames = ReadStringList(segment, "note_seq");
            var noteDurations = ReadDoubleList(segment, "note_dur");
            var texts = ReadStringList(segment, "text");
            if (noteNames.Count == 0 || noteDurations.Count != noteNames.Count || texts.Count == 0)
            {
                throw new InvalidDataException(
                    "This DiffSinger segment has no matching note, duration or lyric lists. The file was not changed.");
            }

            double offset = ReadDouble(segment, "offset");
            var slurs = ReadIntList(segment, "note_slur");
            if (slurs.Count > 0 && slurs.Count != noteNames.Count)
            {
                throw new InvalidDataException(
                    "This DiffSinger segment has a mismatched note_slur list. The file was not changed.");
            }

            double seconds = offset;
            int group = 0;
            for (int i = 0; i < noteNames.Count; i++)
            {
                if (i > 0 && (slurs.Count == 0 || slurs[i] == 0))
                {
                    group++;
                }

                if (group >= texts.Count)
                {
                    throw new InvalidDataException(
                        "This DiffSinger segment has fewer lyric tokens than note groups. The file was not changed.");
                }

                double duration = noteDurations[i];
                if (duration <= 0 || double.IsNaN(duration) || double.IsInfinity(duration))
                {
                    throw new InvalidDataException(
                        "This DiffSinger note has an invalid duration. The file was not changed.");
                }

                string noteName = noteNames[i];
                string text = texts[group];
                bool isRest = noteName.Equals("rest", StringComparison.OrdinalIgnoreCase) ||
                              text.Equals("SP", StringComparison.OrdinalIgnoreCase) ||
                              text.Equals("AP", StringComparison.OrdinalIgnoreCase);
                if (!isRest)
                {
                    int pitch = ParsePitch(noteName);
                    bool isSlur = slurs.Count > 0 && slurs[i] != 0;
                    var note = new Note
                    {
                        Start = (long)Math.Round(seconds * BlicksPerSecond, MidpointRounding.AwayFromZero),
                        Duration = Math.Max(1, (long)Math.Round(duration * BlicksPerSecond,
                            MidpointRounding.AwayFromZero)),
                        Pitch = pitch,
                        Lyric = isSlur ? "-" : text
                    };
                    track.Notes.Add(note);
                    bindings.Add(new DsNoteBinding
                    {
                        Note = note,
                        Segment = segment,
                        NoteIndex = i,
                        GroupIndex = group,
                        IsSlur = isSlur,
                        OriginalStart = note.Start,
                        OriginalDuration = note.Duration,
                        OriginalPitch = note.Pitch,
                        OriginalLyric = note.Lyric
                    });
                }

                seconds += duration;
            }
        }

        if (track.Notes.Count == 0)
        {
            throw new InvalidDataException(
                "This DiffSinger project has no readable notes. The file was not changed.");
        }

        var result = new DiffSingerProjectFile(song, path, bytes, HasBom(bytes), root);
        result._bindings.AddRange(bindings);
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

        var track = Song.Tracks.FirstOrDefault();
        if (track is null || track.Notes.Count != _bindings.Count)
        {
            throw new InvalidDataException(
                "DiffSinger note count changes are not supported safely. The file was not saved.");
        }

        foreach (var binding in _bindings)
        {
            if (!track.Notes.Contains(binding.Note))
            {
                throw new InvalidDataException(
                    "DiffSinger note deletion is not supported safely. The file was not saved.");
            }

            if (binding.Note.Start != binding.OriginalStart ||
                binding.Note.Duration != binding.OriginalDuration)
            {
                throw new InvalidDataException(
                    "DiffSinger timing changes are not supported safely. The file was not saved.");
            }

            if (binding.Note.Pitch != binding.OriginalPitch)
            {
                var names = ReadStringList(binding.Segment, "note_seq");
                names[binding.NoteIndex] = FormatPitch(binding.Note.Pitch);
                WriteStringList(binding.Segment, "note_seq", names);
            }

            if (!string.Equals(binding.Note.Lyric, binding.OriginalLyric, StringComparison.Ordinal))
            {
                if (binding.IsSlur)
                {
                    throw new InvalidDataException(
                        "DiffSinger slur lyric changes are not supported safely. The file was not saved.");
                }

                var texts = ReadStringList(binding.Segment, "text");
                if (binding.GroupIndex >= texts.Count)
                {
                    throw new InvalidDataException(
                        "This DiffSinger lyric group is missing. The file was not saved.");
                }

                texts[binding.GroupIndex] = binding.Note.Lyric;
                WriteStringList(binding.Segment, "text", texts);
            }
        }

        string json = _root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllBytes(target, TextEncodings.Encode(json, new UTF8Encoding(_hasBom), _hasBom));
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
        var track = Song.Tracks.FirstOrDefault();
        if (track is null || track.Notes.Count != _bindings.Count)
        {
            return true;
        }

        foreach (var binding in _bindings)
        {
            if (!track.Notes.Contains(binding.Note) ||
                binding.Note.Start != binding.OriginalStart ||
                binding.Note.Duration != binding.OriginalDuration ||
                binding.Note.Pitch != binding.OriginalPitch ||
                !string.Equals(binding.Note.Lyric, binding.OriginalLyric, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static JsonArray? TryParse(byte[] bytes)
    {
        int offset = HasBom(bytes) ? 3 : 0;
        if (offset >= bytes.Length)
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(bytes.AsSpan(offset)) as JsonArray;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool HasBom(byte[] bytes) =>
        bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;

    private static List<string> ReadStringList(JsonObject node, string key)
    {
        if (node[key] is JsonValue value && value.TryGetValue(out string? text))
        {
            return text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ToList();
        }

        if (node[key] is JsonArray array)
        {
            return array.Select(item => item?.GetValue<string>() ?? string.Empty).ToList();
        }

        return new List<string>();
    }

    private static List<double> ReadDoubleList(JsonObject node, string key)
    {
        if (node[key] is JsonValue value && value.TryGetValue(out string? text))
        {
            return text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Select(ParseDouble)
                .ToList();
        }

        if (node[key] is JsonArray array)
        {
            return array.Select(item => item is JsonValue v && v.TryGetValue(out double number)
                    ? number
                    : ParseDouble(item?.ToString() ?? string.Empty))
                .ToList();
        }

        return new List<double>();
    }

    private static List<int> ReadIntList(JsonObject node, string key)
    {
        if (node[key] is JsonValue value && value.TryGetValue(out string? text))
        {
            return text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Select(ParseInt)
                .ToList();
        }

        if (node[key] is JsonArray array)
        {
            return array.Select(item => item is JsonValue v && v.TryGetValue(out int number)
                    ? number
                    : ParseInt(item?.ToString() ?? string.Empty))
                .ToList();
        }

        return new List<int>();
    }

    private static void WriteStringList(JsonObject node, string key, List<string> values)
    {
        if (node[key] is JsonArray)
        {
            node[key] = new JsonArray(values.Select(item => JsonValue.Create(item)).ToArray());
        }
        else
        {
            node[key] = string.Join(' ', values);
        }
    }

    private static double ReadDouble(JsonObject node, string key)
    {
        if (node[key] is JsonValue value)
        {
            if (value.TryGetValue(out double number))
            {
                return number;
            }

            if (value.TryGetValue(out string? text))
            {
                return ParseDouble(text);
            }
        }

        return 0;
    }

    private static double ParseDouble(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            ? value
            : throw new InvalidDataException(
                "This DiffSinger number is not readable. The file was not changed.");

    private static int ParseInt(string text) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            ? value
            : throw new InvalidDataException(
                "This DiffSinger integer is not readable. The file was not changed.");

    private static int ParsePitch(string name)
    {
        var match = NoteNamePattern.Match(name);
        if (!match.Success)
        {
            throw new InvalidDataException(
                "This DiffSinger note name is not readable. The file was not changed.");
        }

        int semitone = char.ToUpperInvariant(match.Groups[1].Value[0]) switch
        {
            'C' => 0,
            'D' => 2,
            'E' => 4,
            'F' => 5,
            'G' => 7,
            'A' => 9,
            'B' => 11,
            _ => throw new InvalidDataException("This DiffSinger note name is not readable.")
        };
        if (match.Groups[2].Value == "#")
        {
            semitone++;
        }
        else if (match.Groups[2].Value == "b")
        {
            semitone--;
        }

        int octave = int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
        int pitch = (octave + 1) * 12 + semitone;
        if (pitch < 0 || pitch > 127)
        {
            throw new InvalidDataException(
                "This DiffSinger note is outside the MIDI range. The file was not changed.");
        }

        return pitch;
    }

    private static string FormatPitch(int pitch)
    {
        string[] names = { "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B" };
        int value = Math.Clamp(pitch, 0, 127);
        return names[value % 12] + (value / 12 - 1).ToString(CultureInfo.InvariantCulture);
    }

    private sealed class DsNoteBinding
    {
        public required Note Note { get; init; }
        public required JsonObject Segment { get; init; }
        public int NoteIndex { get; init; }
        public int GroupIndex { get; init; }
        public bool IsSlur { get; init; }
        public long OriginalStart { get; init; }
        public long OriginalDuration { get; init; }
        public int OriginalPitch { get; init; }
        public string OriginalLyric { get; init; } = string.Empty;
    }
}
