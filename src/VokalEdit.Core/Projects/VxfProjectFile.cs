using System.Buffers.Binary;
using System.Text;
using VokalEdit.Core.Model;

namespace VokalEdit.Core.Projects;

/// <summary>
/// VX-β .vxf sequence. The file is a MIDI 2.0 Clip File (SMF2CLIP) stream with
/// UMP-like 12/20-byte records. The layout follows LibreSVIP's vxf reader:
/// a fixed header, one or more clip tracks, delta-clock events and clip markers.
/// Known events are rewritten; all other records are kept as raw bytes.
/// </summary>
public sealed class VxfProjectFile : IEditorProject
{
    private const uint BaseDctpq = 0x30u << 16;
    private const uint BaseDeltaTicks = 0x40u << 16;
    private const uint BaseStartPitch = 0x4090u << 16;
    private const uint BaseEndPitch = 0x4080u << 16;
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("SMF2CLIP");

    private readonly byte[] _header;
    private readonly int _resolution;
    private readonly List<VxfTrack> _tracks = new();
    private readonly Dictionary<Note, VxfNoteBinding> _bindings = new();

    private VxfProjectFile(Song song, string path, byte[] header, int resolution)
    {
        Song = song;
        FilePath = path;
        FileName = Path.GetFileName(path);
        FileExtension = Path.GetExtension(path).ToLowerInvariant();
        _header = header;
        _resolution = resolution;
    }

    public Song Song { get; }
    public string? FilePath { get; private set; }
    public string FileName { get; private set; }
    public string FileExtension { get; private set; }
    public string DeclaredVersion => "none";
    public int Resolution => _resolution;
    public bool ResolutionWasDeclared => true;
    public string Shape => "binary SMF2CLIP (MIDI 2.0 clip) track file";

    public static ProjectFormat Detect(byte[] bytes) =>
        bytes.Length >= 12 && bytes.AsSpan(0, 8).SequenceEqual(Magic)
            ? ProjectFormat.VocaloidVxf
            : ProjectFormat.Unknown;

    public static VxfProjectFile Load(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        if (!Detect(bytes).Equals(ProjectFormat.VocaloidVxf))
        {
            throw new InvalidDataException(
                "This is not a readable VX-β .vxf SMF2CLIP file. The file was not changed.");
        }

        uint rawPpq = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(8, 4));
        int resolution = checked((int)(rawPpq - BaseDctpq));
        if (resolution <= 0)
        {
            throw new InvalidDataException(
                "The VX-β ticks-per-beat value is invalid. The file was not changed.");
        }

        var header = bytes.AsSpan(0, 12).ToArray();
        int offset = 12;
        var song = new Song();
        var tempos = new List<TempoPoint>();
        var signatures = new List<TimeSignature>();
        var tracks = new List<VxfTrack>();
        var bindings = new Dictionary<Note, VxfNoteBinding>();

        while (offset < bytes.Length)
        {
            var titleParts = new List<(byte[] Raw, string Name)>();
            while (offset + 16 <= bytes.Length &&
                   bytes[offset] == 0xD0 && bytes[offset + 2] == 0x01 && bytes[offset + 3] == 0x03)
            {
                var raw = bytes.AsSpan(offset, 16).ToArray();
                string name = Encoding.ASCII.GetString(bytes, offset + 4, 12).TrimEnd('\0');
                titleParts.Add((raw, name));
                offset += 16;
            }

            if (offset + 16 > bytes.Length || !IsRecord(bytes, offset, 0xF0, 0x20))
            {
                throw new InvalidDataException(
                    $"The VX-β track at byte {offset} does not start with a clip header. The file was not changed.");
            }

            var clipStart = bytes.AsSpan(offset, 16).ToArray();
            offset += 16;

            var records = new List<VxfRecord>();
            uint tick = 0;
            while (offset + 12 <= bytes.Length && !IsRecord(bytes, offset, 0xF0, 0x21))
            {
                if (bytes[offset + 4] == 0x40 && (bytes[offset + 5] == 0x90 || bytes[offset + 5] == 0x80))
                {
                    if (offset + 12 > bytes.Length)
                    {
                        throw new InvalidDataException("The VX-β note event is cut short. The file was not changed.");
                    }

                    var raw = bytes.AsSpan(offset, 12).ToArray();
                    uint delta = BinaryPrimitives.ReadUInt32BigEndian(raw.AsSpan(0, 4));
                    tick += delta - BaseDeltaTicks;
                    records.Add(new VxfRecord
                    {
                        Raw = raw,
                        Tick = tick,
                        Type = bytes[offset + 5] == 0x90 ? VxfEventType.NoteOn : VxfEventType.NoteOff
                    });
                    offset += 12;
                }
                else if (bytes[offset + 4] == 0xD0)
                {
                    if (offset + 20 > bytes.Length)
                    {
                        throw new InvalidDataException("The VX-β event is cut short. The file was not changed.");
                    }

                    var raw = bytes.AsSpan(offset, 20).ToArray();
                    uint delta = BinaryPrimitives.ReadUInt32BigEndian(raw.AsSpan(0, 4));
                    tick += delta - BaseDeltaTicks;
                    var type = ClassifyD0(raw);
                    records.Add(new VxfRecord { Raw = raw, Tick = tick, Type = type });
                    offset += 20;
                }
                else
                {
                    throw new InvalidDataException(
                        "This VX-β event layout is not supported. The file was not changed.");
                }
            }

            if (offset + 16 > bytes.Length || !IsRecord(bytes, offset, 0xF0, 0x21))
            {
                throw new InvalidDataException(
                    "The VX-β track has no clip end. The file was not changed.");
            }

            var clipEnd = bytes.AsSpan(offset, 16).ToArray();
            offset += 16;

            ReadTiming(records, tempos, signatures, resolution);
            var songTrack = new SongTrack
            {
                Name = string.Concat(titleParts.Select(p => p.Name)) is { Length: > 0 } title
                    ? title
                    : $"Track {song.Tracks.Count + 1}",
                DisplayOrder = song.Tracks.Count
            };
            var track = new VxfTrack
            {
                ClipStart = clipStart,
                ClipEnd = clipEnd,
                Records = records,
                Song = songTrack
            };
            track.TitleRecords.AddRange(titleParts.Select(p => p.Raw));

            ReadNotes(records, track, songTrack, bindings, resolution);
            tracks.Add(track);
            song.Tracks.Add(songTrack);
        }

        song.Tempo = new TempoMap(tempos.Count == 0
            ? new[] { new TempoPoint(0, 120) }
            : tempos.OrderBy(t => t.PositionBlicks));
        if (signatures.Count == 0)
        {
            song.TimeSignatures.Add(new TimeSignature(0, 4, 4));
        }
        else
        {
            song.TimeSignatures.AddRange(signatures.OrderBy(s => s.MeasureIndex));
        }

        if (tracks.Count == 0)
        {
            throw new InvalidDataException(
                "This VX-β project has no readable track. The file was not changed.");
        }

        var result = new VxfProjectFile(song, path, header, resolution);
        result._tracks.AddRange(tracks);
        foreach (var pair in bindings)
        {
            result._bindings[pair.Key] = pair.Value;
        }

        return result;
    }

    private static void ReadTiming(
        List<VxfRecord> records,
        List<TempoPoint> tempos,
        List<TimeSignature> signatures,
        int resolution)
    {
        foreach (var record in records)
        {
            if (record.Type == VxfEventType.Tempo)
            {
                uint micros = BinaryPrimitives.ReadUInt32BigEndian(record.Raw.AsSpan(8, 4));
                if (micros == 0)
                {
                    throw new InvalidDataException("The VX-β tempo is invalid. The file was not changed.");
                }

                var tempo = new TempoPoint(TickToBlicks(record.Tick, resolution), 1705032600.0 / micros);
                if (!tempos.Any(t => Math.Abs(t.PositionBlicks - tempo.PositionBlicks) < 0.5))
                {
                    tempos.Add(tempo);
                }
            }
            else if (record.Type == VxfEventType.TimeSignature)
            {
                int numerator = record.Raw[8];
                int denominator = 1 << Math.Min((int)record.Raw[9], 30);
                if (!signatures.Any(s => s.Numerator == numerator && s.Denominator == denominator))
                {
                    signatures.Add(new TimeSignature(0, Math.Max(1, numerator), Math.Max(1, denominator)));
                }
            }
        }
    }

    private static void ReadNotes(
        List<VxfRecord> records,
        VxfTrack track,
        SongTrack songTrack,
        Dictionary<Note, VxfNoteBinding> bindings,
        int resolution)
    {
        var lyrics = new Dictionary<int, string>();
        int? previous = null;
        foreach (var record in records.Where(r => r.Type == VxfEventType.Lyrics))
        {
            byte stat = record.Raw[5];
            int kind = (stat - 16) / 64;
            int index = kind <= 1
                ? BinaryPrimitives.ReadUInt16BigEndian(record.Raw.AsSpan(8, 2))
                : -1;
            string text = Encoding.ASCII.GetString(record.Raw,
                kind <= 1 ? 10 : 8,
                kind <= 1 ? 10 : 12).TrimEnd('\0');
            if (kind == 0)
            {
                lyrics[index] = text;
                previous = null;
            }
            else if (kind == 1)
            {
                lyrics[index] = text;
                previous = index;
            }
            else if (previous is not null)
            {
                lyrics[previous.Value] = lyrics.GetValueOrDefault(previous.Value, string.Empty) + text;
                if (kind == 3)
                {
                    previous = null;
                }
            }
        }

        VxfRecord? noteOn = null;
        int noteIndex = 0;
        foreach (var record in records)
        {
            if (record.Type == VxfEventType.NoteOn)
            {
                noteOn = record;
            }
            else if (record.Type == VxfEventType.NoteOff && noteOn is not null)
            {
                int pitch = noteOn.Raw[6];
                var note = new Note
                {
                    Start = TickToBlicks(noteOn.Tick, resolution),
                    Duration = Math.Max(1, TickToBlicks(record.Tick - noteOn.Tick, resolution)),
                    Pitch = Math.Clamp(pitch, 0, 127),
                    Lyric = lyrics.GetValueOrDefault(noteIndex, "l-aa")
                };
                var binding = new VxfNoteBinding
                {
                    On = noteOn,
                    Off = record,
                    Track = track,
                    Note = note,
                    Index = noteIndex,
                    OriginalStart = note.Start,
                    OriginalDuration = note.Duration,
                    OriginalPitch = note.Pitch,
                    OriginalLyric = note.Lyric
                };
                noteOn.Binding = binding;
                record.Binding = binding;
                songTrack.Notes.Add(note);
                bindings[note] = binding;
                noteIndex++;
                noteOn = null;
            }
        }
    }

    public void Save(string? path = null)
    {
        string target = path ?? FilePath ??
            throw new InvalidOperationException("The project has no file path.");
        ApplyNotes();

        var output = new MemoryStream();
        output.Write(_header);
        foreach (var track in _tracks)
        {
            foreach (var record in track.TitleRecords)
            {
                output.Write(record);
            }

            output.Write(track.ClipStart);
            foreach (var record in track.Records)
            {
                record.Tick = record.Type switch
                {
                    VxfEventType.NoteOn => (uint)BlicksToTicks(record.Binding!.Note.Start),
                    VxfEventType.NoteOff => (uint)BlicksToTicks(record.Binding!.Note.End),
                    _ => record.Tick
                };
            }

            uint previous = 0;
            var records = track.NeedsSort
                ? track.Records
                    .Select((record, index) => (record, index))
                    .OrderBy(item => item.record.Tick)
                    .ThenBy(item => item.index)
                    .Select(item => item.record)
                : track.Records;
            foreach (var record in records)
            {
                uint delta = record.Tick - previous;
                BinaryPrimitives.WriteUInt32BigEndian(record.Raw.AsSpan(0, 4), delta + BaseDeltaTicks);
                output.Write(record.Raw);
                previous = record.Tick;
            }

            output.Write(track.ClipEnd);
        }

        File.WriteAllBytes(target, output.ToArray());
        FilePath = target;
        FileName = Path.GetFileName(target);
        FileExtension = Path.GetExtension(target).ToLowerInvariant();
    }

    private void ApplyNotes()
    {
        foreach (var track in _tracks)
        {
            var trackBindings = _bindings
                .Where(pair => ReferenceEquals(pair.Value.Track, track))
                .ToList();

            bool changed = false;
            foreach (var pair in trackBindings.Where(p => !track.Song.Notes.Contains(p.Key)))
            {
                track.Records.Remove(pair.Value.On);
                track.Records.Remove(pair.Value.Off);
                _bindings.Remove(pair.Key);
                changed = true;
            }

            var boundNotes = trackBindings.Select(p => p.Key).ToHashSet();
            var newNotes = track.Song.Notes.Where(n => !boundNotes.Contains(n)).ToList();
            if (newNotes.Count > 0)
            {
                changed = true;
            }

            foreach (var note in newNotes)
            {
                var model = trackBindings.FirstOrDefault().Value;
                if (model is null)
                {
                    throw new InvalidDataException(
                        "This VX-β track has no note event to copy for a new note. The file was not saved.");
                }

                int index = track.Song.Notes.IndexOf(note);
                var on = new VxfRecord
                {
                    Raw = (byte[])model.On.Raw.Clone(),
                    Tick = 0,
                    Type = VxfEventType.NoteOn,
                    Binding = null
                };
                var off = new VxfRecord
                {
                    Raw = (byte[])model.Off.Raw.Clone(),
                    Tick = 0,
                    Type = VxfEventType.NoteOff,
                    Binding = null
                };
                BinaryPrimitives.WriteUInt16BigEndian(on.Raw.AsSpan(10, 2), (ushort)index);
                off.Raw[8] = 0;
                off.Raw[9] = 0;
                var binding = new VxfNoteBinding
                {
                    On = on,
                    Off = off,
                    Track = track,
                    Note = note,
                    Index = index,
                    OriginalStart = long.MinValue,
                    OriginalDuration = note.Duration,
                    OriginalPitch = note.Pitch,
                    OriginalLyric = "\u0000"
                };
                on.Binding = binding;
                off.Binding = binding;
                track.Records.Add(on);
                track.Records.Add(off);
                _bindings[note] = binding;
            }

            foreach (var binding in trackBindings.Select(p => p.Value))
            {
                if (binding.Note.Start != binding.OriginalStart ||
                    binding.Note.Duration != binding.OriginalDuration ||
                    binding.Note.Pitch != binding.OriginalPitch ||
                    !string.Equals(binding.Note.Lyric, binding.OriginalLyric, StringComparison.Ordinal))
                {
                    changed = true;
                }
            }

            if (!changed)
            {
                continue;
            }

            track.NeedsSort = true;
            // Rebuild lyrics for this track. Lyric records are known and can be
            // regenerated, while all other records stay raw.
            track.Records.RemoveAll(r => r.Type == VxfEventType.Lyrics);
            int noteIndex = 0;
            foreach (var binding in track.Song.Notes
                         .Select(note => _bindings.GetValueOrDefault(note))
                         .Where(binding => binding is not null)
                         .Select(binding => binding!))
            {
                var note = binding.Note;
                if (note.Start != binding.OriginalStart ||
                    note.Duration != binding.OriginalDuration ||
                    note.Pitch != binding.OriginalPitch)
                {
                    BinaryPrimitives.WriteUInt32BigEndian(binding.On.Raw.AsSpan(0, 4), BaseDeltaTicks);
                    binding.On.Raw[6] = (byte)Math.Clamp(note.Pitch, 0, 127);
                    binding.On.Binding = binding;
                    binding.Off.Binding = binding;
                }

                BinaryPrimitives.WriteUInt16BigEndian(binding.On.Raw.AsSpan(10, 2), (ushort)noteIndex);
                binding.Lyrics = CreateLyrics(note.Lyric, noteIndex, note.Start);
                track.Records.AddRange(binding.Lyrics);
                noteIndex++;
            }

            foreach (var record in track.Records.Where(r => r.Type == VxfEventType.NoteOn ||
                                                            r.Type == VxfEventType.NoteOff))
            {
                if (record.Binding is null)
                {
                    throw new InvalidDataException(
                        "A VX-β note lost its binding. The file was not saved.");
                }
            }

        }
    }

    private List<VxfRecord> CreateLyrics(string lyric, int index, long start)
    {
        var result = new List<VxfRecord>();
        byte[] bytes = Encoding.UTF8.GetBytes(lyric);
        if (bytes.Length <= 10)
        {
            result.Add(LyricRecord(bytes, index, 0x10, true, start));
            return result;
        }

        int offset = 0;
        bool first = true;
        while (offset < bytes.Length)
        {
            int take = Math.Min(first ? 10 : 12, bytes.Length - offset);
            byte[] chunk = bytes.AsSpan(offset, take).ToArray();
            byte stat = first ? (byte)0x50 : (byte)(offset + take >= bytes.Length ? 0xD0 : 0x90);
            result.Add(LyricRecord(chunk, index, stat, first, start));
            first = false;
            offset += take;
        }

        return result;
    }

    private VxfRecord LyricRecord(byte[] text, int index, byte stat, bool hasIndex, long start)
    {
        bool shortForm = (stat - 16) / 64 <= 1;
        var raw = new byte[20];
        raw[4] = 0xD0;
        raw[5] = stat;
        raw[6] = 0x01;
        raw[7] = 0x50;
        if (shortForm && hasIndex)
        {
            BinaryPrimitives.WriteUInt16BigEndian(raw.AsSpan(8, 2), (ushort)index);
        }

        int textOffset = shortForm ? 10 : 8;
        int capacity = shortForm ? 10 : 12;
        Array.Copy(text, 0, raw, textOffset, Math.Min(text.Length, capacity));
        return new VxfRecord
        {
            Raw = raw,
            Tick = (uint)Math.Max(0, BlicksToTicks(start)),
            Type = VxfEventType.Lyrics
        };
    }

    private static VxfEventType ClassifyD0(byte[] raw)
    {
        if (raw[4] != 0xD0)
        {
            return VxfEventType.Unknown;
        }

        if (raw[6] == 0x00 && raw[7] == 0x00) return VxfEventType.Tempo;
        if (raw[6] == 0x00 && raw[7] == 0x01) return VxfEventType.TimeSignature;
        if (raw[6] == 0x01 && raw[7] == 0x50) return VxfEventType.Lyrics;
        if (raw[6] == 0x01 && raw[7] == 0x51) return VxfEventType.Metadata;
        return VxfEventType.Other;
    }

    private static bool IsRecord(byte[] bytes, int offset, byte b0, byte b1) =>
        bytes[offset] == b0 && bytes[offset + 1] == b1 &&
        bytes[offset + 2] == 0x00 && bytes[offset + 3] == 0x00;

    private static long TickToBlicks(uint ticks, int resolution) =>
        (long)Math.Round(ticks * (TempoMap.BlicksPerQuarter / resolution), MidpointRounding.AwayFromZero);

    private long BlicksToTicks(long blicks) =>
        (long)Math.Round(blicks * (_resolution / TempoMap.BlicksPerQuarter), MidpointRounding.AwayFromZero);

    private enum VxfEventType
    {
        Unknown,
        Tempo,
        TimeSignature,
        Lyrics,
        Metadata,
        Other,
        NoteOn,
        NoteOff
    }

    private sealed class VxfRecord
    {
        public required byte[] Raw { get; init; }
        public required uint Tick { get; set; }
        public required VxfEventType Type { get; init; }
        public VxfNoteBinding? Binding { get; set; }
    }

    private sealed class VxfTrack
    {
        public required byte[] ClipStart { get; init; }
        public required byte[] ClipEnd { get; init; }
        public required List<VxfRecord> Records { get; init; }
        public required SongTrack Song { get; init; }
        public bool NeedsSort { get; set; }
        public List<byte[]> TitleRecords { get; } = new();
    }

    private sealed class VxfNoteBinding
    {
        public required VxfRecord On { get; init; }
        public required VxfRecord Off { get; init; }
        public required VxfTrack Track { get; init; }
        public required Note Note { get; init; }
        public required int Index { get; init; }
        public long OriginalStart { get; init; }
        public long OriginalDuration { get; init; }
        public int OriginalPitch { get; init; }
        public string OriginalLyric { get; init; } = string.Empty;
        public List<VxfRecord>? Lyrics { get; set; }
    }
}
