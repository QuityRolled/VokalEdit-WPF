using System.Text;

namespace VokalEdit.Core.Midi;

internal enum MidiDivisionKind
{
    TicksPerQuarter,
    Smpte
}

internal sealed class MidiDivision
{
    public MidiDivisionKind Kind { get; init; }
    public int TicksPerQuarter { get; init; }
    public int SmpteFormat { get; init; }
    public int SmpteTicksPerFrame { get; init; }

    public bool IsSmpte => Kind == MidiDivisionKind.Smpte;

    public double FramesPerSecond => SmpteFormat switch
    {
        -24 => 24,
        -25 => 25,
        -29 => 29.97,
        -30 => 30,
        _ => 30
    };

    public double TicksPerSecond => FramesPerSecond * SmpteTicksPerFrame;

    public ushort Raw => Kind == MidiDivisionKind.TicksPerQuarter
        ? (ushort)TicksPerQuarter
        : (ushort)(((byte)SmpteFormat << 8) | (byte)SmpteTicksPerFrame);

    public static MidiDivision FromRaw(ushort raw)
    {
        if ((raw & 0x8000) == 0)
        {
            int ticks = raw == 0 ? 480 : raw;
            return new MidiDivision { Kind = MidiDivisionKind.TicksPerQuarter, TicksPerQuarter = ticks };
        }

        sbyte format = (sbyte)(raw >> 8);
        int ticksPerFrame = raw & 0xFF;
        if (format != -24 && format != -25 && format != -29 && format != -30)
        {
            throw new InvalidDataException($"Unsupported SMPTE MIDI time division frame rate {format}.");
        }

        if (ticksPerFrame == 0)
        {
            throw new InvalidDataException("The SMPTE MIDI time division has zero ticks per frame.");
        }

        return new MidiDivision
        {
            Kind = MidiDivisionKind.Smpte,
            SmpteFormat = format,
            SmpteTicksPerFrame = ticksPerFrame
        };
    }
}

internal sealed class MidiEvent
{
    public long Tick { get; set; }
    public int OriginalOrder { get; init; }
    public byte Status { get; init; }
    public byte MetaType { get; init; }
    public byte[] Data { get; init; } = Array.Empty<byte>();

    public bool IsMeta => Status == 0xFF;
    public bool IsSysEx => Status is 0xF0 or 0xF7;
    public bool IsChannel => Status < 0xF0;
    public int Channel => Status & 0x0F;
    public int MessageType => Status & 0xF0;

    public bool IsNoteOn => IsChannel && MessageType == 0x90 && Data.Length >= 2 && Data[1] > 0;
    public bool IsNoteOff => IsChannel &&
        ((MessageType == 0x80) || (MessageType == 0x90 && Data.Length >= 2 && Data[1] == 0));

    public int NoteNumber => Data.Length >= 1 ? Data[0] : 0;
    public int Velocity => Data.Length >= 2 ? Data[1] : 0;

    public static MidiEvent Meta(long tick, byte type, byte[] data, int order = 0) =>
        new() { Tick = tick, Status = 0xFF, MetaType = type, Data = data, OriginalOrder = order };

    public static MidiEvent ChannelEvent(long tick, byte status, byte[] data, int order = 0) =>
        new() { Tick = tick, Status = status, Data = data, OriginalOrder = order };
}

internal sealed class MidiTrack
{
    public string Name { get; set; } = string.Empty;
    public List<MidiEvent> Events { get; } = new();
    public byte[] RawData { get; set; } = Array.Empty<byte>();
    public bool Modified { get; set; }

    public long EndTick => Events.Count == 0 ? 0 : Events.Max(e => e.Tick);

    public bool HasNotes => Events.Any(e => e.IsNoteOn);
}

internal abstract class MidiChunk
{
    public required string Id { get; init; }
}

internal sealed class MidiTrackChunk : MidiChunk
{
    public required MidiTrack Track { get; init; }
}

internal sealed class MidiRawChunk : MidiChunk
{
    public required byte[] Data { get; init; }
}

/// <summary>
/// A Standard MIDI File (format 0 or 1), with all chunks and events kept so
/// that anything the editor does not touch can be written back unchanged.
/// </summary>
internal sealed class MidiFile
{
    private MidiFile()
    {
    }

    public int Format { get; init; }
    public int DeclaredTrackCount { get; init; }
    public MidiDivision Division { get; init; } = new() { Kind = MidiDivisionKind.TicksPerQuarter, TicksPerQuarter = 480 };
    public byte[] HeaderExtra { get; init; } = Array.Empty<byte>();
    public List<MidiChunk> Chunks { get; } = new();
    public List<MidiTrack> Tracks { get; } = new();

    public static bool HasMidiHeader(byte[] bytes) =>
        bytes.Length >= 14 && bytes[0] == 'M' && bytes[1] == 'T' && bytes[2] == 'h' && bytes[3] == 'd';

    public static MidiFile Parse(byte[] bytes)
    {
        if (!HasMidiHeader(bytes))
        {
            throw new InvalidDataException("This is not a Standard MIDI file.");
        }

        int position = 4;
        long headerLength = ReadUInt32(bytes, ref position);
        if (headerLength < 6 || position + headerLength > bytes.Length)
        {
            throw new InvalidDataException("The Standard MIDI file has an invalid header chunk.");
        }

        int headerEnd = position + (int)headerLength;
        int format = ReadUInt16(bytes, ref position);
        int trackCount = ReadUInt16(bytes, ref position);
        ushort divisionRaw = (ushort)ReadUInt16(bytes, ref position);
        var headerExtra = bytes[position..headerEnd];
        position = headerEnd;

        if (format != 0 && format != 1)
        {
            throw new InvalidDataException($"SMF format {format} is not supported. VokalEdit reads format 0 and format 1.");
        }

        var file = new MidiFile
        {
            Format = format,
            DeclaredTrackCount = trackCount,
            Division = MidiDivision.FromRaw(divisionRaw),
            HeaderExtra = headerExtra
        };

        while (position < bytes.Length)
        {
            if (position + 8 > bytes.Length)
            {
                throw new InvalidDataException("The Standard MIDI file ends inside a chunk header.");
            }

            string id = Encoding.ASCII.GetString(bytes, position, 4);
            position += 4;
            uint length = (uint)ReadUInt32(bytes, ref position);
            if (position + length > bytes.Length)
            {
                throw new InvalidDataException($"The MIDI chunk '{id}' runs past the end of the file.");
            }

            var data = bytes[position..(position + (int)length)];
            position += (int)length;

            if (id == "MTrk")
            {
                var track = ParseTrack(data);
                file.Tracks.Add(track);
                file.Chunks.Add(new MidiTrackChunk { Id = id, Track = track });
            }
            else
            {
                file.Chunks.Add(new MidiRawChunk { Id = id, Data = data });
            }
        }

        if (trackCount > 0 && file.Tracks.Count == 0)
        {
            throw new InvalidDataException("The Standard MIDI file declares tracks but has no track chunk.");
        }

        file.ReadTrackNames();
        return file;
    }

    public byte[] Write()
    {
        var output = new MemoryStream();
        int trackChunks = Chunks.Count(c => c is MidiTrackChunk);

        WriteAscii(output, "MThd");
        WriteUInt32(output, (uint)(6 + HeaderExtra.Length));
        WriteUInt16(output, (ushort)Format);
        WriteUInt16(output, (ushort)trackChunks);
        WriteUInt16(output, Division.Raw);
        output.Write(HeaderExtra);

        foreach (var chunk in Chunks)
        {
            WriteAscii(output, chunk.Id);
            byte[] data = chunk switch
            {
                MidiTrackChunk track => track.Track.Modified ? BuildTrack(track.Track) : track.Track.RawData,
                MidiRawChunk raw => raw.Data,
                _ => Array.Empty<byte>()
            };

            WriteUInt32(output, (uint)data.Length);
            output.Write(data);
        }

        return output.ToArray();
    }

    private static MidiTrack ParseTrack(byte[] data)
    {
        var track = new MidiTrack { RawData = data };
        int position = 0;
        long tick = 0;
        byte runningStatus = 0;
        int order = 0;

        while (position < data.Length)
        {
            long delta = ReadVarLen(data, ref position);
            tick += delta;
            if (position >= data.Length)
            {
                throw new InvalidDataException("The MIDI track ends before an event status byte.");
            }

            byte value = data[position];
            byte status;
            if (value < 0x80)
            {
                if (runningStatus == 0)
                {
                    throw new InvalidDataException("A MIDI event uses running status before any status byte.");
                }

                status = runningStatus;
            }
            else
            {
                status = value;
                position++;
                if (status < 0xF0)
                {
                    runningStatus = status;
                }
                else
                {
                    runningStatus = 0;
                }
            }

            if (status == 0xFF)
            {
                if (position >= data.Length)
                {
                    throw new InvalidDataException("The MIDI meta event has no type byte.");
                }

                byte type = data[position++];
                int length = checked((int)ReadVarLen(data, ref position));
                if (position + length > data.Length)
                {
                    throw new InvalidDataException("The MIDI meta event runs past the end of its track.");
                }

                var payload = data[position..(position + length)];
                position += length;
                track.Events.Add(MidiEvent.Meta(tick, type, payload, order++));
                continue;
            }

            if (status is 0xF0 or 0xF7)
            {
                int length = checked((int)ReadVarLen(data, ref position));
                if (position + length > data.Length)
                {
                    throw new InvalidDataException("The MIDI system exclusive event runs past the end of its track.");
                }

                var payload = data[position..(position + length)];
                position += length;
                track.Events.Add(new MidiEvent
                {
                    Tick = tick,
                    OriginalOrder = order++,
                    Status = status,
                    Data = payload
                });
                continue;
            }

            int dataLength = (status & 0xF0) is 0xC0 or 0xD0 ? 1 : 2;
            if (position + dataLength > data.Length)
            {
                throw new InvalidDataException("A MIDI channel event is incomplete.");
            }

            var channelData = data[position..(position + dataLength)];
            position += dataLength;
            track.Events.Add(new MidiEvent
            {
                Tick = tick,
                OriginalOrder = order++,
                Status = status,
                Data = channelData
            });
        }

        return track;
    }

    private static byte[] BuildTrack(MidiTrack track)
    {
        var events = track.Events
            .Select((e, index) => (Event: e, Index: index))
            .OrderBy(item => item.Event.Tick)
            .ThenBy(item => EventPriority(item.Event))
            .ThenBy(item => item.Index)
            .Select(item => item.Event)
            .ToList();

        // Keep exactly one End Of Track event, at the end.
        events.RemoveAll(e => e.IsMeta && e.MetaType == 0x2F);
        long endTick = events.Count == 0 ? 0 : events.Max(e => e.Tick);
        events.Add(MidiEvent.Meta(endTick, 0x2F, Array.Empty<byte>(), int.MaxValue));

        using var output = new MemoryStream();
        long previousTick = 0;
        foreach (var midiEvent in events)
        {
            WriteVarLen(output, Math.Max(0, midiEvent.Tick - previousTick));
            previousTick = midiEvent.Tick;

            if (midiEvent.IsMeta)
            {
                output.WriteByte(0xFF);
                output.WriteByte(midiEvent.MetaType);
                WriteVarLen(output, midiEvent.Data.Length);
                output.Write(midiEvent.Data);
            }
            else if (midiEvent.IsSysEx)
            {
                output.WriteByte(midiEvent.Status);
                WriteVarLen(output, midiEvent.Data.Length);
                output.Write(midiEvent.Data);
            }
            else
            {
                output.WriteByte(midiEvent.Status);
                output.Write(midiEvent.Data);
            }
        }

        return output.ToArray();
    }

    private static int EventPriority(MidiEvent midiEvent)
    {
        if (midiEvent.IsMeta && midiEvent.MetaType == 0x2F)
        {
            return 3;
        }

        if (midiEvent.IsNoteOff)
        {
            return 0;
        }

        if (midiEvent.IsNoteOn)
        {
            return 2;
        }

        return 1;
    }

    private void ReadTrackNames()
    {
        foreach (var track in Tracks)
        {
            var name = track.Events.FirstOrDefault(e => e.IsMeta && e.MetaType == 0x03 && e.Data.Length > 0);
            if (name is not null)
            {
                track.Name = MidiText.Decode(name.Data);
            }
        }
    }

    private static long ReadVarLen(byte[] data, ref int position)
    {
        long value = 0;
        for (int i = 0; i < 4; i++)
        {
            if (position >= data.Length)
            {
                throw new InvalidDataException("The MIDI variable-length value is incomplete.");
            }

            byte b = data[position++];
            value = (value << 7) | (long)(b & 0x7F);
            if ((b & 0x80) == 0)
            {
                return value;
            }
        }

        throw new InvalidDataException("The MIDI variable-length value is longer than four bytes.");
    }

    private static void WriteVarLen(Stream output, long value)
    {
        uint buffer = (uint)(value & 0x0FFFFFFF);
        uint temp = buffer >> 7;
        Span<byte> bytes = stackalloc byte[4];
        int count = 0;
        bytes[count++] = (byte)(buffer & 0x7F);
        while (temp > 0)
        {
            bytes[count++] = (byte)((temp & 0x7F) | 0x80);
            temp >>= 7;
        }

        for (int i = count - 1; i >= 0; i--)
        {
            output.WriteByte(bytes[i]);
        }
    }

    private static int ReadUInt16(byte[] bytes, ref int position)
    {
        if (position + 2 > bytes.Length)
        {
            throw new InvalidDataException("The MIDI file is truncated.");
        }

        int value = (bytes[position] << 8) | bytes[position + 1];
        position += 2;
        return value;
    }

    private static long ReadUInt32(byte[] bytes, ref int position)
    {
        if (position + 4 > bytes.Length)
        {
            throw new InvalidDataException("The MIDI file is truncated.");
        }

        long value = ((long)bytes[position] << 24) |
                     ((long)bytes[position + 1] << 16) |
                     ((long)bytes[position + 2] << 8) |
                     bytes[position + 3];
        position += 4;
        return value;
    }

    private static void WriteAscii(Stream output, string text) => output.Write(Encoding.ASCII.GetBytes(text));

    private static void WriteUInt16(Stream output, ushort value)
    {
        output.WriteByte((byte)(value >> 8));
        output.WriteByte((byte)value);
    }

    private static void WriteUInt32(Stream output, uint value)
    {
        output.WriteByte((byte)(value >> 24));
        output.WriteByte((byte)(value >> 16));
        output.WriteByte((byte)(value >> 8));
        output.WriteByte((byte)value);
    }
}

internal static class MidiText
{
    private static readonly Encoding Utf8Strict = new UTF8Encoding(false, true);

    static MidiText()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static string Decode(byte[] bytes)
    {
        if (bytes.Length == 0)
        {
            return string.Empty;
        }

        try
        {
            return Utf8Strict.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.GetEncoding(932).GetString(bytes);
        }
    }

    public static Encoding ChooseEncoding(IEnumerable<byte[]> texts)
    {
        bool any = false;
        foreach (var text in texts)
        {
            if (text.Length == 0)
            {
                continue;
            }

            any = true;
            try
            {
                Utf8Strict.GetString(text);
            }
            catch (DecoderFallbackException)
            {
                return Encoding.GetEncoding(932);
            }
        }

        return any ? new UTF8Encoding(false) : Encoding.GetEncoding(932);
    }
}

/// <summary>Converts SMF ticks to editor blicks for both PPQ and SMPTE divisions.</summary>
internal sealed class MidiTimeMap
{
    private readonly MidiDivision _division;
    private readonly List<Segment> _segments;

    public MidiTimeMap(MidiDivision division, IEnumerable<(long Tick, double Bpm)> tempos)
    {
        _division = division;
        _segments = new List<Segment>();

        var list = tempos.Where(t => t.Bpm > 0).OrderBy(t => t.Tick).ToList();

        if (!division.IsSmpte)
        {
            if (list.Count == 0)
            {
                list.Add((0, 120));
            }
            else if (list[0].Tick > 0)
            {
                list.Insert(0, (0, list[0].Bpm));
            }

            foreach (var (tick, bpm) in list)
            {
                _segments.Add(new Segment(tick,
                    tick * (VokalEdit.Core.Model.TempoMap.BlicksPerQuarter / division.TicksPerQuarter), bpm));
            }

            return;
        }
        if (list.Count == 0)
        {
            list.Add((0, 120));
        }
        else if (list[0].Tick > 0)
        {
            list.Insert(0, (0, list[0].Bpm));
        }

        double blick = 0;
        long previousTick = 0;
        for (int i = 0; i < list.Count; i++)
        {
            var (tick, bpm) = list[i];
            if (i > 0)
            {
                long previousTickValue = list[i - 1].Tick;
                double previousBpm = list[i - 1].Bpm;
                blick += (tick - previousTickValue) / division.TicksPerSecond *
                         (previousBpm * VokalEdit.Core.Model.TempoMap.BlicksPerQuarter / 60.0);
            }

            _segments.Add(new Segment(tick, blick, bpm));
            previousTick = tick;
        }
    }

    public IReadOnlyList<(long Tick, double Bpm, long Blicks)> Segments =>
        _segments.Select(s => (s.Tick, s.Bpm, (long)Math.Round(s.Blick))).ToList();

    public long TickToBlicks(long tick)
    {
        if (!_division.IsSmpte)
        {
            return (long)Math.Round(tick * (VokalEdit.Core.Model.TempoMap.BlicksPerQuarter / _division.TicksPerQuarter),
                MidpointRounding.AwayFromZero);
        }

        var segment = _segments.LastOrDefault(s => s.Tick <= tick) ?? _segments[0];
        double blicks = segment.Blick +
                        (tick - segment.Tick) / _division.TicksPerSecond *
                        (segment.Bpm * VokalEdit.Core.Model.TempoMap.BlicksPerQuarter / 60.0);
        return (long)Math.Round(blicks, MidpointRounding.AwayFromZero);
    }

    public long BlicksToTick(long blicks)
    {
        if (!_division.IsSmpte)
        {
            return (long)Math.Round(blicks * (_division.TicksPerQuarter / VokalEdit.Core.Model.TempoMap.BlicksPerQuarter),
                MidpointRounding.AwayFromZero);
        }

        var segment = _segments.LastOrDefault(s => s.Blick <= blicks) ?? _segments[0];
        double ticks = segment.Tick +
                       (blicks - segment.Blick) /
                       (segment.Bpm * VokalEdit.Core.Model.TempoMap.BlicksPerQuarter / 60.0) *
                       _division.TicksPerSecond;
        return (long)Math.Round(ticks, MidpointRounding.AwayFromZero);
    }

    private sealed class Segment
    {
        public Segment(long tick, double blick, double bpm)
        {
            Tick = tick;
            Blick = blick;
            Bpm = bpm;
        }

        public long Tick { get; }
        public double Blick { get; }
        public double Bpm { get; }
    }
}
