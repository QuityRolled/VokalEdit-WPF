using System.Globalization;
using System.Text;
using VokalEdit.Core.Model;

namespace VokalEdit.Core.Projects;

/// <summary>
/// NIAONiao .nn project. The format is a line-oriented text file:
/// a header, a note count, then one note per line. Optional #CHORD and
/// #DRUM sections are kept as raw trailing lines.
/// Source: LibreSVIP plugins/nn/model.py, niaoniao_parser.py and template.py.
/// </summary>
public sealed class NiaoNiaoProjectFile : IEditorProject
{
    public const int TicksPerQuarter = 480;
    private const double BlicksPerTick = TempoMap.BlicksPerQuarter / TicksPerQuarter;

    private readonly byte[] _original;
    private readonly Encoding _encoding;
    private readonly bool _hasBom;
    private readonly string _newLine;
    private readonly bool _endsWithNewLine;
    private readonly List<string> _headerTokens;
    private readonly List<string> _suffixLines;
    private readonly List<NnNoteBinding> _bindings = new();
    private readonly int _version;
    private readonly int _multiplier;

    private NiaoNiaoProjectFile(
        Song song,
        string path,
        byte[] original,
        Encoding encoding,
        bool hasBom,
        string newLine,
        bool endsWithNewLine,
        List<string> headerTokens,
        List<string> suffixLines,
        int version)
    {
        Song = song;
        FilePath = path;
        FileName = Path.GetFileName(path);
        FileExtension = Path.GetExtension(path).ToLowerInvariant();
        _original = original;
        _encoding = encoding;
        _hasBom = hasBom;
        _newLine = newLine;
        _endsWithNewLine = endsWithNewLine;
        _headerTokens = headerTokens;
        _suffixLines = suffixLines;
        _version = version;
        _multiplier = version == 19 ? 60 : 30;
    }

    public Song Song { get; }
    public string? FilePath { get; private set; }
    public string FileName { get; private set; }
    public string FileExtension { get; private set; }
    public int Resolution => TicksPerQuarter;
    public bool ResolutionWasDeclared => false;
    public string Shape => "line-oriented NIAONiao text";

    public static bool Detect(byte[] bytes)
    {
        try
        {
            var text = Decode(bytes, out _, out _);
            var lines = SplitLines(text);
            return lines.Count >= 2 && TryReadHeader(lines[0], out _, out _, out _, out _, out _) &&
                   int.TryParse(lines[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out _);
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    public static NiaoNiaoProjectFile Load(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        string text = Decode(bytes, out var encoding, out bool hasBom);
        var lines = SplitLines(text);
        if (lines.Count < 2)
        {
            throw new InvalidDataException(
                "This NIAONiao file has no header. The file was not changed.");
        }

        if (!TryReadHeader(lines[0], out double tempo, out int numerator, out int denominator,
                out int version, out var headerTokens))
        {
            throw new InvalidDataException(
                "This NIAONiao header is not readable. The file was not changed.");
        }

        if (!int.TryParse(lines[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture,
                out int noteCount) || noteCount < 0)
        {
            throw new InvalidDataException(
                "This NIAONiao note count is not readable. The file was not changed.");
        }

        var noteLines = new List<string>();
        var suffixLines = new List<string>();
        bool inSuffix = false;
        for (int i = 2; i < lines.Count; i++)
        {
            string line = lines[i];
            if (line.StartsWith("#CHORD", StringComparison.Ordinal) ||
                line.StartsWith("#DRUM", StringComparison.Ordinal))
            {
                inSuffix = true;
            }

            if (inSuffix)
            {
                suffixLines.Add(line);
            }
            else if (line.Length > 0)
            {
                noteLines.Add(line);
            }
        }

        if (noteLines.Count != noteCount)
        {
            throw new InvalidDataException(
                "This NIAONiao note count does not match its note lines. The file was not changed.");
        }

        int multiplier = version == 19 ? 60 : 30;
        var song = new Song
        {
            Tempo = new TempoMap(new[] { new TempoPoint(0, tempo) })
        };
        song.TimeSignatures.Add(new TimeSignature(0, numerator, denominator));
        var track = new SongTrack { Name = "NIAONiao", DisplayOrder = 0 };
        song.Tracks.Add(track);

        var bindings = new List<NnNoteBinding>();
        foreach (string line in noteLines)
        {
            var tokens = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (tokens.Count < 14)
            {
                throw new InvalidDataException(
                    "This NIAONiao note has too few fields. The file was not changed.");
            }

            if (!int.TryParse(tokens[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int start) ||
                !int.TryParse(tokens[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int duration) ||
                !int.TryParse(tokens[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out int key) ||
                start < 0 || duration <= 0)
            {
                throw new InvalidDataException(
                    "This NIAONiao note has invalid timing or pitch. The file was not changed.");
            }

            var note = new Note
            {
                Start = (long)Math.Round(start * (double)multiplier * BlicksPerTick,
                    MidpointRounding.AwayFromZero),
                Duration = Math.Max(1, (long)Math.Round(duration * (double)multiplier * BlicksPerTick,
                    MidpointRounding.AwayFromZero)),
                Pitch = Math.Clamp(83 - key, 0, 127),
                Lyric = tokens[0]
            };
            track.Notes.Add(note);
            bindings.Add(new NnNoteBinding
            {
                Note = note,
                Tokens = tokens,
                OriginalStart = note.Start,
                OriginalDuration = note.Duration,
                OriginalPitch = note.Pitch,
                OriginalLyric = note.Lyric
            });
        }

        var result = new NiaoNiaoProjectFile(
            song, path, bytes, encoding, hasBom, DetectNewLine(text), text.EndsWith('\n'),
            headerTokens, suffixLines, version);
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

        var track = Song.Tracks.FirstOrDefault() ?? Song.EnsureTrack();
        var ordered = track.Notes.OrderBy(n => n.Start).ThenBy(n => n.Duration).ToList();
        var lines = new List<string>();
        var header = new List<string>(_headerTokens);
        header[0] = Song.TempoBpm.ToString("0.############", CultureInfo.InvariantCulture);
        header[1] = Song.TimeSignatures.FirstOrDefault().Numerator.ToString(CultureInfo.InvariantCulture);
        header[2] = Song.TimeSignatures.FirstOrDefault().Denominator.ToString(CultureInfo.InvariantCulture);
        header[3] = ComputeBarCount(track).ToString(CultureInfo.InvariantCulture);
        header[4] = _version.ToString(CultureInfo.InvariantCulture);
        lines.Add(string.Join(' ', header));
        lines.Add(ordered.Count.ToString(CultureInfo.InvariantCulture));

        foreach (var note in ordered)
        {
            var binding = _bindings.FirstOrDefault(b => ReferenceEquals(b.Note, note));
            var tokens = binding is null
                ? NewNoteTokens(note)
                : new List<string>(binding.Tokens);
            tokens[0] = SanitizeToken(note.Lyric, "a");
            if (binding is null || !string.Equals(note.Lyric, binding.OriginalLyric, StringComparison.Ordinal))
            {
                tokens[1] = SanitizeToken(note.Lyric, "a");
            }

            tokens[2] = UnitsFromBlicks(note.Start).ToString(CultureInfo.InvariantCulture);
            tokens[3] = Math.Max(1, UnitsFromBlicks(note.Duration)).ToString(CultureInfo.InvariantCulture);
            tokens[4] = (83 - Math.Clamp(note.Pitch, 0, 127)).ToString(CultureInfo.InvariantCulture);
            lines.Add(" " + string.Join(' ', tokens));
        }

        lines.AddRange(_suffixLines);
        string output = string.Join(_newLine, lines);
        if (_endsWithNewLine)
        {
            output += _newLine;
        }

        File.WriteAllBytes(target, TextEncodings.Encode(output, _encoding, _hasBom));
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

    private long ComputeBarCount(SongTrack track)
    {
        if (track.Notes.Count == 0)
        {
            return 0;
        }

        var signature = Song.TimeSignatures.FirstOrDefault();
        double barBlicks = TempoMap.BlicksPerQuarter * 4.0 * signature.Numerator / signature.Denominator;
        long end = track.Notes.Max(n => n.End);
        return (long)Math.Ceiling(end / barBlicks);
    }

    private List<string> NewNoteTokens(Note note) => new()
    {
        SanitizeToken(note.Lyric, "a"),
        SanitizeToken(note.Lyric, "a"),
        "0", "1", "23", "0", "50", "0", "0", "0", "0",
        "100," + string.Join(',', Enumerable.Repeat("50", 100)),
        "100," + string.Join(',', Enumerable.Repeat("50", 100)),
        "1"
    };

    private long UnitsFromBlicks(long blicks) =>
        (long)Math.Round(blicks / ((double)_multiplier * BlicksPerTick), MidpointRounding.AwayFromZero);

    private static string SanitizeToken(string text, string fallback)
    {
        string value = string.IsNullOrWhiteSpace(text) ? fallback : text.Trim();
        return value.Replace(' ', '_').Replace('\t', '_').Replace('\r', '_').Replace('\n', '_');
    }

    private static bool TryReadHeader(
        string line,
        out double tempo,
        out int numerator,
        out int denominator,
        out int version,
        out List<string> tokens)
    {
        tempo = 0;
        numerator = 0;
        denominator = 0;
        version = 0;
        tokens = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (tokens.Count < 10)
        {
            return false;
        }

        if (!double.TryParse(tokens[0], NumberStyles.Float, CultureInfo.InvariantCulture, out tempo) ||
            tempo <= 0 ||
            !int.TryParse(tokens[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out numerator) ||
            !int.TryParse(tokens[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out denominator) ||
            !int.TryParse(tokens[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out _) ||
            !int.TryParse(tokens[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out version) ||
            numerator <= 0 || denominator <= 0)
        {
            return false;
        }

        for (int i = 5; i < 10; i++)
        {
            if (tokens[i] != "0")
            {
                return false;
            }
        }

        return true;
    }

    private static string Decode(byte[] bytes, out Encoding encoding, out bool hasBom)
    {
        hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        encoding = new UTF8Encoding(hasBom, true);
        return encoding.GetString(bytes, hasBom ? 3 : 0, bytes.Length - (hasBom ? 3 : 0));
    }

    private static List<string> SplitLines(string text) =>
        text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').ToList();

    private static string DetectNewLine(string text) =>
        text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

    private sealed class NnNoteBinding
    {
        public required Note Note { get; init; }
        public required List<string> Tokens { get; init; }
        public long OriginalStart { get; init; }
        public long OriginalDuration { get; init; }
        public int OriginalPitch { get; init; }
        public string OriginalLyric { get; init; } = string.Empty;
    }
}
