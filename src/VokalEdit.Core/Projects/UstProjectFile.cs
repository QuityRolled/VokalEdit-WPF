using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using VokalEdit.Core.Model;

namespace VokalEdit.Core.Projects;

/// <summary>
/// A UTAU .ust text project. Notes in UTAU have no absolute position: each
/// note block stores only a Length, so positions are rebuilt from the order of
/// the blocks (and from rest blocks with Lyric=R). The original line structure,
/// unknown sections and unknown note fields are kept when the file is saved.
/// </summary>
public sealed class UstProjectFile : IEditorProject
{
    private static readonly Regex SectionHeader = new(@"^\[#([^\]]+)\]$", RegexOptions.Compiled);
    private static readonly Regex TrackStart = new(@"^\[#TRACK(\d+)\]$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex TrackEnd = new(@"^\[#TRACK(\d+)END\]$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex NoteBlock = new(@"^\[#(\d+)\]$", RegexOptions.Compiled);

    private readonly List<string> _lines;
    private readonly string _newLine;
    private readonly bool _trailingNewline;
    private readonly Encoding _encoding;
    private readonly bool _hasBom;
    private readonly List<UstTrackSection> _sections = new();
    private readonly Dictionary<Note, List<string>> _noteSources = new();

    private UstProjectFile(byte[] bytes)
    {
        string text = TextEncodings.Decode(bytes, out var encoding, out bool hasBom, out _);
        _encoding = encoding;
        _hasBom = hasBom;
        _trailingNewline = text.EndsWith('\n') || text.EndsWith('\r');
        _newLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

        string normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        _lines = normalized.Split('\n').ToList();
        if (_trailingNewline && _lines.Count > 0 && _lines[^1].Length == 0)
        {
            _lines.RemoveAt(_lines.Count - 1);
        }

        Song = new Song();
        double tempo = ReadTempo();
        Song.Tempo = new TempoMap(new[] { new TempoPoint(0, tempo) });
        Song.TimeSignatures.Add(new TimeSignature(0, 4, 4));

        ReadTracks();
    }

    public Song Song { get; }

    public string? FilePath { get; private set; }

    public string FileName => string.IsNullOrEmpty(FilePath) ? "Untitled.ust" : Path.GetFileName(FilePath);

    public string FileExtension => ".ust";

    public static UstProjectFile Load(string path)
    {
        var project = new UstProjectFile(File.ReadAllBytes(path)) { FilePath = path };
        return project;
    }

    public void Save(string? path = null)
    {
        string target = path ?? FilePath ?? throw new InvalidOperationException("No file path to save to.");
        string text = BuildText();
        File.WriteAllBytes(target, TextEncodings.Encode(text, _encoding, _hasBom));
        FilePath = target;
    }

    private double ReadTempo()
    {
        int setting = _lines.FindIndex(line =>
            string.Equals(line.Trim(), "[#SETTING]", StringComparison.OrdinalIgnoreCase));
        if (setting < 0)
        {
            return 120;
        }

        for (int i = setting + 1; i < _lines.Count; i++)
        {
            string line = _lines[i].Trim();
            if (SectionHeader.IsMatch(line))
            {
                break;
            }

            int equals = line.IndexOf('=');
            if (equals <= 0)
            {
                continue;
            }

            string key = line[..equals].Trim();
            if (string.Equals(key, "Tempo", StringComparison.OrdinalIgnoreCase) &&
                double.TryParse(line[(equals + 1)..].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double tempo) &&
                tempo > 0)
            {
                return tempo;
            }
        }

        return 120;
    }

    private void ReadTracks()
    {
        var headers = new List<int>();
        for (int i = 0; i < _lines.Count; i++)
        {
            if (TrackStart.IsMatch(_lines[i].Trim()))
            {
                headers.Add(i);
            }
        }

        string[] palette = { "#4CC2FF", "#B180FF", "#FF8A65", "#66BB6A", "#FFCA28", "#EC407A" };

        if (headers.Count == 0)
        {
            ReadLooseNotes(palette);
            return;
        }

        foreach (int header in headers)
        {
            int end = _lines.Count;
            for (int i = header + 1; i < _lines.Count; i++)
            {
                if (TrackEnd.IsMatch(_lines[i].Trim()))
                {
                    end = i;
                    break;
                }

                if (TrackStart.IsMatch(_lines[i].Trim()))
                {
                    end = i;
                    break;
                }
            }

            var track = new SongTrack
            {
                Name = $"Track {_sections.Count + 1}",
                Color = palette[_sections.Count % palette.Length],
                DisplayOrder = _sections.Count
            };

            var section = new UstTrackSection
            {
                HeaderIndex = header,
                EndIndex = end,
                ContentStart = header + 1,
                ContentEnd = end,
                Track = track
            };

            ParseBlocks(section);
            _sections.Add(section);
            Song.Tracks.Add(track);
        }

        if (Song.Tracks.Count == 0)
        {
            Song.Tracks.Add(new SongTrack { Name = "Track 1" });
        }
    }

    private void ReadLooseNotes(string[] palette)
    {
        var blocks = FindBlocks(0, _lines.Count);
        if (blocks.Count == 0)
        {
            Song.Tracks.Add(new SongTrack { Name = "Track 1" });
            return;
        }

        var track = new SongTrack
        {
            Name = "Track 1",
            Color = palette[0],
            DisplayOrder = 0
        };

        var section = new UstTrackSection
        {
            HeaderIndex = -1,
            EndIndex = -1,
            ContentStart = blocks[0].Start,
            ContentEnd = blocks[^1].End,
            Track = track,
            Blocks = blocks
        };

        AddNotes(section);
        _sections.Add(section);
        Song.Tracks.Add(track);
    }

    private void ParseBlocks(UstTrackSection section)
    {
        section.Blocks = FindBlocks(section.ContentStart, section.ContentEnd);
        AddNotes(section);
    }

    private void AddNotes(UstTrackSection section)
    {
        long cursorTicks = 0;
        foreach (var block in section.Blocks)
        {
            string? lengthText = GetText(block.Lines, "Length");
            long length = UstTiming.TicksPerQuarter;
            if (lengthText is not null)
            {
                if (!long.TryParse(lengthText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out length) ||
                    length <= 0)
                {
                    throw new InvalidDataException(
                        $"The UTAU note block '{block.Lines[0].Trim()}' has an invalid Length '{lengthText}'.");
                }
            }

            string lyric = GetText(block.Lines, "Lyric") ?? "a";
            int pitch = (int)Math.Clamp(GetLong(block.Lines, "NoteNum") ?? 60, 0, 127);

            bool isRest = lyric.Trim().Equals("R", StringComparison.OrdinalIgnoreCase);
            if (!isRest)
            {
                var note = new Note
                {
                    Start = UstTiming.TicksToBlicks(cursorTicks),
                    Duration = Math.Max(1, UstTiming.TicksToBlicks(length)),
                    Pitch = pitch,
                    Lyric = lyric
                };

                section.Track.Notes.Add(note);
                _noteSources[note] = TrimBlock(block.Lines);
            }

            cursorTicks += length;
        }
    }

    private List<UstBlock> FindBlocks(int start, int end)
    {
        var blocks = new List<UstBlock>();
        int i = start;
        while (i < end)
        {
            if (!NoteBlock.IsMatch(_lines[i].Trim()))
            {
                i++;
                continue;
            }

            int blockStart = i;
            i++;
            while (i < end && !SectionHeader.IsMatch(_lines[i].Trim()))
            {
                i++;
            }

            var lines = _lines.GetRange(blockStart, i - blockStart);
            blocks.Add(new UstBlock
            {
                Start = blockStart,
                End = i,
                Lines = TrimBlock(lines)
            });
        }

        return blocks;
    }

    private string BuildText()
    {
        var replacements = new List<(int Start, int End, List<string> Lines)>();

        foreach (var section in _sections)
        {
            if (section.ContentStart < 0 || section.ContentEnd < section.ContentStart)
            {
                continue;
            }

            var content = _lines.GetRange(section.ContentStart, section.ContentEnd - section.ContentStart);
            var blocks = section.Blocks;

            List<string> prefix;
            List<string> suffix;
            if (blocks.Count == 0)
            {
                prefix = new List<string>();
                suffix = content;
            }
            else
            {
                int first = blocks[0].Start - section.ContentStart;
                int last = blocks[^1].End - section.ContentStart;
                first = Math.Clamp(first, 0, content.Count);
                last = Math.Clamp(last, first, content.Count);
                prefix = content.Take(first).ToList();
                suffix = content.Skip(last).ToList();
            }

            var generated = BuildBlocks(section.Track.Notes);
            if (generated.Count == 0 && blocks.Count == 0 && prefix.Count == 0 && suffix.Count == 0)
            {
                continue;
            }

            var replacement = new List<string>(prefix.Count + generated.Count + suffix.Count);
            replacement.AddRange(prefix);
            replacement.AddRange(generated);
            replacement.AddRange(suffix);
            replacements.Add((section.ContentStart, section.ContentEnd, replacement));
        }

        var result = new List<string>(_lines.Count);
        int cursor = 0;
        foreach (var replacement in replacements.OrderBy(r => r.Start))
        {
            if (replacement.Start < cursor)
            {
                continue;
            }

            for (; cursor < replacement.Start && cursor < _lines.Count; cursor++)
            {
                result.Add(_lines[cursor]);
            }

            result.AddRange(replacement.Lines);
            cursor = Math.Max(cursor, replacement.End);
        }

        for (; cursor < _lines.Count; cursor++)
        {
            result.Add(_lines[cursor]);
        }

        string text = string.Join(_newLine, result);
        return _trailingNewline ? text + _newLine : text;
    }

    private List<string> BuildBlocks(List<Note> notes)
    {
        var result = new List<string>();
        long cursorTicks = 0;
        int number = 0;

        foreach (var note in notes.OrderBy(n => n.Start).ThenBy(n => n.Pitch))
        {
            long startTicks = Math.Max(0, UstTiming.BlicksToTicks(note.Start));
            long lengthTicks = Math.Max(1, UstTiming.BlicksToTicks(Math.Max(1, note.Duration)));

            if (startTicks > cursorTicks)
            {
                result.AddRange(BuildBlock(null, number++, "R", 60, startTicks - cursorTicks));
                cursorTicks = startTicks;
            }

            if (startTicks < cursorTicks)
            {
                startTicks = cursorTicks;
            }

            result.AddRange(BuildBlock(
                _noteSources.GetValueOrDefault(note),
                number++,
                note.Lyric,
                note.Pitch,
                lengthTicks));

            cursorTicks = Math.Max(cursorTicks, startTicks + lengthTicks);
        }

        return result;
    }

    private static List<string> BuildBlock(List<string>? source, int number, string lyric, int pitch, long lengthTicks)
    {
        var lines = source is not null
            ? new List<string>(source)
            : CreateDefaultBlock();

        lines[0] = $"[#{number:0000}]";
        SetField(lines, "Length", lengthTicks.ToString(CultureInfo.InvariantCulture));
        SetField(lines, "Lyric", lyric);
        SetField(lines, "NoteNum", pitch.ToString(CultureInfo.InvariantCulture));
        return lines;
    }

    private static List<string> CreateDefaultBlock() => new()
    {
        "[#0000]",
        "Length=480",
        "Lyric=a",
        "NoteNum=60",
        "PreUtterance=",
        "Velocity=100",
        "Intensity=100",
        "Modulation=0",
        "Flags=",
        "PBS=",
        "PBW=",
        "PBY=",
        "VBR=",
        "Envelope="
    };

    private static List<string> TrimBlock(List<string> lines)
    {
        int end = lines.Count;
        while (end > 1 && string.IsNullOrWhiteSpace(lines[end - 1]))
        {
            end--;
        }

        return lines.Take(end).ToList();
    }

    private static void SetField(List<string> lines, string key, string value)
    {
        for (int i = 1; i < lines.Count; i++)
        {
            int equals = lines[i].IndexOf('=');
            if (equals <= 0)
            {
                continue;
            }

            if (string.Equals(lines[i][..equals].Trim(), key, StringComparison.OrdinalIgnoreCase))
            {
                lines[i] = lines[i][..equals] + "=" + value;
                return;
            }
        }

        lines.Add(key + "=" + value);
    }

    private static long? GetLong(List<string> lines, string key)
    {
        string? value = GetText(lines, key);
        return long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long result)
            ? result
            : null;
    }

    private static string? GetText(List<string> lines, string key)
    {
        for (int i = 1; i < lines.Count; i++)
        {
            int equals = lines[i].IndexOf('=');
            if (equals <= 0)
            {
                continue;
            }

            if (string.Equals(lines[i][..equals].Trim(), key, StringComparison.OrdinalIgnoreCase))
            {
                return lines[i][(equals + 1)..];
            }
        }

        return null;
    }

    private sealed class UstTrackSection
    {
        public int HeaderIndex { get; init; }
        public int EndIndex { get; init; }
        public int ContentStart { get; init; }
        public int ContentEnd { get; init; }
        public required SongTrack Track { get; init; }
        public List<UstBlock> Blocks { get; set; } = new();
    }

    private sealed class UstBlock
    {
        public int Start { get; init; }
        public int End { get; init; }
        public required List<string> Lines { get; init; }
    }
}
