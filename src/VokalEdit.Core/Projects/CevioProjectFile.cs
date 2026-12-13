using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using VokalEdit.Core.Model;
using VokalEdit.Core.Svp;

namespace VokalEdit.Core.Projects;

/// <summary>
/// CeVIO project (.ccs) and track (.ccst) files. Real CeVIO files are XML;
/// some tools wrap the same XML in a ZIP container. Both forms are supported.
/// The XML is kept as-is so unknown fields and separate track/audio entries
/// survive a save.
/// </summary>
public sealed class CevioProjectFile : IEditorProject
{
    public const long DefaultTicksPerQuarter = 960; // CeVIO's actual fixed value

    private readonly List<CevioEntry> _entries;
    private readonly List<CevioTrackBinding> _bindings;
    private readonly Dictionary<SongTrack, CevioTrackBinding> _primaryBindings;
    private bool _isZip;

    private CevioProjectFile(
        Song song,
        string path,
        bool isZip,
        List<CevioEntry> entries,
        string version,
        long resolution,
        bool resolutionWasDeclared,
        List<CevioTrackBinding> bindings,
        Dictionary<SongTrack, CevioTrackBinding> primaryBindings)
    {
        Song = song;
        _bindings = bindings;
        _primaryBindings = primaryBindings;
        FilePath = path;
        FileName = Path.GetFileName(path);
        FileExtension = Path.GetExtension(path).ToLowerInvariant();
        _isZip = isZip;
        _entries = entries;
        DeclaredVersion = version;
        Resolution = resolution;
        ResolutionWasDeclared = resolutionWasDeclared;
    }

    public Song Song { get; }
    public string? FilePath { get; private set; }
    public string FileName { get; }
    public string FileExtension { get; }
    public string DeclaredVersion { get; }
    public long Resolution { get; }
    public bool ResolutionWasDeclared { get; }

    public static CevioProjectFile Load(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        return SvpFile.IsZip(bytes) ? LoadZip(path, bytes) : LoadXml(path, bytes);
    }

    public static ProjectFormat DetectXml(byte[] bytes)
    {
        bool declared;
        var doc = TryParseXml(bytes, out declared);
        if (doc is null)
        {
            return ProjectFormat.Unknown;
        }

        string root = doc.Root?.Name.LocalName ?? string.Empty;
        if (root.Equals("Scenario", StringComparison.OrdinalIgnoreCase))
        {
            return ProjectFormat.CeVioCcs;
        }

        if (root.Equals("Definition", StringComparison.OrdinalIgnoreCase) &&
            (doc.Descendants().Any(e => e.Name.LocalName == "Unit") ||
             doc.Descendants().Any(e => e.Name.LocalName == "Group")))
        {
            return ProjectFormat.CeVioCcst;
        }

        return ProjectFormat.Unknown;
    }

    public static ProjectFormat DetectZip(IEnumerable<byte[]> entries)
    {
        bool foundTrack = false;
        foreach (var data in entries)
        {
            var format = DetectXml(data);
            if (format == ProjectFormat.CeVioCcs)
            {
                return format;
            }

            if (format == ProjectFormat.CeVioCcst)
            {
                foundTrack = true;
            }
        }

        return foundTrack ? ProjectFormat.CeVioCcst : ProjectFormat.Unknown;
    }

    public static bool LooksLikeCevioXml(byte[] bytes) =>
        DetectXml(bytes) != ProjectFormat.Unknown;

    public void Save(string? path = null)
    {
        string target = path ?? FilePath ??
            throw new InvalidOperationException("The project has no file path.");
        ApplyNotes();

        if (_isZip)
        {
            SaveZip(target);
        }
        else
        {
            File.WriteAllBytes(target, Serialize(_entries[0]));
        }

        FilePath = target;
    }

    private static CevioProjectFile LoadZip(string path, byte[] bytes)
    {
        var entries = new List<CevioEntry>();
        using (var stream = new MemoryStream(bytes, writable: false))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
        {
            foreach (var item in archive.Entries)
            {
                if (string.IsNullOrEmpty(item.Name))
                {
                    continue;
                }

                using var input = item.Open();
                using var output = new MemoryStream();
                input.CopyTo(output);
                byte[] data = output.ToArray();
                entries.Add(new CevioEntry(
                    item.FullName, data, TryParseXml(data, out _), HasUtf8Bom(data),
                    DetectXml(data) != ProjectFormat.Unknown));
            }
        }

        var songs = new List<(XDocument Doc, long Resolution, bool Declared)>();
        foreach (var entry in entries)
        {
            if (entry.Document is null || DetectXml(entry.Raw) == ProjectFormat.Unknown)
            {
                continue;
            }

            songs.Add((entry.Document, ReadResolution(entry.Document, out bool declared), declared));
        }

        if (songs.Count == 0)
        {
            throw new InvalidDataException("This CeVIO archive has no readable project or track XML.");
        }

        long resolution = songs[0].Resolution;
        bool resolutionDeclared = songs[0].Declared;
        string version = songs
            .Select(s => ReadVersion(s.Doc))
            .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "unknown";
        var song = ParseSong(songs.Select(s => s.Doc), resolution, out var bindings, out var primaryBindings);
        return new CevioProjectFile(
            song, path, true, entries, version, resolution, resolutionDeclared, bindings, primaryBindings);
    }

    private static CevioProjectFile LoadXml(string path, byte[] bytes)
    {
        var doc = TryParseXml(bytes, out _) ??
            throw new InvalidDataException("This file is not readable CeVIO XML.");
        var format = DetectXml(bytes);
        if (format == ProjectFormat.Unknown)
        {
            throw new InvalidDataException("This file is not a CeVIO .ccs or .ccst project.");
        }

        long resolution = ReadResolution(doc, out bool declared);
        var entry = new CevioEntry(Path.GetFileName(path), bytes, doc, HasUtf8Bom(bytes), true);
        var song = ParseSong(new[] { doc }, resolution, out var bindings, out var primaryBindings);
        string version = string.IsNullOrWhiteSpace(ReadVersion(doc)) ? "unknown" : ReadVersion(doc);
        return new CevioProjectFile(
            song, path, false, new List<CevioEntry> { entry }, version, resolution, declared, bindings, primaryBindings);
    }

    private static Song ParseSong(
        IEnumerable<XDocument> documents,
        long resolution,
        out List<CevioTrackBinding> bindings,
        out Dictionary<SongTrack, CevioTrackBinding> primaryBindings)
    {
        var song = new Song();
        var tempoPoints = new List<TempoPoint>();
        var timeSignatures = new List<TimeSignature>();
        var tracksByGroup = new Dictionary<string, SongTrack>(StringComparer.OrdinalIgnoreCase);
        bindings = new List<CevioTrackBinding>();
        primaryBindings = new Dictionary<SongTrack, CevioTrackBinding>();
        bool foundSong = false;

        foreach (var doc in documents)
        {
            var groups = doc.Descendants()
                .Where(e => Is(e, "Group") && Category(e) == "SingerSong")
                .Where(e => !string.IsNullOrWhiteSpace(Attribute(e, "Id")))
                .GroupBy(e => Attribute(e, "Id")!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            foreach (var group in groups.Values)
            {
                string id = Attribute(group, "Id")!;
                if (tracksByGroup.ContainsKey(id))
                {
                    continue;
                }

                var track = new SongTrack
                {
                    Name = Attribute(group, "Name") ?? $"Track {tracksByGroup.Count + 1}",
                    Singer = Attribute(group, "CastId"),
                    Color = NormalizeColor(Attribute(group, "Color")),
                    DisplayOrder = tracksByGroup.Count
                };
                song.Tracks.Add(track);
                tracksByGroup[id] = track;
            }

            foreach (var unit in doc.Descendants().Where(e => Is(e, "Unit") && Category(e) == "SingerSong"))
            {
                string groupId = Attribute(unit, "Group") ?? string.Empty;
                var group = groups.TryGetValue(groupId, out var g) ? g : null;
                if (!tracksByGroup.TryGetValue(groupId, out var track))
                {
                    track = new SongTrack
                    {
                        Name = group is null ? $"Track {song.Tracks.Count + 1}" : Attribute(group, "Name") ?? $"Track {song.Tracks.Count + 1}",
                        Singer = Attribute(unit, "CastId") ?? (group is null ? null : Attribute(group, "CastId")),
                        Color = NormalizeColor(group is null ? null : Attribute(group, "Color")),
                        DisplayOrder = song.Tracks.Count
                    };
                    song.Tracks.Add(track);
                    tracksByGroup[groupId] = track;
                }

                var songElement = unit.Elements().FirstOrDefault(e => Is(e, "Song"));
                if (songElement is null)
                {
                    continue;
                }

                var score = songElement.Elements().FirstOrDefault(e => Is(e, "Score"));
                var binding = new CevioTrackBinding
                {
                    GroupId = groupId,
                    Unit = unit,
                    Song = songElement,
                    Score = score,
                    Group = group
                };
                bindings.Add(binding);
                if (!primaryBindings.ContainsKey(track))
                {
                    primaryBindings[track] = binding;
                }

                ReadTempo(songElement, resolution, tempoPoints);
                ReadTimeSignatures(songElement, resolution, timeSignatures);

                if (score is null)
                {
                    continue;
                }

                foreach (var noteElement in score.Elements().Where(e => Is(e, "Note")))
                {
                    long clock = RequiredLong(noteElement, "Clock");
                    long duration = RequiredLong(noteElement, "Duration");
                    int step = RequiredInt(noteElement, "PitchStep");
                    int octave = RequiredInt(noteElement, "PitchOctave");
                    if (step is < 0 or > 11)
                    {
                        throw new InvalidDataException(
                            "This CeVIO file has a note with an unsupported pitch step.");
                    }

                    string? lyric = Attribute(noteElement, "Lyric");
                    string? phoneme = Attribute(noteElement, "Phonetic") ?? Attribute(noteElement, "Phoneme");
                    var note = new Note
                    {
                        Start = TicksToBlicks(clock, resolution),
                        Duration = Math.Max(1, TicksToBlicks(duration, resolution)),
                        Pitch = Math.Clamp((octave + 1) * 12 + step, 0, 127),
                        Lyric = string.IsNullOrEmpty(lyric) ? "a" : lyric
                    };
                    note.CevioBinding = new CevioNoteBinding
                    {
                        Note = noteElement,
                        Track = binding,
                        Phoneme = phoneme,
                        OriginalLyric = lyric,
                        HadLyric = lyric is not null
                    };
                    track.Notes.Add(note);
                    foundSong = true;
                }
            }

            var soundSetting = doc.Descendants().FirstOrDefault(e => Is(e, "SoundSetting"));
            if (soundSetting is not null)
            {
                if (TryDouble(Attribute(soundSetting, "Tempo"), out double bpm) && bpm > 0)
                {
                    tempoPoints.Add(new TempoPoint(0, bpm));
                }

                if (timeSignatures.Count == 0 &&
                    TryParseRhythm(Attribute(soundSetting, "Rhythm"), out int beats, out int beatType))
                {
                    timeSignatures.Add(new TimeSignature(0, beats, beatType));
                }
            }
        }

        if (!foundSong && song.Tracks.Count == 0)
        {
            throw new InvalidDataException("This CeVIO file has no readable song track.");
        }

        var uniqueTempo = tempoPoints
            .GroupBy(p => p.PositionBlicks)
            .Select(g => g.First())
            .ToArray();
        song.Tempo = new TempoMap(uniqueTempo.Length == 0
            ? new[] { new TempoPoint(0, 120) }
            : uniqueTempo);
        if (timeSignatures.Count == 0)
        {
            timeSignatures.Add(new TimeSignature(0, 4, 4));
        }

        song.TimeSignatures.AddRange(timeSignatures
            .GroupBy(t => t.MeasureIndex)
            .Select(g => g.First())
            .OrderBy(t => t.MeasureIndex));
        return song;
    }

    private void ApplyNotes()
    {
        var keepByScore = new Dictionary<XElement, HashSet<XElement>>();
        foreach (var track in Song.Tracks)
        {
            foreach (var note in track.Notes)
            {
                if (note.CevioBinding is null)
                {
                    continue;
                }

                var score = note.CevioBinding.Track.Score;
                if (score is null)
                {
                    continue;
                }

                if (!keepByScore.TryGetValue(score, out var keep))
                {
                    keep = new HashSet<XElement>();
                    keepByScore[score] = keep;
                }

                keep.Add(note.CevioBinding.Note);
            }
        }

        foreach (var binding in _bindings)
        {
            var score = binding.Score;
            if (score is null || !keepByScore.TryGetValue(score, out var keep))
            {
                continue;
            }

            foreach (var old in score.Elements().Where(e => Is(e, "Note") && !keep.Contains(e)).ToList())
            {
                old.Remove();
            }
        }

        foreach (var track in Song.Tracks)
        {
            if (!_primaryBindings.TryGetValue(track, out var primary))
            {
                continue;
            }

            var score = primary.Score;
            if (score is null)
            {
                score = new XElement("Score");
                primary.Song.Add(score);
                primary.Score = score;
            }

            foreach (var note in track.Notes)
            {
                var binding = note.CevioBinding?.Track ?? primary;
                var noteElement = note.CevioBinding?.Note;
                if (noteElement is null)
                {
                    noteElement = new XElement("Note");
                    (binding.Score ?? score).Add(noteElement);
                    note.CevioBinding = new CevioNoteBinding
                    {
                        Note = noteElement,
                        Track = binding,
                        OriginalLyric = note.Lyric,
                        HadLyric = true
                    };
                }

                noteElement.SetAttributeValue("Clock", BlicksToTicksFor(note.Start));
                noteElement.SetAttributeValue("Duration", Math.Max(1, BlicksToTicksFor(note.Duration)));
                noteElement.SetAttributeValue("PitchStep", Math.Clamp(note.Pitch, 0, 127) % 12);
                noteElement.SetAttributeValue("PitchOctave", Math.Clamp(note.Pitch, 0, 127) / 12 - 1);
                if (note.CevioBinding?.HadLyric == true || note.Lyric != "a")
                {
                    noteElement.SetAttributeValue("Lyric", note.Lyric);
                }
            }
        }
    }

    private void SaveZip(string target)
    {
        using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
        using var archive = new ZipArchive(output, ZipArchiveMode.Create);
        foreach (var entry in _entries)
        {
            var zipEntry = archive.CreateEntry(entry.Name, CompressionLevel.Optimal);
            using var stream = zipEntry.Open();
            byte[] data = entry.IsCevio && entry.Document is not null ? Serialize(entry) : entry.Raw;
            stream.Write(data, 0, data.Length);
        }
    }

    private static byte[] Serialize(CevioEntry entry)
    {
        if (entry.Document is null)
        {
            return entry.Raw;
        }

        using var output = new MemoryStream();
        var settings = new XmlWriterSettings
        {
            Encoding = entry.Encoding,
            Indent = false,
            OmitXmlDeclaration = false,
            NewLineHandling = NewLineHandling.None,
            CloseOutput = false
        };
        using (var writer = XmlWriter.Create(output, settings))
        {
            entry.Document.Save(writer);
        }

        return output.ToArray();
    }

    private static void ReadTempo(XElement song, long resolution, List<TempoPoint> points)
    {
        var tempo = song.Elements().FirstOrDefault(e => Is(e, "Tempo"));
        if (tempo is null)
        {
            return;
        }

        foreach (var sound in tempo.Elements().Where(e => Is(e, "Sound")))
        {
            if (!TryDouble(Attribute(sound, "Tempo"), out double bpm) || bpm <= 0)
            {
                continue;
            }

            long clock = TryLong(Attribute(sound, "Clock"), out long value) ? value : 0;
            points.Add(new TempoPoint(TicksToBlicks(clock, resolution), bpm));
        }
    }

    private static void ReadTimeSignatures(XElement song, long resolution, List<TimeSignature> signatures)
    {
        var beat = song.Elements().FirstOrDefault(e => Is(e, "Beat"));
        if (beat is null)
        {
            return;
        }

        foreach (var time in beat.Elements().Where(e => Is(e, "Time")))
        {
            if (!TryLong(Attribute(time, "Clock"), out long clock) ||
                !TryInt(Attribute(time, "Beats"), out int beats) ||
                !TryInt(Attribute(time, "BeatType"), out int beatType))
            {
                continue;
            }

            long measure = resolution * Math.Max(1, beats) == 0
                ? 0
                : clock / (resolution * Math.Max(1, beats));
            signatures.Add(new TimeSignature((int)Math.Max(0, measure), beats, beatType));
        }
    }

    private static long ReadResolution(XDocument doc, out bool declared)
    {
        declared = false;
        string[] names = { "Resolution", "TicksPerQuarter", "PPQ", "TicksPerBeat" };
        foreach (            var element in doc.Root?.DescendantsAndSelf() ?? Enumerable.Empty<XElement>())
        {
            foreach (string name in names)
            {
                var attr = element.Attributes()
                    .FirstOrDefault(a => a.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (attr is not null && TryLong(attr.Value, out long value) && value > 0)
                {
                    declared = true;
                    return value;
                }
            }

            var child = element.Elements()
                .FirstOrDefault(e => names.Contains(e.Name.LocalName, StringComparer.OrdinalIgnoreCase));
            if (child is not null && TryLong(child.Value, out long childValue) && childValue > 0)
            {
                declared = true;
                return childValue;
            }
        }

        // CeVIO has no resolution field. Its documented grid is 960 ticks per
        // quarter; using this keeps real files at the correct musical position.
        return DefaultTicksPerQuarter;
    }

    private static string ReadVersion(XDocument doc)
    {
        var generation = doc.Descendants().FirstOrDefault(e => Is(e, "Generation"));
        var author = generation?.Elements().FirstOrDefault(e => Is(e, "Author"));
        string? version = Attribute(author, "Version");
        if (!string.IsNullOrWhiteSpace(version))
        {
            return version;
        }

        return Attribute(doc.Root, "Version") ?? "unknown";
    }

    private static XDocument? TryParseXml(byte[] bytes, out bool declared)
    {
        declared = false;
        if (bytes.Length == 0)
        {
            return null;
        }

        int offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        if (offset >= bytes.Length || bytes[offset] != (byte)'<')
        {
            return null;
        }

        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Ignore,
                XmlResolver = null,
                IgnoreComments = false,
                IgnoreWhitespace = false
            });
            return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static long TicksToBlicks(long ticks, long resolution) =>
        (long)Math.Round(ticks * TempoMap.BlicksPerQuarter / (double)resolution);

    private long BlicksToTicksFor(long blicks) =>
        (long)Math.Round(blicks / TempoMap.BlicksPerQuarter * Resolution);

    private static string? Attribute(XElement? element, string name) =>
        element?.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value;

    private static string Category(XElement element) =>
        Attribute(element, "Category") ?? string.Empty;

    private static bool Is(XElement element, string name) =>
        element.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase);

    private static long RequiredLong(XElement element, string name)
    {
        string? text = Attribute(element, name);
        if (!TryLong(text, out long value))
        {
            throw new InvalidDataException(
                $"This CeVIO file has a note without a valid {name}. It cannot be saved safely.");
        }

        return value;
    }

    private static int RequiredInt(XElement element, string name)
    {
        string? text = Attribute(element, name);
        if (!TryInt(text, out int value))
        {
            throw new InvalidDataException(
                $"This CeVIO file has a note without a valid {name}. It cannot be saved safely.");
        }

        return value;
    }

    private static bool TryLong(string? text, out long value) =>
        long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    private static bool TryInt(string? text, out int value) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    private static bool TryDouble(string? text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private static bool TryParseRhythm(string? text, out int beats, out int beatType)
    {
        beats = 0;
        beatType = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var parts = text.Split('/');
        return parts.Length == 2 &&
               TryInt(parts[0].Trim(), out beats) &&
               TryInt(parts[1].Trim(), out beatType) &&
               beats > 0 && beatType > 0;
    }

    private static string NormalizeColor(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "#4CC2FF";
        }

        string hex = value.Trim().TrimStart('#');
        if (hex.Length == 8)
        {
            hex = hex[2..];
        }

        return hex.Length == 6 ? "#" + hex : "#4CC2FF";
    }

    private static bool HasUtf8Bom(byte[] bytes) =>
        bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;

    private sealed class CevioEntry
    {
        public CevioEntry(string name, byte[] raw, XDocument? document, bool bom, bool isCevio)
        {
            Name = name;
            Raw = raw;
            Document = document;
            Encoding = new UTF8Encoding(bom);
            IsCevio = isCevio;
        }

        public string Name { get; }
        public byte[] Raw { get; }
        public XDocument? Document { get; }
        public Encoding Encoding { get; }
        public bool IsCevio { get; }
    }
}
