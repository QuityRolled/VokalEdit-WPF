using System.Text;
using VokalEdit.Core.Midi;
using VokalEdit.Core.Model;

namespace VokalEdit.Core.Projects;

/// <summary>
/// A Standard MIDI file. Notes, tempo and time signatures are mapped onto the
/// normal Song model. All other events, chunks and track data are kept and
/// written back. VOCALOID 1/2 binary .vsq files are SMF files whose notes and
/// parameters live in INI text meta events; those are edited in place too.
/// </summary>
public sealed class MidiProjectFile : IEditorProject
{
    private readonly MidiFile _file;
    private readonly MidiTimeMap _timeMap;
    private readonly Encoding _textEncoding;
    private readonly List<MidiTrackMap> _trackMaps = new();
    private readonly Dictionary<Note, MidiNoteBinding> _noteBindings = new();
    private readonly List<VsqTrackSession> _vsqTracks = new();

    private MidiProjectFile(byte[] bytes)
    {
        try
        {
            _file = MidiFile.Parse(bytes);
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            throw new InvalidDataException("The Standard MIDI file is malformed: " + ex.Message, ex);
        }

        var tempoEvents = _file.Tracks
            .SelectMany(t => t.Events)
            .Where(e => e.IsMeta && e.MetaType == 0x51 && e.Data.Length >= 3)
            .Select(e => (Tick: e.Tick, Bpm: 60_000_000.0 / Math.Max(1, (e.Data[0] << 16) | (e.Data[1] << 8) | e.Data[2])))
            .OrderBy(t => t.Tick)
            .ToList();

        _timeMap = new MidiTimeMap(_file.Division, tempoEvents);
        _textEncoding = MidiText.ChooseEncoding(
            _file.Tracks.SelectMany(t => t.Events)
                .Where(e => e.IsMeta && e.MetaType is 0x01 or 0x03 or 0x05)
                .Select(e => e.Data));

        Song = new Song();
        Song.Tempo = new TempoMap(_timeMap.Segments.Select(s => new TempoPoint(s.Blicks, s.Bpm)));
        ReadTimeSignatures();

        var vsqData = VsqFormat.Read(_file);
        IsVsqBinary = vsqData.Count > 0 || VsqFormat.HasVsqChunk(_file);
        if (vsqData.Count > 0)
        {
            ReadVsqTracks(vsqData);
        }
        else
        {
            ReadMidiTracks();
        }

        if (Song.Tracks.Count == 0)
        {
            Song.Tracks.Add(new SongTrack { Name = "Track 1" });
        }
    }

    public Song Song { get; }

    public string? FilePath { get; private set; }

    public string FileName => string.IsNullOrEmpty(FilePath)
        ? "Untitled" + FileExtension
        : Path.GetFileName(FilePath);

    public string FileExtension => IsVsqBinary ? ".vsq" : ".mid";

    public bool IsVsqBinary { get; }

    public int SmfFormat => _file.Format;

    public string DivisionDescription => _file.Division.IsSmpte
        ? $"{_file.Division.FramesPerSecond:0.##} fps, {_file.Division.SmpteTicksPerFrame} ticks/frame"
        : $"{_file.Division.TicksPerQuarter} ticks/quarter";

    public static MidiProjectFile Load(string path)
    {
        var project = new MidiProjectFile(File.ReadAllBytes(path)) { FilePath = path };
        return project;
    }

    public void Save(string? path = null)
    {
        string target = path ?? FilePath ?? throw new InvalidOperationException("No file path to save to.");
        if (_vsqTracks.Count > 0)
        {
            ApplyVsq();
        }
        else
        {
            ApplyMidi();
        }

        File.WriteAllBytes(target, _file.Write());
        FilePath = target;
    }

    public long TicksToBlicks(long ticks) => _timeMap.TickToBlicks(ticks);

    public long BlicksToTicks(long blicks) => _timeMap.BlicksToTick(blicks);

    private void ReadTimeSignatures()
    {
        var signatures = new List<(long Tick, int Numerator, int Denominator)>();
        foreach (var midiEvent in _file.Tracks.SelectMany(t => t.Events)
                     .Where(e => e.IsMeta && e.MetaType == 0x58 && e.Data.Length >= 2))
        {
            int numerator = Math.Max(1, (int)midiEvent.Data[0]);
            int denominator = Math.Max(1, 1 << Math.Min(6, (int)midiEvent.Data[1]));
            signatures.Add((midiEvent.Tick, numerator, denominator));
        }

        signatures.Sort((a, b) => a.Tick.CompareTo(b.Tick));
        foreach (var (tick, numerator, denominator) in signatures)
        {
            int measure = _file.Division.IsSmpte
                ? 0
                : (int)(tick / Math.Max(1, _file.Division.TicksPerQuarter * numerator));
            Song.TimeSignatures.Add(new TimeSignature(measure, numerator, denominator));
        }

        if (Song.TimeSignatures.Count == 0)
        {
            Song.TimeSignatures.Add(new TimeSignature(0, 4, 4));
        }
    }

    private void ReadMidiTracks()
    {
        string[] palette = { "#4CC2FF", "#B180FF", "#FF8A65", "#66BB6A", "#FFCA28", "#EC407A" };
        int songIndex = 0;

        for (int midiIndex = 0; midiIndex < _file.Tracks.Count; midiIndex++)
        {
            var midiTrack = _file.Tracks[midiIndex];
            bool master = _file.Format == 1 && midiIndex == 0 && !midiTrack.HasNotes &&
                          midiTrack.Events.Any(e => e.IsMeta && e.MetaType is 0x51 or 0x58);

            if (master)
            {
                continue;
            }

            var songTrack = new SongTrack
            {
                Name = string.IsNullOrWhiteSpace(midiTrack.Name) ? $"Track {songIndex + 1}" : midiTrack.Name,
                Color = palette[songIndex % palette.Length],
                DisplayOrder = songIndex
            };

            var map = new MidiTrackMap { Midi = midiTrack, Song = songTrack, MidiIndex = midiIndex };
            _trackMaps.Add(map);
            Song.Tracks.Add(songTrack);
            ReadMidiNotes(map);
            songIndex++;
        }

        if (Song.Tracks.Count == 0 && _file.Tracks.Count > 0)
        {
            var midiTrack = _file.Tracks[0];
            var songTrack = new SongTrack { Name = "Track 1", Color = palette[0] };
            _trackMaps.Add(new MidiTrackMap { Midi = midiTrack, Song = songTrack, MidiIndex = 0 });
            Song.Tracks.Add(songTrack);
        }
    }

    private void ReadMidiNotes(MidiTrackMap map)
    {
        var active = new Dictionary<(int Channel, int Pitch), Queue<MidiEvent>>();
        var lyricEvents = map.Midi.Events
            .Where(e => e.IsMeta && e.MetaType == 0x05)
            .GroupBy(e => e.Tick)
            .ToDictionary(g => g.Key, g => new Queue<MidiEvent>(g.OrderBy(e => e.OriginalOrder)));

        long lastTick = map.Midi.EndTick;

        foreach (var midiEvent in map.Midi.Events.OrderBy(e => e.OriginalOrder))
        {
            if (midiEvent.IsNoteOn)
            {
                var key = (midiEvent.Channel, midiEvent.NoteNumber);
                if (!active.TryGetValue(key, out var queue))
                {
                    queue = new Queue<MidiEvent>();
                    active[key] = queue;
                }

                queue.Enqueue(midiEvent);
                continue;
            }

            if (!midiEvent.IsNoteOff)
            {
                continue;
            }

            var offKey = (midiEvent.Channel, midiEvent.NoteNumber);
            if (!active.TryGetValue(offKey, out var activeQueue) || activeQueue.Count == 0)
            {
                continue;
            }

            var on = activeQueue.Dequeue();
            AddMidiNote(map, on, midiEvent, lyricEvents);
        }

        foreach (var queue in active.Values)
        {
            while (queue.Count > 0)
            {
                AddMidiNote(map, queue.Dequeue(), null, lyricEvents, lastTick);
            }
        }
    }

    private void AddMidiNote(
        MidiTrackMap map,
        MidiEvent on,
        MidiEvent? off,
        Dictionary<long, Queue<MidiEvent>> lyricEvents,
        long? fallbackEnd = null)
    {
        long endTick = off?.Tick ?? fallbackEnd ?? map.Midi.EndTick;
        if (endTick <= on.Tick)
        {
            return;
        }

        MidiEvent? lyricEvent = null;
        string lyric = "a";
        if (lyricEvents.TryGetValue(on.Tick, out var queue) && queue.Count > 0)
        {
            lyricEvent = queue.Dequeue();
            lyric = MidiText.Decode(lyricEvent.Data);
        }

        long start = _timeMap.TickToBlicks(on.Tick);
        long end = _timeMap.TickToBlicks(endTick);

        var note = new Note
        {
            Start = start,
            Duration = Math.Max(1, end - start),
            Pitch = Math.Clamp(on.NoteNumber, 0, 127),
            Lyric = string.IsNullOrWhiteSpace(lyric) ? "a" : lyric
        };

        map.Song.Notes.Add(note);
        _noteBindings[note] = new MidiNoteBinding
        {
            Track = map.Midi,
            Channel = (byte)on.Channel,
            OnVelocity = (byte)Math.Max(1, (int)on.Velocity),
            OffVelocity = (byte)(off?.Velocity ?? 64),
            OnEvent = on,
            OffEvent = off,
            LyricEvent = lyricEvent,
            OriginalStartTick = on.Tick,
            OriginalEndTick = endTick
        };
    }

    private void ReadVsqTracks(List<VsqTrackData> vsqData)
    {
        string[] palette = { "#4CC2FF", "#B180FF", "#FF8A65", "#66BB6A", "#FFCA28", "#EC407A" };
        int songIndex = 0;
        int totalNotes = 0;
        int anoteSections = 0;

        foreach (var data in vsqData)
        {
            var eventList = data.Ini.Find("EventList");
            if (eventList is null)
            {
                continue;
            }

            var songTrack = new SongTrack
            {
                Name = string.IsNullOrWhiteSpace(data.Track.Name)
                    ? data.Ini.Find("Common")?.Get("Name") ?? $"Track {songIndex + 1}"
                    : data.Track.Name,
                Color = palette[songIndex % palette.Length],
                DisplayOrder = songIndex
            };

            var session = new VsqTrackSession
            {
                Data = data,
                Song = songTrack,
                NextId = NextNumber(data.Ini, "ID#"),
                NextHandle = NextNumber(data.Ini, "h#")
            };

            foreach (var line in eventList.Lines)
            {
                int equals = line.IndexOf('=');
                if (equals <= 0 ||
                    !long.TryParse(line[..equals].Trim(), System.Globalization.NumberStyles.Integer,
                        System.Globalization.CultureInfo.InvariantCulture, out long tick))
                {
                    continue;
                }

                string id = line[(equals + 1)..].Trim();
                var section = data.Ini.Find(id);
                if (section is null ||
                    !string.Equals(section.Get("Type")?.Trim(), "Anote", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                anoteSections++;
                if (!section.TryGetInteger("Length", out long length) || length <= 0 ||
                    !section.TryGetInteger("Note#", out long pitch))
                {
                    continue;
                }

                string handle = section.Get("LyricHandle")?.Trim() ?? string.Empty;
                string lyric = string.IsNullOrEmpty(handle)
                    ? "a"
                    : VsqFormat.ReadLyric(data.Ini, handle) ?? "a";

                long start = _timeMap.TickToBlicks(tick);
                long end = _timeMap.TickToBlicks(tick + length);

                var note = new Note
                {
                    Start = start,
                    Duration = Math.Max(1, end - start),
                    Pitch = (int)Math.Clamp(pitch, 0, 127),
                    Lyric = string.IsNullOrWhiteSpace(lyric) ? "a" : lyric
                };

                songTrack.Notes.Add(note);
                session.Bindings[note] = new VsqNoteBinding { Id = id, Handle = handle, OriginalTick = tick };
                totalNotes++;
            }

            session.Song.Notes.Sort((a, b) => a.Start.CompareTo(b.Start));
            _vsqTracks.Add(session);
            Song.Tracks.Add(songTrack);
            songIndex++;
        }

        if (anoteSections > 0 && totalNotes == 0)
        {
            throw new NotSupportedException(
                "This binary .vsq uses a note layout that VokalEdit cannot read. " +
                "The file was not changed. XML .vsq files are still supported.");
        }
    }

    private static int NextNumber(IniDocument ini, string prefix)
    {
        int max = 0;
        foreach (var section in ini.Sections)
        {
            if (section.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(section.Name[prefix.Length..], out int value) &&
                value >= max)
            {
                max = value + 1;
            }
        }

        return max;
    }

    private void ApplyMidi()
    {
        var managed = new HashSet<MidiEvent>();
        foreach (var binding in _noteBindings.Values)
        {
            if (binding.OnEvent is not null)
            {
                managed.Add(binding.OnEvent);
            }

            if (binding.OffEvent is not null)
            {
                managed.Add(binding.OffEvent);
            }

            if (binding.LyricEvent is not null)
            {
                managed.Add(binding.LyricEvent);
            }
        }

        foreach (var map in _trackMaps)
        {
            map.Midi.Events.RemoveAll(managed.Contains);
            map.Midi.Modified = true;

            foreach (var note in map.Song.Notes.OrderBy(n => n.Start))
            {
                var binding = _noteBindings.GetValueOrDefault(note);
                byte channel = (byte)(binding?.Channel ?? 0);
                byte onVelocity = binding is null ? (byte)100 : binding.OnVelocity;
                byte offVelocity = (byte)(binding?.OffVelocity ?? 64);

                long startTick = Math.Max(0, _timeMap.BlicksToTick(note.Start));
                long endTick = Math.Max(startTick + 1, _timeMap.BlicksToTick(note.End));

                var onEvent = new MidiEvent
                {
                    Tick = startTick,
                    OriginalOrder = 0,
                    Status = (byte)(0x90 | channel),
                    Data = new[] { (byte)Math.Clamp(note.Pitch, 0, 127), onVelocity }
                };

                var offEvent = new MidiEvent
                {
                    Tick = endTick,
                    OriginalOrder = 0,
                    Status = (byte)(0x80 | channel),
                    Data = new[] { (byte)Math.Clamp(note.Pitch, 0, 127), offVelocity }
                };

                map.Midi.Events.Add(onEvent);
                map.Midi.Events.Add(offEvent);

                MidiEvent? lyricEvent = null;
                bool hadLyric = binding?.LyricEvent is not null;
                if (hadLyric || !string.Equals(note.Lyric, "a", StringComparison.Ordinal))
                {
                    lyricEvent = new MidiEvent
                    {
                        Tick = startTick,
                        OriginalOrder = 0,
                        Status = 0xFF,
                        MetaType = 0x05,
                        Data = _textEncoding.GetBytes(note.Lyric)
                    };
                    map.Midi.Events.Add(lyricEvent);
                }

                _noteBindings[note] = new MidiNoteBinding
                {
                    Track = map.Midi,
                    Channel = channel,
                    OnVelocity = onVelocity,
                    OffVelocity = offVelocity,
                    OnEvent = onEvent,
                    OffEvent = offEvent,
                    LyricEvent = lyricEvent,
                    OriginalStartTick = startTick,
                    OriginalEndTick = endTick
                };
            }
        }
    }

    private void ApplyVsq()
    {
        foreach (var session in _vsqTracks)
        {
            var ini = session.Data.Ini;
            var eventList = ini.Find("EventList") ?? ini.GetOrAdd("EventList");
            var noteIds = session.Bindings.Values.Select(b => b.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var entries = new List<(long Tick, string Value)>();
            foreach (var line in eventList.Lines)
            {
                int equals = line.IndexOf('=');
                if (equals <= 0 ||
                    !long.TryParse(line[..equals].Trim(), System.Globalization.NumberStyles.Integer,
                        System.Globalization.CultureInfo.InvariantCulture, out long tick))
                {
                    continue;
                }

                string value = line[(equals + 1)..].Trim();
                if (!noteIds.Contains(value))
                {
                    entries.Add((tick, value));
                }
            }

            foreach (var note in session.Song.Notes.OrderBy(n => n.Start))
            {
                var binding = session.Bindings.GetValueOrDefault(note);
                if (binding is null)
                {
                    binding = new VsqNoteBinding
                    {
                        Id = $"ID#{session.NextId++:0000}",
                        Handle = $"h#{session.NextHandle++:0000}",
                        OriginalTick = 0
                    };
                    session.Bindings[note] = binding;

                    var section = ini.GetOrAdd(binding.Id);
                    section.Set("Type", "Anote");
                    section.Set("Length", "480");
                    section.Set("Note#", "60");
                    section.Set("Dynamics", "64");
                    section.Set("PMBendDepth", "8");
                    section.Set("PMBendLength", "0");
                    section.Set("PMbPortamentoUse", "0");
                    section.Set("DEMdecGainRate", "22");
                    section.Set("DEMaccent", "100");
                    section.Set("LyricHandle", binding.Handle);
                    VsqFormat.WriteLyric(ini, binding.Handle, note.Lyric);
                }

                long startTick = Math.Max(0, _timeMap.BlicksToTick(note.Start));
                long lengthTick = Math.Max(1, _timeMap.BlicksToTick(note.End) - startTick);

                var noteSection = ini.GetOrAdd(binding.Id);
                noteSection.Set("Length", lengthTick.ToString(System.Globalization.CultureInfo.InvariantCulture));
                noteSection.Set("Note#", Math.Clamp(note.Pitch, 0, 127).ToString(System.Globalization.CultureInfo.InvariantCulture));
                if (!string.IsNullOrEmpty(binding.Handle))
                {
                    VsqFormat.WriteLyric(ini, binding.Handle, note.Lyric);
                }

                entries.Add((startTick, binding.Id));
            }

            var sorted = entries
                .Select((entry, index) => (entry.Tick, entry.Value, index))
                .OrderBy(item => item.Tick)
                .ThenBy(item => item.index)
                .Select(item => $"{item.Tick}={item.Value}")
                .ToList();

            eventList.Lines.Clear();
            eventList.Lines.AddRange(sorted);
            VsqFormat.WriteTextEvents(session.Data);
        }
    }

    private sealed class MidiTrackMap
    {
        public required MidiTrack Midi { get; init; }
        public required SongTrack Song { get; init; }
        public int MidiIndex { get; init; }
    }

    private sealed class MidiNoteBinding
    {
        public required MidiTrack Track { get; init; }
        public byte Channel { get; init; }
        public byte OnVelocity { get; init; }
        public byte OffVelocity { get; init; }
        public MidiEvent? OnEvent { get; init; }
        public MidiEvent? OffEvent { get; init; }
        public MidiEvent? LyricEvent { get; init; }
        public long OriginalStartTick { get; init; }
        public long OriginalEndTick { get; init; }
    }

    private sealed class VsqTrackSession
    {
        public required VsqTrackData Data { get; init; }
        public required SongTrack Song { get; init; }
        public int NextId { get; set; }
        public int NextHandle { get; set; }
        public Dictionary<Note, VsqNoteBinding> Bindings { get; } = new();
    }

    private sealed class VsqNoteBinding
    {
        public required string Id { get; init; }
        public required string Handle { get; init; }
        public long OriginalTick { get; init; }
    }
}
