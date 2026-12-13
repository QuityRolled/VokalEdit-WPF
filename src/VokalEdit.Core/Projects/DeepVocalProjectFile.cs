using System.Buffers.Binary;
using System.Text;
using VokalEdit.Core.Model;

namespace VokalEdit.Core.Projects;

/// <summary>
/// DeepVocal .dv project. Real files have a 48-byte SHARPKEY header, then plain
/// tempo and time-signature tables and a track tree. The parser follows dvfile
/// and UtaFormatix: note fields are read, every unknown block and fixed track
/// header is kept, and a save rewrites only note fields. Unreadable layouts and
/// unknown track types stop with an error and are never written.
/// </summary>
public sealed class DeepVocalProjectFile : IEditorProject
{
    public const int TicksPerQuarter = 480;
    private const int HeaderLength = 48;
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("SHARPKEY");

    private readonly byte[] _header;
    private readonly byte[] _timing;
    private readonly List<DvTrack> _tracks = new();
    private readonly Dictionary<Note, DvNoteBinding> _bindings = new();

    private DeepVocalProjectFile(
        Song song,
        string path,
        byte[] header,
        byte[] timing,
        List<DvTrack> tracks,
        Dictionary<Note, DvNoteBinding> bindings)
    {
        Song = song;
        FilePath = path;
        FileName = Path.GetFileName(path);
        FileExtension = Path.GetExtension(path).ToLowerInvariant();
        DeclaredVersion = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(8, 4)).ToString();
        _header = header;
        _timing = timing;
        _tracks.AddRange(tracks);
        foreach (var pair in bindings)
        {
            _bindings[pair.Key] = pair.Value;
        }
    }

    public Song Song { get; }
    public string? FilePath { get; private set; }
    public string FileName { get; private set; }
    public string FileExtension { get; private set; }
    public string DeclaredVersion { get; }
    public int Resolution => TicksPerQuarter;
    public bool ResolutionWasDeclared => false;
    public string Shape => "binary SHARPKEY project with a block tree";

    public static bool LooksLikeDv(byte[] bytes) =>
        bytes.Length >= HeaderLength && bytes.AsSpan(0, 8).SequenceEqual(Magic);

    public static ProjectFormat Detect(byte[] bytes) =>
        LooksLikeDv(bytes) ? ProjectFormat.DeepVocalDv : ProjectFormat.Unknown;

    public static DeepVocalProjectFile Load(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        if (!LooksLikeDv(bytes))
        {
            throw new InvalidDataException(
                "This is not a readable DeepVocal .dv binary project. The file was not changed.");
        }

        byte[] header = bytes.AsSpan(0, HeaderLength).ToArray();
        var reader = new DvReader(bytes, HeaderLength);

        int tempoCount = reader.ReadInt();
        if (tempoCount < 0)
        {
            throw new InvalidDataException("The DeepVocal tempo count is invalid. The file was not changed.");
        }

        var song = new Song();
        var tempos = new List<TempoPoint>();
        for (int i = 0; i < tempoCount; i++)
        {
            int tick = reader.ReadInt();
            double bpm = reader.ReadInt() / 100.0;
            if (bpm <= 0)
            {
                throw new InvalidDataException("The DeepVocal tempo is invalid. The file was not changed.");
            }

            tempos.Add(new TempoPoint(TicksToBlicks(tick), bpm));
        }

        reader.Skip(4);
        int beatCount = reader.ReadInt();
        if (beatCount < 0)
        {
            throw new InvalidDataException("The DeepVocal time signature count is invalid. The file was not changed.");
        }

        var beats = new List<(int Measure, int Numerator, int Denominator)>();
        for (int i = 0; i < beatCount; i++)
        {
            beats.Add((reader.ReadInt(), reader.ReadInt(), reader.ReadInt()));
        }

        song.Tempo = new TempoMap(tempos.Count == 0
            ? new[] { new TempoPoint(0, 120) }
            : tempos);

        if (beats.Count == 0)
        {
            song.TimeSignatures.Add(new TimeSignature(0, 4, 4));
        }
        else
        {
            int firstMeasure = beats[0].Measure;
            song.TimeSignatures.AddRange(beats.Select(beat =>
                new TimeSignature(
                    Math.Max(0, beat.Measure - firstMeasure),
                    Math.Max(1, beat.Numerator),
                    Math.Max(1, beat.Denominator))));
        }

        int timingEnd = reader.Position;
        byte[] timing = bytes.AsSpan(HeaderLength, timingEnd - HeaderLength).ToArray();

        int trackCount = reader.ReadInt();
        if (trackCount < 0)
        {
            throw new InvalidDataException("The DeepVocal track count is invalid. The file was not changed.");
        }

        var tracks = new List<DvTrack>();
        var bindings = new Dictionary<Note, DvNoteBinding>();
        for (int i = 0; i < trackCount; i++)
        {
            int trackStart = reader.Position;
            int type = reader.ReadInt();
            if (type != 0 && type != 1)
            {
                throw new InvalidDataException(
                    "This DeepVocal track type is not supported. The file was not changed.");
            }

            string name = reader.ReadString();
            byte[] common = reader.ReadBytes(14);
            int segmentCount = reader.ReadInt();
            if (segmentCount < 0)
            {
                throw new InvalidDataException(
                    "This DeepVocal track has an invalid segment count. The file was not changed.");
            }

            if (type == 1)
            {
                for (int s = 0; s < segmentCount; s++)
                {
                    reader.ReadInt();
                    reader.ReadInt();
                    reader.ReadString();
                    reader.ReadString();
                }

                tracks.Add(new DvTrack
                {
                    Type = 1,
                    Name = name,
                    Common = common,
                    RawAudio = bytes.AsSpan(trackStart, reader.Position - trackStart).ToArray()
                });
                continue;
            }

            var songTrack = new SongTrack
            {
                Name = string.IsNullOrWhiteSpace(name) ? $"Track {song.Tracks.Count + 1}" : name,
                DisplayOrder = song.Tracks.Count
            };
            var segments = new List<DvSegment>();
            for (int s = 0; s < segmentCount; s++)
            {
                int segmentStart = reader.ReadInt();
                int segmentLength = reader.ReadInt();
                string segmentName = reader.ReadString();
                string singer = reader.ReadString();
                byte[] noteBlock = reader.ReadBlock();
                var noteReader = new DvReader(noteBlock);
                int noteCount = noteReader.ReadInt();
                if (noteCount < 0)
                {
                    throw new InvalidDataException(
                        "This DeepVocal segment has an invalid note count. The file was not changed.");
                }

                var segment = new DvSegment
                {
                    Start = segmentStart,
                    Length = segmentLength,
                    Name = segmentName,
                    Singer = singer
                };
                for (int n = 0; n < noteCount; n++)
                {
                    var binding = ReadNote(noteReader, segmentStart, songTrack);
                    segment.Notes.Add(binding);
                    binding.Segment = segment;
                    bindings[binding.Note] = binding;
                }

                if (noteReader.Remaining != 0)
                {
                    throw new InvalidDataException(
                        "The DeepVocal note layout has unread bytes. The file was not changed.");
                }

                for (int p = 0; p < 7; p++)
                {
                    segment.Parameters.Add(reader.ReadBlock());
                }

                segments.Add(segment);
                songTrack.Notes.AddRange(segment.Notes.Select(n => n.Note));
            }

            if (songTrack.Singer is null)
            {
                songTrack.Singer = segments.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s.Singer))?.Singer;
            }

            tracks.Add(new DvTrack
            {
                Type = 0,
                Name = name,
                Common = common,
                Segments = segments,
                Song = songTrack
            });
            song.Tracks.Add(songTrack);
        }

        if (reader.Remaining != 0)
        {
            throw new InvalidDataException(
                "The DeepVocal track layout has unread bytes. The file was not changed.");
        }

        if (song.Tracks.Count == 0 || song.AllNotes.Any() == false)
        {
            throw new InvalidDataException(
                "This DeepVocal project has no readable vocal track. The file was not changed.");
        }

        return new DeepVocalProjectFile(song, path, header, timing, tracks, bindings);
    }

    public void Save(string? path = null)
    {
        string target = path ?? FilePath ??
            throw new InvalidOperationException("The project has no file path.");
        ApplyNotes();

        var output = new MemoryStream();
        output.Write(_header);
        output.Write(_timing);
        output.Write(Int32Bytes(_tracks.Count));
        foreach (var track in _tracks)
        {
            if (track.Type == 1)
            {
                output.Write(track.RawAudio!);
            }
            else
            {
                BuildTrack(output, track);
            }
        }

        byte[] result = output.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(12, 4), result.Length - 16);
        File.WriteAllBytes(target, result);
        FilePath = target;
        FileName = Path.GetFileName(target);
        FileExtension = Path.GetExtension(target).ToLowerInvariant();
    }

    private static DvNoteBinding ReadNote(DvReader reader, int segmentStart, SongTrack track)
    {
        int start = reader.ReadInt();
        int length = reader.ReadInt();
        int key = reader.ReadInt();
        int vibratoLength = reader.ReadInt();
        string pinyin = reader.ReadString();
        string hanzi = reader.ReadString();
        byte unknownByte = reader.ReadByte();
        byte[] vibratoData = reader.ReadBlock();
        byte[] unknownData = reader.ReadBlock();
        byte[] phonemes = reader.ReadBytes(18);
        int bendDepth = reader.ReadInt();
        int bendLength = reader.ReadInt();
        int portamentoTail = reader.ReadInt();
        int portamentoHead = reader.ReadInt();
        int timbre = reader.ReadInt();
        string crossLyric = reader.ReadString();
        int crossTimbre = reader.ReadInt();

        string lyric = string.IsNullOrWhiteSpace(hanzi) ? pinyin : hanzi;
        var note = new Note
        {
            Start = TicksToBlicks(segmentStart + start),
            Duration = Math.Max(1, TicksToBlicks(length)),
            Pitch = Math.Clamp(115 - key, 0, 127),
            Lyric = lyric
        };

        return new DvNoteBinding
        {
            Note = note,
            Track = track,
            OriginalLyric = lyric,
            OriginalStart = note.Start,
            OriginalDuration = note.Duration,
            OriginalPitch = note.Pitch,
            Start = start,
            Length = length,
            Key = key,
            VibratoLength = vibratoLength,
            UnknownByte = unknownByte,
            Pinyin = pinyin,
            Hanzi = hanzi,
            VibratoData = vibratoData,
            UnknownData = unknownData,
            Phonemes = phonemes,
            BendDepth = bendDepth,
            BendLength = bendLength,
            PortamentoTail = portamentoTail,
            PortamentoHead = portamentoHead,
            Timbre = timbre,
            CrossLyric = crossLyric,
            CrossTimbre = crossTimbre
        };
    }

    private void ApplyNotes()
    {
        foreach (var track in _tracks.Where(t => t.Type == 0))
        {
            var managed = _bindings
                .Where(pair => ReferenceEquals(pair.Value.Track, track.Song))
                .ToDictionary(pair => pair.Value, pair => pair.Key);

            foreach (var segment in track.Segments)
            {
                for (int i = segment.Notes.Count - 1; i >= 0; i--)
                {
                    var binding = segment.Notes[i];
                    if (managed.TryGetValue(binding, out var note) && !track.Song!.Notes.Contains(note))
                    {
                        segment.Notes.RemoveAt(i);
                        _bindings.Remove(note);
                    }
                }
            }

            foreach (var note in track.Song!.Notes)
            {
                if (!_bindings.TryGetValue(note, out var binding))
                {
                    var model = track.Segments.SelectMany(s => s.Notes).FirstOrDefault();
                    if (model is null)
                    {
                        throw new InvalidDataException(
                            "This DeepVocal track has no segment to hold a new note. The file was not saved.");
                    }

                    binding = model.CloneFor(note);
                    var segment = track.Segments.FirstOrDefault(s =>
                        TicksToBlicks(s.Start) <= note.Start &&
                        note.Start < TicksToBlicks(s.Start + s.Length)) ?? track.Segments[0];
                    binding.Segment = segment;
                    segment.Notes.Add(binding);
                    _bindings[note] = binding;
                }

                bool moved = note.Start != binding.OriginalStart ||
                             note.Duration != binding.OriginalDuration ||
                             note.Pitch != binding.OriginalPitch ||
                             binding.OriginalStart == long.MinValue;
                if (moved)
                {
                    var targetSegment = binding.Segment ?? track.Segments[0];
                    int absolute = (int)BlicksToTicks(note.Start);
                    binding.Start = absolute - targetSegment.Start;
                    binding.Length = (int)Math.Max(1, BlicksToTicks(note.Duration));
                    binding.Key = 115 - Math.Clamp(note.Pitch, 0, 127);
                }

                if (!string.Equals(note.Lyric, binding.OriginalLyric, StringComparison.Ordinal))
                {
                    binding.Pinyin = note.Lyric;
                    binding.Hanzi = note.Lyric;
                }
            }
        }
    }

    private static void BuildTrack(Stream output, DvTrack track)
    {
        output.Write(Int32Bytes(0));
        WriteString(output, track.Name);
        output.Write(track.Common);
        output.Write(Int32Bytes(track.Segments.Count));
        foreach (var segment in track.Segments)
        {
            BuildSegment(output, segment);
        }
    }

    private static void BuildSegment(Stream output, DvSegment segment)
    {
        output.Write(Int32Bytes(segment.Start));
        output.Write(Int32Bytes(segment.Length));
        WriteString(output, segment.Name);
        WriteString(output, segment.Singer);

        var notes = new MemoryStream();
        notes.Write(Int32Bytes(segment.Notes.Count));
        foreach (var note in segment.Notes)
        {
            BuildNote(notes, note);
        }

        output.Write(Int32Bytes((int)notes.Length));
        notes.Position = 0;
        notes.CopyTo(output);

        foreach (byte[] parameter in segment.Parameters)
        {
            output.Write(Int32Bytes(parameter.Length));
            output.Write(parameter);
        }
    }

    private static void BuildNote(Stream output, DvNoteBinding binding)
    {
        output.Write(Int32Bytes(binding.Start));
        output.Write(Int32Bytes(binding.Length));
        output.Write(Int32Bytes(binding.Key));
        output.Write(Int32Bytes(binding.VibratoLength));
        WriteString(output, binding.Pinyin);
        WriteString(output, binding.Hanzi);
        output.WriteByte(binding.UnknownByte);
        output.Write(Int32Bytes(binding.VibratoData.Length));
        output.Write(binding.VibratoData);
        output.Write(Int32Bytes(binding.UnknownData.Length));
        output.Write(binding.UnknownData);
        output.Write(binding.Phonemes);
        output.Write(Int32Bytes(binding.BendDepth));
        output.Write(Int32Bytes(binding.BendLength));
        output.Write(Int32Bytes(binding.PortamentoTail));
        output.Write(Int32Bytes(binding.PortamentoHead));
        output.Write(Int32Bytes(binding.Timbre));
        WriteString(output, binding.CrossLyric);
        output.Write(Int32Bytes(binding.CrossTimbre));
    }

    private static byte[] Int32Bytes(int value)
    {
        var result = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(result, value);
        return result;
    }

    private static void WriteString(Stream output, string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        output.Write(Int32Bytes(bytes.Length));
        output.Write(bytes);
    }

    private static long TicksToBlicks(long ticks) =>
        (long)Math.Round(ticks * (TempoMap.BlicksPerQuarter / TicksPerQuarter), MidpointRounding.AwayFromZero);

    private static long BlicksToTicks(long blicks) =>
        (long)Math.Round(blicks * (TicksPerQuarter / TempoMap.BlicksPerQuarter), MidpointRounding.AwayFromZero);

    private sealed class DvTrack
    {
        public required int Type { get; init; }
        public required string Name { get; init; }
        public required byte[] Common { get; init; }
        public List<DvSegment> Segments { get; init; } = new();
        public SongTrack? Song { get; init; }
        public byte[]? RawAudio { get; init; }
    }

    private sealed class DvSegment
    {
        public int Start { get; init; }
        public int Length { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Singer { get; init; } = string.Empty;
        public List<DvNoteBinding> Notes { get; } = new();
        public List<byte[]> Parameters { get; } = new();
    }

    private sealed class DvNoteBinding
    {
        public required Note Note { get; init; }
        public required SongTrack Track { get; init; }
        public string OriginalLyric { get; init; } = string.Empty;
        public long OriginalStart { get; init; } = long.MinValue;
        public long OriginalDuration { get; init; }
        public int OriginalPitch { get; init; }
        public int Start { get; set; }
        public int Length { get; set; }
        public int Key { get; set; }
        public int VibratoLength { get; set; }
        public byte UnknownByte { get; set; }
        public string Pinyin { get; set; } = string.Empty;
        public string Hanzi { get; set; } = string.Empty;
        public byte[] VibratoData { get; set; } = Array.Empty<byte>();
        public byte[] UnknownData { get; set; } = Array.Empty<byte>();
        public byte[] Phonemes { get; set; } = Array.Empty<byte>();
        public int BendDepth { get; set; }
        public int BendLength { get; set; }
        public int PortamentoTail { get; set; }
        public int PortamentoHead { get; set; }
        public int Timbre { get; set; }
        public string CrossLyric { get; set; } = string.Empty;
        public int CrossTimbre { get; set; }
        public DvSegment? Segment { get; set; }

        public DvNoteBinding CloneFor(Note note)
        {
            return new DvNoteBinding
            {
                Note = note,
                Track = Track,
                OriginalLyric = string.Empty,
                OriginalStart = long.MinValue,
                OriginalDuration = OriginalDuration,
                OriginalPitch = OriginalPitch,
                Start = Start,
                Length = Length,
                Key = Key,
                VibratoLength = VibratoLength,
                UnknownByte = UnknownByte,
                Pinyin = Pinyin,
                Hanzi = Hanzi,
                VibratoData = VibratoData,
                UnknownData = UnknownData,
                Phonemes = Phonemes,
                BendDepth = BendDepth,
                BendLength = BendLength,
                PortamentoTail = PortamentoTail,
                PortamentoHead = PortamentoHead,
                Timbre = Timbre,
                CrossLyric = CrossLyric,
                CrossTimbre = CrossTimbre
            };
        }
    }

    private sealed class DvReader
    {
        private readonly byte[] _data;
        private readonly int _end;
        private int _position;

        public DvReader(byte[] data, int start = 0)
        {
            _data = data;
            _position = start;
            _end = data.Length;
        }

        public int Position => _position;
        public int Remaining => _end - _position;

        public byte ReadByte()
        {
            Ensure(1);
            return _data[_position++];
        }

        public int ReadInt()
        {
            Ensure(4);
            int value = BinaryPrimitives.ReadInt32LittleEndian(_data.AsSpan(_position, 4));
            _position += 4;
            return value;
        }

        public void Skip(int count)
        {
            Ensure(count);
            _position += count;
        }

        public byte[] ReadBytes(int count)
        {
            Ensure(count);
            byte[] result = _data.AsSpan(_position, count).ToArray();
            _position += count;
            return result;
        }

        public string ReadString() => Encoding.UTF8.GetString(ReadBlock());

        public byte[] ReadBlock()
        {
            int length = ReadInt();
            if (length < 0)
            {
                throw new InvalidDataException(
                    "The DeepVocal block length is invalid. The file was not changed.");
            }

            return ReadBytes(length);
        }

        private void Ensure(int count)
        {
            if (count < 0 || _end - _position < count)
            {
                throw new InvalidDataException(
                    "The DeepVocal file ends inside a block. The file was not changed.");
            }
        }
    }
}
