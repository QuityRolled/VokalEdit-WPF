using System.Globalization;
using System.Xml.Linq;
using VokalEdit.Core.Model;
using VokalEdit.Core.MusicXml;

namespace VokalEdit.Core.Projects;

/// <summary>
/// A MusicXML score (partwise or timewise, plain or compressed .mxl).
/// Notes are edited in place in the original XML so that unknown elements,
/// attributes and non-note content survive a save.
/// </summary>
public sealed class MusicXmlProjectFile : IEditorProject
{
    private static readonly Dictionary<char, int> StepSemitones = new()
    {
        ['C'] = 0, ['D'] = 2, ['E'] = 4, ['F'] = 5, ['G'] = 7, ['A'] = 9, ['B'] = 11
    };

    private readonly MusicXmlFile _container;
    private readonly XDocument _document;
    private readonly XElement _root;
    private readonly XNamespace _ns;
    private readonly List<MusicPart> _parts = new();

    private MusicXmlProjectFile(MusicXmlFile container)
    {
        _container = container;
        _document = container.Document;
        _root = _document.Root ?? throw new InvalidDataException("The MusicXML document has no root element.");

        string rootName = _root.Name.LocalName;
        if (rootName == "score-timewise")
        {
            _document = ConvertToPartwise(_root, _document.Declaration);
            _root = _document.Root!;
        }

        if (_root.Name.LocalName != "score-partwise")
        {
            throw new InvalidDataException("The MusicXML document is not score-partwise or score-timewise.");
        }

        _ns = _root.Name.Namespace;
        Song = new Song();
        ReadParts();
        if (Song.Tracks.Count == 0)
        {
            Song.Tracks.Add(new SongTrack { Name = "Track 1" });
        }

        ReadTempoAndMeter();
    }

    public Song Song { get; }

    public string? FilePath { get; private set; }

    public string FileName => string.IsNullOrEmpty(FilePath) ? "Untitled" + FileExtension : Path.GetFileName(FilePath);

    public string FileExtension => _container.Compressed ? ".mxl" : ".musicxml";

    internal bool IsCompressed => _container.Compressed;

    public static MusicXmlProjectFile Load(string path)
    {
        var container = MusicXmlFile.Load(File.ReadAllBytes(path));
        return new MusicXmlProjectFile(container) { FilePath = path };
    }

    public void Save(string? path = null)
    {
        string target = path ?? FilePath ?? throw new InvalidOperationException("No file path to save to.");
        ApplySong();
        File.WriteAllBytes(target, _container.Save());
        FilePath = target;
    }

    public long TicksToBlicks(long ticks, int divisions) =>
        divisions <= 0 ? 0 : (long)Math.Round(ticks * (TempoMap.BlicksPerQuarter / divisions), MidpointRounding.AwayFromZero);

    public long BlicksToTicks(long blicks, int divisions) =>
        divisions <= 0 ? 0 : (long)Math.Round(blicks * (divisions / TempoMap.BlicksPerQuarter), MidpointRounding.AwayFromZero);

    private void ReadParts()
    {
        string[] palette = { "#4CC2FF", "#B180FF", "#FF8A65", "#66BB6A", "#FFCA28", "#EC407A" };
        var names = ReadPartNames();
        int index = 0;

        foreach (var partElement in _root.Elements().Where(e => e.Name.LocalName == "part"))
        {
            string id = partElement.Attribute("id")?.Value ?? $"P{index + 1}";
            var songTrack = new SongTrack
            {
                Name = names.GetValueOrDefault(id) ?? $"Part {index + 1}",
                Color = palette[index % palette.Length],
                DisplayOrder = index
            };

            var part = new MusicPart
            {
                Element = partElement,
                Song = songTrack,
                Id = id
            };

            ReadPart(part);
            _parts.Add(part);
            Song.Tracks.Add(songTrack);
            index++;
        }
    }

    private Dictionary<string, string> ReadPartNames()
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var partList = _root.Elements().FirstOrDefault(e => e.Name.LocalName == "part-list");
        if (partList is null)
        {
            return result;
        }

        foreach (var scorePart in partList.Elements().Where(e => e.Name.LocalName == "score-part"))
        {
            string? id = scorePart.Attribute("id")?.Value;
            string? name = scorePart.Elements().FirstOrDefault(e => e.Name.LocalName == "part-name")?.Value;
            if (!string.IsNullOrEmpty(id))
            {
                result[id] = string.IsNullOrWhiteSpace(name) ? $"Part {result.Count + 1}" : name.Trim();
            }
        }

        return result;
    }

    private void ReadPart(MusicPart part)
    {
        long cursor = 0;
        int measureIndex = 0;

        foreach (var measure in part.Element.Elements().Where(e => e.Name.LocalName == "measure"))
        {
            var info = new MeasureInfo
            {
                Element = measure,
                StartBlicks = cursor,
                Divisions = part.Divisions,
                Numerator = part.Numerator,
                Denominator = part.Denominator,
                Implicit = string.Equals(measure.Attribute("implicit")?.Value, "yes", StringComparison.OrdinalIgnoreCase),
                Index = measureIndex
            };

            long measureCursor = cursor;
            long lastNoteStart = cursor;
            int voices = 1;

            foreach (var child in measure.Elements())
            {
                switch (child.Name.LocalName)
                {
                    case "attributes":
                        ReadAttributes(child, part, info);
                        measureCursor = cursor;
                        break;

                    case "sound":
                    case "direction":
                        break;

                    case "note":
                        ReadNote(child, part, info, ref measureCursor, ref lastNoteStart, ref voices);
                        break;

                    case "backup":
                        measureCursor = Math.Max(cursor, measureCursor - DurationBlicks(child, info.Divisions));
                        break;

                    case "forward":
                        measureCursor += DurationBlicks(child, info.Divisions);
                        break;
                }
            }

            part.Measures.Add(info);
            long nominal = NominalMeasureBlicks(info.Numerator, info.Denominator);
            cursor = info.Implicit ? measureCursor : Math.Max(measureCursor, info.StartBlicks + nominal);
            measureIndex++;
        }

        part.NominalDivisions = part.Divisions;
    }

    private void ReadAttributes(XElement attributes, MusicPart part, MeasureInfo info)
    {
        foreach (var child in attributes.Elements())
        {
            switch (child.Name.LocalName)
            {
                case "divisions":
                    if (int.TryParse(child.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int divisions) &&
                        divisions > 0)
                    {
                        part.Divisions = divisions;
                        info.Divisions = divisions;
                    }
                    break;

                case "time":
                    int? beats = Integer(child, "beats");
                    int? beatType = Integer(child, "beat-type");
                    if (beats is > 0 && beatType is > 0)
                    {
                        part.Numerator = beats.Value;
                        part.Denominator = beatType.Value;
                        info.Numerator = beats.Value;
                        info.Denominator = beatType.Value;
                    }
                    break;
            }
        }
    }

    private void ReadNote(
        XElement noteElement,
        MusicPart part,
        MeasureInfo info,
        ref long measureCursor,
        ref long lastNoteStart,
        ref int voices)
    {
        if (noteElement.Elements().Any(e => e.Name.LocalName == "grace"))
        {
            return;
        }

        long durationTicks = Long(noteElement, "duration") ?? 0;
        long durationBlicks = (long)Math.Round(
            durationTicks * (TempoMap.BlicksPerQuarter / Math.Max(1, info.Divisions)),
            MidpointRounding.AwayFromZero);

        bool isChord = noteElement.Elements().Any(e => e.Name.LocalName == "chord");
        bool isRest = noteElement.Elements().Any(e => e.Name.LocalName == "rest");

        long startBlicks = isChord ? lastNoteStart : measureCursor;
        if (!isChord)
        {
            measureCursor += durationBlicks;
            lastNoteStart = startBlicks;
        }

        if (isRest || durationBlicks <= 0)
        {
            return;
        }

        var pitchElement = noteElement.Elements().FirstOrDefault(e => e.Name.LocalName == "pitch");
        if (pitchElement is null)
        {
            return;
        }

        int? pitch = ParsePitch(pitchElement);
        if (pitch is null)
        {
            return;
        }

        var lyric = noteElement.Elements().FirstOrDefault(e => e.Name.LocalName == "lyric" &&
            (e.Attribute("number") is null || e.Attribute("number")?.Value == "1"));
        string lyricText = lyric?.Elements().FirstOrDefault(e => e.Name.LocalName == "text")?.Value ?? "a";
        var voiceElement = noteElement.Elements().FirstOrDefault(e => e.Name.LocalName == "voice");
        int voice = int.TryParse(voiceElement?.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedVoice)
            ? parsedVoice
            : 1;
        voices = Math.Max(voices, voice);

        var modelNote = new Note
        {
            Start = startBlicks,
            Duration = Math.Max(1, durationBlicks),
            Pitch = pitch.Value,
            Lyric = lyricText
        };

        part.Song.Notes.Add(modelNote);
        part.Bindings[modelNote] = new NoteBinding
        {
            Element = noteElement,
            Part = part,
            Measure = info,
            Divisions = info.Divisions,
            OriginalStart = startBlicks,
            OriginalDuration = modelNote.Duration,
            Voice = voice,
            IsChord = isChord,
            Lyric = lyric,
            Text = lyric?.Elements().FirstOrDefault(e => e.Name.LocalName == "text"),
            Syllabic = lyric?.Elements().FirstOrDefault(e => e.Name.LocalName == "syllabic")
        };

        if (lyric is not null && lyricText.Length == 0)
        {
            modelNote.Lyric = "a";
        }
    }

    private void ReadTempoAndMeter()
    {
        var tempos = new List<TempoPoint>();
        if (_parts.Count > 0)
        {
            foreach (var measure in _parts[0].Measures)
            {
                foreach (var sound in measure.Element.Descendants().Where(e => e.Name.LocalName == "sound"))
                {
                    if (double.TryParse(sound.Attribute("tempo")?.Value, NumberStyles.Float,
                            CultureInfo.InvariantCulture, out double bpm) && bpm > 0)
                    {
                        tempos.Add(new TempoPoint(measure.StartBlicks, bpm));
                    }
                }
            }
        }

        Song.Tempo = new TempoMap(tempos);

        if (_parts.Count > 0)
        {
            foreach (var measure in _parts[0].Measures)
            {
                int numerator = measure.Numerator;
                int denominator = measure.Denominator;
                Song.TimeSignatures.Add(new TimeSignature(measure.Index, numerator, denominator));
            }
        }

        if (Song.TimeSignatures.Count == 0)
        {
            Song.TimeSignatures.Add(new TimeSignature(0, 4, 4));
        }
    }

    private void ApplySong()
    {
        foreach (var part in _parts)
        {
            part.Song.Notes.Sort((a, b) => a.Start.CompareTo(b.Start));
            bool rebuild = part.Song.Notes.Count != part.Bindings.Count ||
                           part.Song.Notes.Any(note =>
                           {
                               if (!part.Bindings.TryGetValue(note, out var binding))
                               {
                                   return true;
                               }

                               long ticks = BlicksToTicks(note.Start, binding.Divisions);
                               long originalTicks = BlicksToTicks(binding.OriginalStart, binding.Divisions);
                               long durationTicks = BlicksToTicks(note.Duration, binding.Divisions);
                               long originalDurationTicks = BlicksToTicks(binding.OriginalDuration, binding.Divisions);
                               return ticks != originalTicks || durationTicks != originalDurationTicks;
                           });

            if (rebuild)
            {
                RebuildPart(part);
            }
            else
            {
                foreach (var note in part.Song.Notes)
                {
                    var binding = part.Bindings[note];
                    UpdateNoteElement(note, binding, binding.Divisions);
                    UpdateLyric(note, binding);
                }
            }
        }
    }

    private void UpdateNoteElement(Note note, NoteBinding binding, int divisions)
    {
        var element = binding.Element;
        var pitch = element.Elements().FirstOrDefault(e => e.Name.LocalName == "pitch");
        if (pitch is null)
        {
            pitch = new XElement(_ns + "pitch");
            element.AddFirst(pitch);
        }

        SetPitch(pitch, note.Pitch);

        var duration = element.Elements().FirstOrDefault(e => e.Name.LocalName == "duration");
        if (duration is null)
        {
            duration = new XElement(_ns + "duration");
            pitch.AddAfterSelf(duration);
        }

        duration.Value = Math.Max(1, BlicksToTicks(note.Duration, divisions)).ToString(CultureInfo.InvariantCulture);
    }

    private void UpdateLyric(Note note, NoteBinding binding)
    {
        var element = binding.Element;
        var lyric = binding.Lyric;
        bool changed = !string.Equals(note.Lyric, "a", StringComparison.Ordinal) ||
                       binding.Text is not null;

        if (lyric is null)
        {
            if (!changed)
            {
                return;
            }

            lyric = new XElement(_ns + "lyric", new XAttribute("number", "1"));
            lyric.Add(new XElement(_ns + "syllabic", "single"));
            lyric.Add(new XElement(_ns + "text", note.Lyric));
            element.Add(lyric);
            binding.Lyric = lyric;
            binding.Text = lyric.Element(_ns + "text");
            binding.Syllabic = lyric.Element(_ns + "syllabic");
            return;
        }

        var text = binding.Text ?? lyric.Elements().FirstOrDefault(e => e.Name.LocalName == "text");
        if (text is null)
        {
            text = new XElement(_ns + "text", note.Lyric);
            lyric.Add(text);
            binding.Text = text;
        }
        else
        {
            text.Value = note.Lyric;
        }

        var syllabic = binding.Syllabic ?? lyric.Elements().FirstOrDefault(e => e.Name.LocalName == "syllabic");
        if (syllabic is null)
        {
            syllabic = new XElement(_ns + "syllabic", "single");
            lyric.AddFirst(syllabic);
            binding.Syllabic = syllabic;
        }
        else if (string.IsNullOrWhiteSpace(syllabic.Value))
        {
            syllabic.Value = "single";
        }
    }

    private void RebuildPart(MusicPart part)
    {
        foreach (var binding in part.Bindings.Values)
        {
            binding.Element.Remove();
        }

        if (part.Measures.Count == 0)
        {
            var measure = new XElement(_ns + "measure", new XAttribute("number", "1"));
            measure.Add(new XElement(_ns + "attributes",
                new XElement(_ns + "divisions", part.NominalDivisions),
                BuildTimeSignature(part.Numerator, part.Denominator)));
            part.Element.Add(measure);
            part.Measures.Add(new MeasureInfo
            {
                Element = measure,
                StartBlicks = 0,
                Divisions = part.NominalDivisions,
                Numerator = part.Numerator,
                Denominator = part.Denominator,
                Index = 0
            });
        }

        var notes = part.Song.Notes.OrderBy(n => n.Start).ThenBy(n => n.Pitch).ToList();
        while (notes.Count > 0 && notes[^1].Start >= LastMeasureEnd(part))
        {
            AddMeasure(part);
        }

        var byMeasure = new Dictionary<MeasureInfo, List<Note>>();
        foreach (var note in notes)
        {
            var measure = part.Measures.LastOrDefault(m => m.StartBlicks <= note.Start) ?? part.Measures[0];
            if (!byMeasure.TryGetValue(measure, out var list))
            {
                list = new List<Note>();
                byMeasure[measure] = list;
            }

            list.Add(note);
        }

        foreach (var measure in part.Measures)
        {
            var measureNotes = byMeasure.GetValueOrDefault(measure) ?? new List<Note>();
            AppendMeasureNotes(part, measure, measureNotes);
        }
    }

    private void AddMeasure(MusicPart part)
    {
        var last = part.Measures[^1];
        long start = LastMeasureEnd(part);
        int number = part.Measures.Count + 1;
        var measure = new XElement(_ns + "measure", new XAttribute("number", number.ToString(CultureInfo.InvariantCulture)));
        measure.Add(new XElement(_ns + "attributes",
            new XElement(_ns + "divisions", last.Divisions),
            BuildTimeSignature(last.Numerator, last.Denominator)));
        part.Element.Add(measure);
        part.Measures.Add(new MeasureInfo
        {
            Element = measure,
            StartBlicks = start,
            Divisions = last.Divisions,
            Numerator = last.Numerator,
            Denominator = last.Denominator,
            Index = part.Measures.Count
        });
    }

    private void AppendMeasureNotes(MusicPart part, MeasureInfo measure, List<Note> notes)
    {
        var barline = measure.Element.Elements().FirstOrDefault(e => e.Name.LocalName == "barline");
        barline?.Remove();

        long cursor = measure.StartBlicks;
        int divisions = Math.Max(1, measure.Divisions);
        var voices = notes.GroupBy(n => part.Bindings.TryGetValue(n, out var b) ? b.Voice : 1)
            .OrderBy(g => g.Key)
            .ToList();

        for (int voiceIndex = 0; voiceIndex < voices.Count; voiceIndex++)
        {
            var voiceNotes = voices[voiceIndex].OrderBy(n => n.Start).ThenBy(n => n.Pitch).ToList();
            long voiceStart = cursor;
            long lastStart = -1;

            foreach (var note in voiceNotes)
            {
                if (note.Start > cursor)
                {
                    measure.Element.Add(new XElement(_ns + "forward",
                        new XElement(_ns + "duration", BlicksToTicks(note.Start - cursor, divisions))));
                    cursor = note.Start;
                }

                var binding = part.Bindings.GetValueOrDefault(note);
                var element = binding?.Element ?? NewNoteElement(note, divisions, measure);
                if (binding is not null)
                {
                    UpdateNoteElement(note, binding, divisions);
                    UpdateLyric(note, binding);
                }

                bool chord = note.Start == lastStart;
                var chordElement = element.Elements().FirstOrDefault(e => e.Name.LocalName == "chord");
                if (chord && chordElement is null)
                {
                    element.AddFirst(new XElement(_ns + "chord"));
                }
                else if (!chord)
                {
                    chordElement?.Remove();
                }

                measure.Element.Add(element);
                lastStart = note.Start;
                cursor = Math.Max(cursor, note.Start + note.Duration);
            }

            if (voiceIndex + 1 < voices.Count)
            {
                measure.Element.Add(new XElement(_ns + "backup",
                    new XElement(_ns + "duration", Math.Max(1, BlicksToTicks(cursor - voiceStart, divisions)))));
                cursor = voiceStart;
            }
        }

        if (barline is not null)
        {
            measure.Element.Add(barline);
        }
    }

    private XElement NewNoteElement(Note note, int divisions, MeasureInfo measure)
    {
        var element = new XElement(_ns + "note",
            new XElement(_ns + "pitch"),
            new XElement(_ns + "duration", Math.Max(1, BlicksToTicks(note.Duration, divisions))));
        SetPitch(element.Element(_ns + "pitch")!, note.Pitch);

        if (!string.Equals(note.Lyric, "a", StringComparison.Ordinal))
        {
            element.Add(new XElement(_ns + "lyric", new XAttribute("number", "1"),
                new XElement(_ns + "syllabic", "single"),
                new XElement(_ns + "text", note.Lyric)));
        }

        return element;
    }

    private static long DurationBlicks(XElement element, int divisions)
    {
        long ticks = Long(element, "duration") ?? 0;
        return (long)Math.Round(ticks * (TempoMap.BlicksPerQuarter / Math.Max(1, divisions)),
            MidpointRounding.AwayFromZero);
    }

    private long LastMeasureEnd(MusicPart part)
    {
        var last = part.Measures[^1];
        return last.StartBlicks + NominalMeasureBlicks(last.Numerator, last.Denominator);
    }

    private static long NominalMeasureBlicks(int numerator, int denominator) =>
        (long)Math.Round(numerator * (4.0 / Math.Max(1, denominator)) * TempoMap.BlicksPerQuarter);

    private XElement BuildTimeSignature(int numerator, int denominator) =>
        new(_ns + "time",
            new XElement(_ns + "beats", numerator.ToString(CultureInfo.InvariantCulture)),
            new XElement(_ns + "beat-type", denominator.ToString(CultureInfo.InvariantCulture)));

    private static int? ParsePitch(XElement pitch)
    {
        string stepText = pitch.Elements().FirstOrDefault(e => e.Name.LocalName == "step")?.Value.Trim().ToUpperInvariant() ?? "";
        if (stepText.Length != 1 || !StepSemitones.TryGetValue(stepText[0], out int step))
        {
            return null;
        }

        int octave = Integer(pitch, "octave") ?? 4;
        double alter = Double(pitch, "alter") ?? 0;
        int value = (octave + 1) * 12 + step + (int)Math.Round(alter);
        return Math.Clamp(value, 0, 127);
    }

    private static void SetPitch(XElement pitch, int midi)
    {
        string[] names = { "C", "C", "D", "D", "E", "F", "F", "G", "G", "A", "A", "B" };
        int[] naturalSemitones = { 0, 0, 2, 2, 4, 5, 5, 7, 7, 9, 9, 11 };
        int clamped = Math.Clamp(midi, 0, 127);
        int pitchClass = clamped % 12;
        int octave = clamped / 12 - 1;
        string step = names[pitchClass];
        int alter = pitchClass - naturalSemitones[pitchClass];

        var stepElement = pitch.Elements().FirstOrDefault(e => e.Name.LocalName == "step");
        if (stepElement is null)
        {
            stepElement = new XElement(XName.Get("step"));
            pitch.AddFirst(stepElement);
        }

        stepElement.Value = step;

        var alterElement = pitch.Elements().FirstOrDefault(e => e.Name.LocalName == "alter");
        if (alter != 0)
        {
            if (alterElement is null)
            {
                alterElement = new XElement(XName.Get("alter"));
                stepElement.AddAfterSelf(alterElement);
            }

            alterElement.Value = alter.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            alterElement?.Remove();
        }

        var octaveElement = pitch.Elements().FirstOrDefault(e => e.Name.LocalName == "octave");
        if (octaveElement is null)
        {
            octaveElement = new XElement(XName.Get("octave"));
            pitch.Add(octaveElement);
        }

        octaveElement.Value = octave.ToString(CultureInfo.InvariantCulture);
    }

    private static XDocument ConvertToPartwise(XElement timewiseRoot, XDeclaration? declaration)
    {
        XNamespace ns = timewiseRoot.Name.Namespace;
        var partwise = new XElement(ns + "score-partwise", timewiseRoot.Attributes());
        var partList = timewiseRoot.Elements().FirstOrDefault(e => e.Name.LocalName == "part-list");
        if (partList is not null)
        {
            partwise.Add(new XElement(partList));
        }

        var ids = new List<string>();
        if (partList is not null)
        {
            foreach (var scorePart in partList.Elements().Where(e => e.Name.LocalName == "score-part"))
            {
                if (scorePart.Attribute("id")?.Value is { } id)
                {
                    ids.Add(id);
                }
            }
        }

        foreach (var id in ids)
        {
            var part = new XElement(ns + "part", new XAttribute("id", id));
            foreach (var measure in timewiseRoot.Elements().Where(e => e.Name.LocalName == "measure"))
            {
                var partElement = measure.Elements().FirstOrDefault(e =>
                    e.Name.LocalName == "part" && e.Attribute("id")?.Value == id);
                if (partElement is null)
                {
                    continue;
                }

                var newMeasure = new XElement(ns + "measure", measure.Attributes());
                foreach (var node in measure.Nodes().Where(n => n is not XElement element || element.Name.LocalName != "part"))
                {
                    newMeasure.Add(node is XElement e ? new XElement(e) : node);
                }

                foreach (var child in partElement.Nodes())
                {
                    newMeasure.Add(child is XElement e ? new XElement(e) : child);
                }

                part.Add(newMeasure);
            }

            partwise.Add(part);
        }

        foreach (var element in timewiseRoot.Elements().Where(e =>
                     e.Name.LocalName != "part-list" && e.Name.LocalName != "measure"))
        {
            partwise.Add(new XElement(element));
        }

        return new XDocument(declaration, partwise);
    }

    private static long? Long(XElement element, string name) =>
        long.TryParse(element.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim(),
            NumberStyles.Integer, CultureInfo.InvariantCulture, out long value) ? value : null;

    private static int? Integer(XElement element, string name)
    {
        var child = element.Elements().FirstOrDefault(e => e.Name.LocalName == name);
        if (child is null)
        {
            return null;
        }

        return int.TryParse(child.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            ? value
            : null;
    }

    private static double? Double(XElement element, string name)
    {
        var child = element.Elements().FirstOrDefault(e => e.Name.LocalName == name);
        if (child is null)
        {
            return null;
        }

        return double.TryParse(child.Value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            ? value
            : null;
    }

    private sealed class MusicPart
    {
        public required XElement Element { get; init; }
        public required SongTrack Song { get; init; }
        public required string Id { get; init; }
        public int Divisions { get; set; } = 1;
        public int NominalDivisions { get; set; } = 1;
        public int Numerator { get; set; } = 4;
        public int Denominator { get; set; } = 4;
        public List<MeasureInfo> Measures { get; } = new();
        public Dictionary<Note, NoteBinding> Bindings { get; } = new();
    }

    private sealed class MeasureInfo
    {
        public required XElement Element { get; init; }
        public long StartBlicks { get; init; }
        public int Divisions { get; set; }
        public int Numerator { get; set; }
        public int Denominator { get; set; }
        public bool Implicit { get; init; }
        public int Index { get; init; }
    }

    private sealed class NoteBinding
    {
        public required XElement Element { get; init; }
        public required MusicPart Part { get; init; }
        public required MeasureInfo Measure { get; init; }
        public int Divisions { get; init; }
        public long OriginalStart { get; init; }
        public long OriginalDuration { get; init; }
        public int Voice { get; init; }
        public bool IsChord { get; init; }
        public XElement? Lyric { get; set; }
        public XElement? Text { get; set; }
        public XElement? Syllabic { get; set; }
    }
}
