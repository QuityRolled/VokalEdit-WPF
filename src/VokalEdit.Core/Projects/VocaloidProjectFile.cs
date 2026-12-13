using System.Globalization;
using System.Xml.Linq;
using VokalEdit.Core.Model;

namespace VokalEdit.Core.Projects;

public enum VocaloidVariant
{
    VsQ3,
    VsQ4,
    VsQ2Xml
}

/// <summary>
/// A VOCALOID project in XML form: .vsqx (VOCALOID 3 vsq3 or VOCALOID 4 vsq4,
/// usually inside a ZIP) and the older XML .vsq shape with a vsq root.
/// Note data is mapped onto the normal Song model; everything else in the XML
/// stays untouched when the file is saved.
/// </summary>
public sealed class VocaloidProjectFile : IEditorProject
{
    private static readonly string[] TrackNames = { "vsTrack" };
    private static readonly string[] PartNames = { "musicalPart", "vsPart", "part" };

    private readonly VocaloidXmlFile _container;
    private readonly XElement _root;
    private readonly XNamespace _ns;
    private readonly VocaloidVariant _variant;

    // Note elements that belong to the editor model. Notes we could not read
    // (for example zero-length notes) stay in the XML untouched.
    private readonly Dictionary<XElement, List<XElement>> _managedNotes = new();

    private VocaloidProjectFile(VocaloidXmlFile container)
    {
        _container = container;
        _root = container.Document.Root
            ?? throw new InvalidDataException("The VOCALOID project XML has no root element.");
        _ns = _root.Name.Namespace;

        _variant = _root.Name.LocalName.ToLowerInvariant() switch
        {
            "vsq3" => VocaloidVariant.VsQ3,
            "vsq4" => VocaloidVariant.VsQ4,
            "vsq" => VocaloidVariant.VsQ2Xml,
            var name => throw new InvalidDataException($"Unsupported VOCALOID XML root '{name}'.")
        };

        var masterTrack = _root.Elements().FirstOrDefault(e => Is(e, "masterTrack"))
            ?? throw new InvalidDataException("The VOCALOID project has no masterTrack (tempo and time signature).");

        int resolution = (int)(Long(masterTrack, "resolution") ?? 480);
        if (resolution <= 0)
        {
            throw new InvalidDataException("The VOCALOID project has an invalid tick resolution.");
        }

        Resolution = resolution;
        Song = new Song();
        ReadTimeAxis(masterTrack);
        ReadTracks();
    }

    public Song Song { get; }

    public string? FilePath { get; private set; }

    public string FileName => string.IsNullOrEmpty(FilePath) ? "Untitled" + FileExtension : Path.GetFileName(FilePath);

    public string FileExtension => _variant == VocaloidVariant.VsQ2Xml ? ".vsq" : ".vsqx";

    public int Resolution { get; }

    public VocaloidVariant Variant => _variant;

    public ProjectFormat Format => _variant switch
    {
        VocaloidVariant.VsQ3 => ProjectFormat.VocaloidVsq3,
        VocaloidVariant.VsQ4 => ProjectFormat.VocaloidVsq4,
        _ => ProjectFormat.VocaloidVsq
    };

    public static VocaloidProjectFile Load(string path)
    {
        var container = VocaloidXmlFile.Load(path);
        var project = new VocaloidProjectFile(container) { FilePath = path };
        return project;
    }

    public void Save(string? path = null)
    {
        string target = path ?? FilePath ?? throw new InvalidOperationException("No file path to save to.");
        ApplySong();
        _container.Save(target);
        FilePath = target;
    }

    public long TicksToBlicks(long ticks) =>
        (long)Math.Round(ticks * (TempoMap.BlicksPerQuarter / Resolution), MidpointRounding.AwayFromZero);

    public long BlicksToTicks(long blicks) =>
        (long)Math.Round(blicks * (Resolution / TempoMap.BlicksPerQuarter), MidpointRounding.AwayFromZero);

    private void ReadTimeAxis(XElement masterTrack)
    {
        var tempos = new List<TempoPoint>();
        foreach (var tempo in masterTrack.Elements().Where(e => Is(e, "tempo")))
        {
            double position = Long(tempo, "posTick", "t", "pos") ?? 0;
            double raw = Number(tempo, "bpm", "v") ?? 12000;
            double bpm = raw >= 1000 ? raw / 100.0 : raw;
            if (bpm > 0)
            {
                tempos.Add(new TempoPoint(TicksToBlicks((long)position), bpm));
            }
        }

        Song.Tempo = new TempoMap(tempos);

        foreach (var timeSig in masterTrack.Elements().Where(e => Is(e, "timeSig")))
        {
            int bar = (int)(Long(timeSig, "posMes", "m", "pos") ?? 0);
            int numerator = Math.Max(1, (int)(Long(timeSig, "nume", "nu") ?? 4));
            int denominator = Math.Max(1, (int)(Long(timeSig, "denomi", "de") ?? 4));
            Song.TimeSignatures.Add(new TimeSignature(bar, numerator, denominator));
        }

        if (Song.TimeSignatures.Count == 0)
        {
            Song.TimeSignatures.Add(new TimeSignature(0, 4, 4));
        }
    }

    private void ReadTracks()
    {
        var trackNodes = _root.Elements().Where(e => Is(e, "vsTrack")).ToList();
        if (trackNodes.Count == 0)
        {
            trackNodes = _root.Descendants().Where(e => Is(e, "vsTrack")).ToList();
        }

        string[] palette = { "#4CC2FF", "#B180FF", "#FF8A65", "#66BB6A", "#FFCA28", "#EC407A" };
        int index = 0;

        foreach (var trackNode in trackNodes)
        {
            var track = new SongTrack
            {
                Name = Text(trackNode, "trackName", "name") ?? $"Track {index + 1}",
                Color = palette[index % palette.Length],
                DisplayOrder = index
            };

            var binding = new VocaloidTrackBinding { Track = trackNode };
            var parts = trackNode.Elements().Where(e => PartNames.Any(name => Is(e, name))).ToList();
            var curve = new List<CurvePoint>();

            foreach (var part in parts)
            {
                long partStart = Long(part, "posTick", "t", "pos") ?? 0;
                if (binding.PrimaryPart is null)
                {
                    binding.PrimaryPart = part;
                    binding.PrimaryPartStartTicks = partStart;
                }

                ReadNotes(part, track, partStart);
                ReadPitchControls(part, partStart, curve);
            }

            if (curve.Count >= 2)
            {
                track.GroupPitchDelta = new PitchCurve(curve.OrderBy(p => p.PositionBlicks));
            }

            track.VocaloidBinding = binding;
            Song.Tracks.Add(track);
            index++;
        }

        if (Song.Tracks.Count == 0)
        {
            Song.Tracks.Add(new SongTrack { Name = "Track 1" });
        }
    }

    private void ReadNotes(XElement part, SongTrack track, long partStart)
    {
        foreach (var note in part.Elements().Where(e => Is(e, "note")))
        {
            long position = Long(note, "posTick", "t", "pos") ?? 0;
            long duration = Long(note, "durTick", "dur", "duration") ?? 0;
            if (duration <= 0)
            {
                continue;
            }

            int pitch = (int)Math.Clamp(Long(note, "noteNum", "n", "pitch") ?? 60, 0, 127);
            string lyric = Text(note, "lyric", "y") ?? "a";

            if (!_managedNotes.TryGetValue(part, out var managed))
            {
                managed = new List<XElement>();
                _managedNotes[part] = managed;
            }

            managed.Add(note);

            track.Notes.Add(new Note
            {
                Start = TicksToBlicks(partStart + position),
                Duration = Math.Max(1, TicksToBlicks(duration)),
                Pitch = pitch,
                Lyric = lyric,
                VocaloidBinding = new VocaloidNoteBinding
                {
                    Note = note,
                    Part = part,
                    PartStartTicks = partStart
                }
            });
        }
    }

    private void ReadPitchControls(XElement part, long partStart, List<CurvePoint> points)
    {
        var sensitivity = new List<(long Tick, int Value)>();
        var bends = new List<(long Tick, int Value)>();

        foreach (var control in part.Elements().Where(e => Is(e, "mCtrl") || Is(e, "cc")))
        {
            var valueElement = control.Elements().FirstOrDefault(e => Is(e, "attr") || Is(e, "v"));
            if (valueElement is null)
            {
                continue;
            }

            string id = (valueElement.Attribute("id")?.Value ?? string.Empty).Trim().ToUpperInvariant();
            long pos = Long(control, "posTick", "t", "pos") ?? 0;
            int value = (int)(Number(valueElement) ?? 0);

            if (id is "PBS" or "S")
            {
                sensitivity.Add((pos, value));
            }
            else if (id is "PIT" or "P")
            {
                bends.Add((pos, value));
            }
        }

        // The older XML .vsq stores pitch bend as BP points.
        int defaultSensitivity = (int)(Long(part, "pitchBendSens", "PBS", "pitchBendSensitivity") ?? 2);
        if (defaultSensitivity <= 0)
        {
            defaultSensitivity = 2;
        }

        foreach (var pitchBend in part.Elements().Where(e => Is(e, "pitchBend")))
        {
            foreach (var point in pitchBend.Elements().Where(e => Is(e, "BP")))
            {
                long pos = Long(point, "pos", "posTick", "t") ?? 0;
                int value = (int)(Long(point, "val", "value") ?? 0);
                bends.Add((pos, value));
            }
        }

        sensitivity.Sort((a, b) => a.Tick.CompareTo(b.Tick));
        bends.Sort((a, b) => a.Tick.CompareTo(b.Tick));

        foreach (var bend in bends)
        {
            int range = defaultSensitivity;
            foreach (var item in sensitivity)
            {
                if (item.Tick <= bend.Tick)
                {
                    range = item.Value;
                }
                else
                {
                    break;
                }
            }

            if (range <= 0)
            {
                continue;
            }

            double cents = bend.Value / 8192.0 * range * 100.0;
            points.Add(new CurvePoint(TicksToBlicks(partStart + bend.Tick), cents));
        }
    }

    private void ApplySong()
    {
        foreach (var track in Song.Tracks)
        {
            var trackBinding = track.VocaloidBinding;
            if (trackBinding is null)
            {
                continue;
            }

            var groups = new Dictionary<XElement, List<Note>>();
            foreach (var note in track.Notes.OrderBy(n => n.Start))
            {
                XElement part;
                if (note.VocaloidBinding is not null)
                {
                    part = note.VocaloidBinding.Part;
                }
                else
                {
                    part = EnsurePrimaryPart(track, trackBinding);
                }

                if (!groups.TryGetValue(part, out var list))
                {
                    list = new List<Note>();
                    groups[part] = list;
                }

                list.Add(note);
            }

            foreach (var (part, notes) in groups)
            {
                WritePart(part, notes);
            }
        }
    }

    private void WritePart(XElement part, List<Note> notes)
    {
        long oldStart = Long(part, "posTick", "t", "pos") ?? 0;
        long minTick = notes.Min(n => BlicksToTicks(n.Start));
        long partStart = Math.Max(0, Math.Min(oldStart, minTick));

        SetPartStart(part, partStart);

        var elements = new List<XElement>();
        var elementByNote = new Dictionary<Note, XElement>();
        foreach (var note in notes.OrderBy(n => n.Start))
        {
            var element = BuildNoteElement(note, partStart);
            elements.Add(element);
            elementByNote[note] = element;
        }

        ReplaceNotes(part, elements);
        _managedNotes[part] = elements;

        foreach (var note in notes)
        {
            if (note.VocaloidBinding is null)
            {
                note.VocaloidBinding = new VocaloidNoteBinding
                {
                    Note = elementByNote[note],
                    Part = part,
                    PartStartTicks = partStart
                };
            }
            else
            {
                note.VocaloidBinding.PartStartTicks = partStart;
            }

            note.VocaloidBinding.Note = elementByNote[note];
        }

        long maxEnd = notes.Max(n => BlicksToTicks(n.End));
        long playTime = maxEnd - partStart;
        var playTimeElement = part.Elements().FirstOrDefault(e => Is(e, "playTime"));
        if (playTimeElement is null)
        {
            part.Add(new XElement(_ns + "playTime", playTime));
        }
        else if (ParseLong(playTimeElement.Value) is { } existing && playTime > existing)
        {
            playTimeElement.Value = playTime.ToString(CultureInfo.InvariantCulture);
        }
    }

    private long SetPartStart(XElement part, long ticks)
    {
        string canonical = _variant == VocaloidVariant.VsQ4 ? "t" : "posTick";
        var element = part.Elements().FirstOrDefault(e => Is(e, "posTick") || Is(e, "t") || Is(e, "pos"));
        if (element is null)
        {
            part.AddFirst(new XElement(_ns + canonical, ticks.ToString(CultureInfo.InvariantCulture)));
        }
        else
        {
            element.Value = ticks.ToString(CultureInfo.InvariantCulture);
        }

        return ticks;
    }

    private void ReplaceNotes(XElement part, List<XElement> notes)
    {
        var existing = _managedNotes.TryGetValue(part, out var managed)
            ? managed.Where(e => e.Parent == part).ToList()
            : new List<XElement>();

        var nodesBefore = part.Nodes().ToList();
        int insertIndex = existing.Count > 0
            ? existing.Select(e => nodesBefore.IndexOf(e)).Where(i => i >= 0).DefaultIfEmpty(-1).Min()
            : -1;

        foreach (var element in existing)
        {
            element.Remove();
        }

        if (insertIndex >= 0)
        {
            var reference = part.Nodes().ElementAtOrDefault(insertIndex);
            if (reference is not null)
            {
                foreach (var note in notes)
                {
                    reference.AddBeforeSelf(note);
                }

                return;
            }
        }

        var control = part.Elements().FirstOrDefault(e =>
            Is(e, "singer") || Is(e, "mCtrl") || Is(e, "cc") || Is(e, "pStyle") || Is(e, "noteStyle"));
        if (control is not null)
        {
            foreach (var note in notes)
            {
                control.AddBeforeSelf(note);
            }
        }
        else
        {
            part.Add(notes);
        }
    }

    private XElement BuildNoteElement(Note note, long partStart)
    {
        XElement element = note.VocaloidBinding is not null
            ? new XElement(note.VocaloidBinding.Note)
            : CreateNoteElement();

        long position = Math.Max(0, BlicksToTicks(note.Start) - partStart);
        long duration = Math.Max(1, BlicksToTicks(note.Duration));

        SetField(element, new[] { "posTick", "t", "pos" }, PositionName, position);
        SetField(element, new[] { "durTick", "dur", "duration" }, DurationName, duration);
        SetField(element, new[] { "noteNum", "n", "pitch" }, PitchName, note.Pitch);
        SetField(element, new[] { "lyric", "y" }, LyricName, note.Lyric);
        return element;
    }

    private XElement CreateNoteElement()
    {
        var note = new XElement(_ns + "note",
            new XElement(_ns + PositionName, "0"),
            new XElement(_ns + DurationName, "0"),
            new XElement(_ns + PitchName, "60"),
            new XElement(_ns + VelocityName, "64"),
            new XElement(_ns + LyricName, "a"),
            new XElement(_ns + PhonemeName, ""));

        return note;
    }

    private string PositionName => _variant == VocaloidVariant.VsQ4 ? "t" : "posTick";

    private string DurationName => _variant == VocaloidVariant.VsQ4 ? "dur" : "durTick";

    private string PitchName => _variant == VocaloidVariant.VsQ4 ? "n" : "noteNum";

    private string LyricName => _variant == VocaloidVariant.VsQ4 ? "y" : "lyric";

    private string VelocityName => _variant == VocaloidVariant.VsQ4 ? "v" : "velocity";

    private string PhonemeName => _variant == VocaloidVariant.VsQ3 ? "phnms" : _variant == VocaloidVariant.VsQ4 ? "p" : "phn";

    private XElement EnsurePrimaryPart(SongTrack track, VocaloidTrackBinding binding)
    {
        if (binding.PrimaryPart is not null)
        {
            return binding.PrimaryPart;
        }

        string partName = _variant == VocaloidVariant.VsQ4 ? "vsPart" : "musicalPart";
        var part = new XElement(_ns + partName,
            new XElement(_ns + PositionName, "0"),
            new XElement(_ns + "playTime", "0"),
            new XElement(_ns + (_variant == VocaloidVariant.VsQ4 ? "name" : "partName"), track.Name),
            new XElement(_ns + "comment", ""));

        binding.Track.Add(part);
        binding.PrimaryPart = part;
        binding.PrimaryPartStartTicks = 0;
        return part;
    }

    private static void SetField(XElement element, string[] aliases, string canonical, object value)
    {
        string text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        var existing = element.Elements().FirstOrDefault(e => aliases.Any(a => Is(e, a)));
        if (existing is not null)
        {
            existing.Value = text;
        }
        else
        {
            element.Add(new XElement(element.Name.Namespace + canonical, text));
        }
    }

    private static bool Is(XElement element, string name) =>
        string.Equals(element.Name.LocalName, name, StringComparison.OrdinalIgnoreCase);

    private static XElement? Child(XElement parent, params string[] names) =>
        parent.Elements().FirstOrDefault(e => names.Any(n => Is(e, n)));

    private static long? Long(XElement parent, params string[] names)
    {
        var child = Child(parent, names);
        return child is null ? null : ParseLong(child.Value);
    }

    private static double? Number(XElement element, params string[] names)
    {
        var child = names.Length == 0 ? element : Child(element, names);
        return child is null ? null : ParseDouble(child.Value);
    }

    private static string? Text(XElement parent, params string[] names) => Child(parent, names)?.Value.Trim();

    private static long? ParseLong(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return long.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long value)
            ? value
            : null;
    }

    private static double? ParseDouble(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            ? value
            : null;
    }
}
