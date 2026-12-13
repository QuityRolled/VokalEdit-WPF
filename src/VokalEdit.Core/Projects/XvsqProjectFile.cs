using System.Xml;
using System.Xml.Linq;
using VokalEdit.Core.Model;

namespace VokalEdit.Core.Projects;

/// <summary>
/// Cadencii .xvsq project. The real file is XML with a VsqFileEx root; notes are
/// VsqEvent / ID elements. The document is edited in place, so unknown elements
/// and their order survive. Source: Cadencii's VsqFileEx XML serializer and
/// LibreSVIP's xvsq plugin.
/// </summary>
public sealed class XvsqProjectFile : IEditorProject
{
    public const int TicksPerQuarter = 480;

    private readonly XDocument _document;
    private readonly XElement _root;
    private readonly List<XvsqTrack> _tracks = new();
    private readonly Dictionary<Note, XvsqNoteBinding> _bindings = new();

    private XvsqProjectFile(Song song, string path, XDocument document, XElement root, string version)
    {
        Song = song;
        FilePath = path;
        FileName = Path.GetFileName(path);
        FileExtension = Path.GetExtension(path).ToLowerInvariant();
        _document = document;
        _root = root;
        DeclaredVersion = version;
    }

    public Song Song { get; }
    public string? FilePath { get; private set; }
    public string FileName { get; private set; }
    public string FileExtension { get; private set; }
    public string DeclaredVersion { get; }
    public int Resolution => TicksPerQuarter;
    public bool ResolutionWasDeclared => false;
    public string Shape => "XML document with a VsqFileEx root";

    public static ProjectFormat Detect(byte[] bytes)
    {
        try
        {
            using var input = new MemoryStream(bytes, writable: false);
            using var reader = XmlReader.Create(input, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Ignore,
                XmlResolver = null,
                IgnoreWhitespace = true,
                IgnoreComments = true
            });
            reader.MoveToContent();
            return reader.LocalName.Equals("VsqFileEx", StringComparison.OrdinalIgnoreCase)
                ? ProjectFormat.CadenciiXvsq
                : ProjectFormat.Unknown;
        }
        catch (XmlException)
        {
            return ProjectFormat.Unknown;
        }
    }

    public static XvsqProjectFile Load(string path)
    {
        XDocument document;
        try
        {
            document = XDocument.Load(path, LoadOptions.PreserveWhitespace | LoadOptions.SetLineInfo);
        }
        catch (XmlException)
        {
            throw new InvalidDataException(
                "This is not a readable Cadencii .xvsq XML project. The file was not changed.");
        }

        var root = document.Root;
        if (root is null || !root.Name.LocalName.Equals("VsqFileEx", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "This XML file has no Cadencii VsqFileEx root. The file was not changed.");
        }

        var song = new Song();
        var master = Child(root, "Master");
        int preMeasure = (int)(Long(Child(master, "PreMeasure")) ?? 0);
        var timesigTable = Child(root, "TimesigTable");
        var signatures = Children(timesigTable, "TimeSigTableEntry").ToList();
        int firstNumerator = 4;
        int firstDenominator = 4;
        if (signatures.Count > 0)
        {
            firstNumerator = Math.Max(1, (int)(Long(Child(signatures[0], "Numerator")) ?? 4));
            firstDenominator = Math.Max(1, (int)(Long(Child(signatures[0], "Denominator")) ?? 4));
        }

        long measureTicks = (long)Math.Round(4.0 * TicksPerQuarter * firstNumerator / firstDenominator);
        long tickPrefix = Math.Max(0, preMeasure) * Math.Max(1, measureTicks);

        var tempos = new List<TempoPoint>();
        foreach (var entry in Children(Child(root, "TempoTable"), "TempoTableEntry"))
        {
            long clock = Long(Child(entry, "Clock")) ?? 0;
            long microTempo = Long(Child(entry, "Tempo")) ?? 500000;
            double bpm = 60_000_000.0 / Math.Max(1, microTempo);
            tempos.Add(new TempoPoint(TicksToBlicks(Math.Max(0, clock - tickPrefix)), bpm));
        }

        song.Tempo = new TempoMap(tempos.Count == 0
            ? new[] { new TempoPoint(0, 120) }
            : tempos.OrderBy(t => t.PositionBlicks));

        int bar = 0;
        foreach (var entry in signatures)
        {
            bar += (int)(Long(Child(entry, "BarCount")) ?? 0);
            int numerator = Math.Max(1, (int)(Long(Child(entry, "Numerator")) ?? 4));
            int denominator = Math.Max(1, (int)(Long(Child(entry, "Denominator")) ?? 4));
            song.TimeSignatures.Add(new TimeSignature(Math.Max(0, bar), numerator, denominator));
        }

        if (song.TimeSignatures.Count == 0)
        {
            song.TimeSignatures.Add(new TimeSignature(0, 4, 4));
        }

        var tracks = new List<XvsqTrack>();
        var bindings = new Dictionary<Note, XvsqNoteBinding>();
        var trackList = Child(root, "Track");
        foreach (var trackElement in Children(trackList, "VsqTrack"))
        {
            var meta = Child(trackElement, "MetaText");
            if (meta is null)
            {
                continue;
            }

            var common = Child(meta, "Common");
            string name = Text(Child(common, "Name")) ?? $"Track {song.Tracks.Count + 1}";
            var eventsContainer = Child(Child(meta, "Events"), "Events");
            if (eventsContainer is null)
            {
                continue;
            }

            var eventElements = Children(eventsContainer, "VsqEvent").ToList();
            var songTrack = new SongTrack
            {
                Name = name,
                DisplayOrder = song.Tracks.Count
            };

            var singer = eventElements.FirstOrDefault(e =>
                string.Equals(Text(Child(Child(e, "ID"), "type")), "Singer", StringComparison.OrdinalIgnoreCase));
            var singerId = Child(singer, "ID");
            songTrack.Singer = Text(Child(Child(singerId, "IconHandle"), "IDS")) ?? string.Empty;

            var track = new XvsqTrack
            {
                Element = trackElement,
                Events = eventsContainer,
                Song = songTrack
            };

            foreach (var eventElement in eventElements)
            {
                var id = Child(eventElement, "ID");
                if (id is null || !string.Equals(Text(Child(id, "type")), "Anote", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                long clock = Long(Child(eventElement, "Clock")) ?? 0;
                int pitch = (int)(Long(Child(id, "Note")) ?? 60);
                long length = Long(Child(id, "Length")) ?? TicksPerQuarter;
                string lyric = Text(Child(Child(id, "LyricHandle") is { } lyricHandle
                    ? Child(lyricHandle, "L0")
                    : null, "Phrase")) ?? string.Empty;

                var note = new Note
                {
                    Start = TicksToBlicks(clock - tickPrefix),
                    Duration = Math.Max(1, TicksToBlicks(length)),
                    Pitch = Math.Clamp(pitch, 0, 127),
                    Lyric = lyric
                };

                var binding = new XvsqNoteBinding
                {
                    Event = eventElement,
                    Id = id,
                    Track = track,
                    Note = note,
                    OriginalStart = note.Start,
                    OriginalDuration = note.Duration,
                    OriginalPitch = note.Pitch,
                    OriginalLyric = lyric
                };
                songTrack.Notes.Add(note);
                bindings[note] = binding;
            }

            tracks.Add(track);
            song.Tracks.Add(songTrack);
        }

        if (tracks.Count == 0)
        {
            throw new InvalidDataException(
                "This Cadencii project has no readable vocal track. The file was not changed.");
        }

        string version = tracks
            .Select(t => Text(Child(Child(Child(t.Element, "MetaText"), "Common"), "Version")))
            .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "unknown";
        var result = new XvsqProjectFile(song, path, document, root, version);
        result._tickPrefix = tickPrefix;
        result._tracks.AddRange(tracks);
        foreach (var pair in bindings)
        {
            result._bindings[pair.Key] = pair.Value;
        }

        return result;
    }

    private long _tickPrefix;

    public void Save(string? path = null)
    {
        string target = path ?? FilePath ??
            throw new InvalidOperationException("The project has no file path.");
        ApplyNotes();
        _document.Save(target, SaveOptions.DisableFormatting);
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

            foreach (var pair in trackBindings.Where(p => !track.Song.Notes.Contains(p.Key)))
            {
                pair.Value.Event.Remove();
                _bindings.Remove(pair.Key);
            }

            var boundNotes = trackBindings.Select(p => p.Key).ToHashSet();
            foreach (var note in track.Song.Notes.Where(n => !boundNotes.Contains(n)).ToList())
            {
                var model = track.Events.Elements()
                    .FirstOrDefault(e => string.Equals(
                        Text(Child(Child(e, "ID"), "type")), "Anote", StringComparison.OrdinalIgnoreCase));
                XElement eventElement;
                if (model is not null)
                {
                    eventElement = new XElement(model);
                }
                else
                {
                    eventElement = new XElement("VsqEvent",
                        new XElement("InternalID", 0),
                        new XElement("Clock", 0),
                        new XElement("ID",
                            new XElement("type", "Anote"),
                            new XElement("Note", 60),
                            new XElement("Dynamics", 64),
                            new XElement("PMBendDepth", 8),
                            new XElement("PMBendLength", 0),
                            new XElement("PMbPortamentoUse", 3),
                            new XElement("DEMdecGainRate", 50),
                            new XElement("DEMaccent", 50),
                            new XElement("VibratoDelay", 0),
                            new XElement("pMeanOnsetFirstNote", 10),
                            new XElement("vMeanNoteTransition", 12),
                            new XElement("d4mean", 24),
                            new XElement("pMeanEndingNote", 12),
                            new XElement("Length", 480)));
                }

                var id = Child(eventElement, "ID")!;
                var lyricHandle = Child(id, "LyricHandle");
                if (lyricHandle is null)
                {
                    lyricHandle = new XElement("LyricHandle",
                        new XElement("L0",
                            new XElement("Phrase", string.Empty),
                            new XElement("UnknownFloat", 1),
                            new XElement("PhoneticSymbolProtected", false),
                            new XElement("ConsonantAdjustment", 0)),
                        new XElement("Index", 0),
                        new XElement("Trailing"));
                    id.Add(lyricHandle);
                }

                track.Events.Add(eventElement);
                var binding = new XvsqNoteBinding
                {
                    Event = eventElement,
                    Id = id,
                    Track = track,
                    Note = note,
                    OriginalStart = long.MinValue,
                    OriginalDuration = note.Duration,
                    OriginalPitch = note.Pitch,
                    OriginalLyric = "\u0000"
                };
                _bindings[note] = binding;
            }

            foreach (var binding in _bindings.Values.Where(b => ReferenceEquals(b.Track, track)))
            {
                if (binding.Note.Start != binding.OriginalStart ||
                    binding.Note.Duration != binding.OriginalDuration ||
                    binding.Note.Pitch != binding.OriginalPitch)
                {
                    Child(binding.Event, "Clock")!.Value = (BlicksToTicks(binding.Note.Start) + _tickPrefix).ToString();
                    Child(binding.Id, "Note")!.Value = Math.Clamp(binding.Note.Pitch, 0, 127).ToString();
                    Child(binding.Id, "Length")!.Value = Math.Max(1, BlicksToTicks(binding.Note.Duration)).ToString();
                }

                if (!string.Equals(binding.Note.Lyric, binding.OriginalLyric, StringComparison.Ordinal))
                {
                    var phrase = Child(Child(Child(binding.Id, "LyricHandle"), "L0"), "Phrase");
                    if (phrase is not null)
                    {
                        phrase.Value = binding.Note.Lyric;
                    }
                }
            }
        }
    }

    private static long TicksToBlicks(long ticks) =>
        (long)Math.Round(ticks * (TempoMap.BlicksPerQuarter / TicksPerQuarter), MidpointRounding.AwayFromZero);

    private static long BlicksToTicks(long blicks) =>
        (long)Math.Round(blicks * (TicksPerQuarter / TempoMap.BlicksPerQuarter), MidpointRounding.AwayFromZero);

    private static IEnumerable<XElement> Children(XElement? parent, string name) =>
        parent?.Elements().Where(e => e.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))
        ?? Enumerable.Empty<XElement>();

    private static XElement? Child(XElement? parent, string name) =>
        Children(parent, name).FirstOrDefault();

    private static string? Text(XElement? element) => element?.Value;

    private static long? Long(XElement? element) =>
        element is not null && long.TryParse(element.Value, out long value) ? value : null;

    private sealed class XvsqTrack
    {
        public required XElement Element { get; init; }
        public required XElement Events { get; init; }
        public required SongTrack Song { get; init; }
    }

    private sealed class XvsqNoteBinding
    {
        public required XElement Event { get; init; }
        public required XElement Id { get; init; }
        public required XvsqTrack Track { get; init; }
        public required Note Note { get; init; }
        public long OriginalStart { get; init; }
        public long OriginalDuration { get; init; }
        public int OriginalPitch { get; init; }
        public string OriginalLyric { get; init; } = string.Empty;
    }
}
