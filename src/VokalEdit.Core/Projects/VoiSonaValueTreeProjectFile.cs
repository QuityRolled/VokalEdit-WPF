using VokalEdit.Core.Model;

namespace VokalEdit.Core.Projects;

/// <summary>
/// Real VoiSona .tssprj/.tssln project: a JUCE ValueTree binary stream with a
/// TSSolution root. Track plugin state is a BINARY property containing a second
/// StateInformation ValueTree. The reader follows LibreSVIP's tssln plugin and
/// JUCE's ValueTree::writeToStream. Only note properties are changed on save.
/// </summary>
public sealed class VoiSonaValueTreeProjectFile : IEditorProject
{
    public const int TicksPerQuarter = 960;

    private readonly JuceNode _root;
    private readonly byte[] _originalBytes;
    private readonly byte[] _trailing;
    private readonly List<VoiSonaTreeTrack> _tracks = new();
    private readonly Dictionary<Note, VoiSonaTreeNoteBinding> _bindings = new();

    private VoiSonaValueTreeProjectFile(
        Song song,
        string path,
        JuceNode root,
        byte[] originalBytes,
        byte[] trailing,
        string version)
    {
        Song = song;
        FilePath = path;
        FileName = Path.GetFileName(path);
        FileExtension = Path.GetExtension(path).ToLowerInvariant();
        _root = root;
        _originalBytes = originalBytes;
        _trailing = trailing;
        DeclaredVersion = version;
    }

    public Song Song { get; }
    public string? FilePath { get; private set; }
    public string FileName { get; private set; }
    public string FileExtension { get; private set; }
    public string DeclaredVersion { get; }
    public int Resolution => TicksPerQuarter;
    public bool ResolutionWasDeclared => false;
    public string Shape => "JUCE ValueTree binary with a TSSolution root";

    public static bool Detect(byte[] bytes)
    {
        return bytes.Length >= 11 &&
               bytes.AsSpan(0, 10).SequenceEqual("TSSolution"u8) &&
               bytes[10] == 0;
    }

    public static bool IsBinaryFile(string path)
    {
        using var stream = File.OpenRead(path);
        Span<byte> head = stackalloc byte[11];
        int read = stream.Read(head);
        return read == 11 && head[..10].SequenceEqual("TSSolution"u8) && head[10] == 0;
    }

    public static VoiSonaValueTreeProjectFile Load(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        if (!Detect(bytes))
        {
            throw new InvalidDataException(
                "This is not a readable VoiSona JUCE ValueTree project. The file was not changed.");
        }

        JuceNode root;
        byte[] trailing;
        try
        {
            root = JuceValueTree.Read(bytes, out trailing);
        }
        catch (InvalidDataException error)
        {
            throw new InvalidDataException(
                "This VoiSona JUCE ValueTree is truncated or invalid. The file was not changed.", error);
        }

        if (root.Name != "TSSolution")
        {
            throw new InvalidDataException(
                "This VoiSona tree has no TSSolution root. The file was not changed.");
        }

        var song = new Song();
        var tempos = new List<TempoPoint>();
        var signatures = new List<TimeSignature>();
        var tracks = new List<VoiSonaTreeTrack>();
        var bindings = new Dictionary<Note, VoiSonaTreeNoteBinding>();

        foreach (var tracksNode in root.ChildrenNamed("Tracks"))
        {
            foreach (var trackNode in tracksNode.ChildrenNamed("Track"))
            {
                int? type = trackNode.Int("Type");
                if (type is 2)
                {
                    continue;
                }

                var pluginProperty = trackNode.Property("PluginData");
                if (pluginProperty?.Value is not JuceBinaryValue pluginBinary)
                {
                    continue;
                }

                JuceNode state;
                try
                {
                    state = JuceValueTree.Read(pluginBinary.Data, out var pluginTrailing);
                    if (pluginTrailing.Length != 0)
                    {
                        throw new InvalidDataException(
                            "A VoiSona track plugin block has trailing bytes. The file was not changed.");
                    }
                }
                catch (InvalidDataException)
                {
                    throw new InvalidDataException(
                        "A VoiSona track plugin block cannot be read. The file was not changed.");
                }

                if (state.Name != "StateInformation")
                {
                    throw new InvalidDataException(
                        "A VoiSona track has no StateInformation block. The file was not changed.");
                }

                var songTrack = new SongTrack
                {
                    Name = trackNode.Text("Name") ?? $"Track {song.Tracks.Count + 1}",
                    Singer = ReadSinger(state),
                    DisplayOrder = song.Tracks.Count
                };
                var track = new VoiSonaTreeTrack
                {
                    Node = trackNode,
                    State = state,
                    Plugin = pluginBinary,
                    Song = songTrack
                };

                foreach (var songNode in state.ChildrenNamed("Song"))
                {
                    ReadTiming(songNode, tempos, signatures);
                    foreach (var score in songNode.ChildrenNamed("Score"))
                    {
                        track.NoteParents.Add(score);
                        foreach (var noteNode in score.ChildrenNamed("Note"))
                        {
                            var note = ReadNote(noteNode);
                            var binding = new VoiSonaTreeNoteBinding
                            {
                                Node = noteNode,
                                Parent = score,
                                Track = track,
                                Note = note,
                                OriginalStart = note.Start,
                                OriginalDuration = note.Duration,
                                OriginalPitch = note.Pitch,
                                OriginalLyric = note.Lyric
                            };
                            songTrack.Notes.Add(note);
                            bindings[note] = binding;
                        }
                    }
                }

                tracks.Add(track);
                song.Tracks.Add(songTrack);
            }
        }

        if (tracks.Count == 0)
        {
            throw new InvalidDataException(
                "This VoiSona project has no readable singing track. The file was not changed.");
        }

        song.Tempo = new TempoMap(tempos
            .GroupBy(t => t.PositionBlicks)
            .Select(g => g.First()));
        if (signatures.Count == 0)
        {
            signatures.Add(new TimeSignature(0, 4, 4));
        }

        song.TimeSignatures.AddRange(signatures
            .GroupBy(s => s.MeasureIndex)
            .Select(g => g.First())
            .OrderBy(s => s.MeasureIndex));

        var result = new VoiSonaValueTreeProjectFile(
            song, path, root, bytes, trailing,
            root.Text("VersionOfAppFileSaved") ?? "unknown");
        result._tracks.AddRange(tracks);
        foreach (var pair in bindings)
        {
            result._bindings[pair.Key] = pair.Value;
        }

        return result;
    }

    private static string? ReadSinger(JuceNode state)
    {
        foreach (var voice in state.ChildrenNamed("VoiceInformation"))
        {
            string? name = voice.Text("CharacterName");
            if (!string.IsNullOrWhiteSpace(name))
            {
                return name;
            }
        }

        return null;
    }

    private static void ReadTiming(
        JuceNode song,
        List<TempoPoint> tempos,
        List<TimeSignature> signatures)
    {
        foreach (var tempo in song.ChildrenNamed("Tempo"))
        {
            foreach (var sound in tempo.ChildrenNamed("Sound"))
            {
                long? clock = sound.Int("Clock");
                double? bpm = sound.Double("Tempo");
                if (clock is null || bpm is not > 0)
                {
                    throw new InvalidDataException(
                        "A VoiSona tempo event is incomplete. The file was not changed.");
                }

                tempos.Add(new TempoPoint(ClockToBlicks(clock.Value), bpm.Value));
            }
        }

        int measure = 0;
        long previousClock = 0;
        int previousBeats = 4;
        int previousBeatType = 4;
        bool first = true;
        foreach (var beat in song.ChildrenNamed("Beat"))
        {
            foreach (var time in beat.ChildrenNamed("Time"))
            {
                long? clock = time.Int("Clock");
                int? beats = time.Int("Beats");
                int? beatType = time.Int("BeatType");
                if (clock is null || beats is null || beatType is null ||
                    beats <= 0 || beatType <= 0)
                {
                    throw new InvalidDataException(
                        "A VoiSona time-signature event is incomplete. The file was not changed.");
                }

                if (!first && clock.Value > previousClock)
                {
                    double barTicks = 4.0 * TicksPerQuarter * previousBeats / previousBeatType;
                    measure += (int)Math.Round((clock.Value - previousClock) / barTicks,
                        MidpointRounding.AwayFromZero);
                }

                signatures.Add(new TimeSignature(measure, beats.Value, beatType.Value));
                previousClock = clock.Value;
                previousBeats = beats.Value;
                previousBeatType = beatType.Value;
                first = false;
            }
        }
    }

    private static Note ReadNote(JuceNode node)
    {
        long? clock = node.Int("Clock");
        long? duration = node.Int("Duration");
        int? step = node.Int("PitchStep");
        int? octave = node.Int("PitchOctave");
        string? lyric = node.Text("Lyric");
        if (clock is null || duration is null || step is null || octave is null || lyric is null)
        {
            throw new InvalidDataException(
                "A VoiSona note is missing Clock, Duration, pitch or Lyric. The file was not changed.");
        }

        return new Note
        {
            Start = ClockToBlicks(clock.Value),
            Duration = Math.Max(1, ClockToBlicks(duration.Value)),
            Pitch = Math.Clamp((octave.Value + 1) * 12 + step.Value, 0, 127),
            Lyric = lyric
        };
    }

    public void Save(string? path = null)
    {
        string target = path ?? FilePath ??
            throw new InvalidOperationException("The project has no file path.");

        if (!HasNoteChanges())
        {
            File.WriteAllBytes(target, _originalBytes);
        }
        else
        {
            ApplyNotes();
            byte[] tree = JuceValueTree.Write(_root);
            var output = new byte[tree.Length + _trailing.Length];
            tree.CopyTo(output, 0);
            _trailing.CopyTo(output, tree.Length);
            File.WriteAllBytes(target, output);
        }

        FilePath = target;
        FileName = Path.GetFileName(target);
        FileExtension = Path.GetExtension(target).ToLowerInvariant();
    }

    private bool HasNoteChanges()
    {
        foreach (var track in _tracks)
        {
            var trackBindings = _bindings
                .Where(pair => ReferenceEquals(pair.Value.Track, track))
                .ToList();
            if (trackBindings.Count != track.Song.Notes.Count)
            {
                return true;
            }

            foreach (var pair in trackBindings)
            {
                if (!track.Song.Notes.Contains(pair.Key) ||
                    pair.Key.Start != pair.Value.OriginalStart ||
                    pair.Key.Duration != pair.Value.OriginalDuration ||
                    pair.Key.Pitch != pair.Value.OriginalPitch ||
                    !string.Equals(pair.Key.Lyric, pair.Value.OriginalLyric, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private void ApplyNotes()
    {
        foreach (var track in _tracks)
        {
            bool changed = false;
            var trackBindings = _bindings
                .Where(pair => ReferenceEquals(pair.Value.Track, track))
                .ToList();

            foreach (var pair in trackBindings.Where(pair => !track.Song.Notes.Contains(pair.Key)))
            {
                pair.Value.Parent.Children.Remove(pair.Value.Node);
                _bindings.Remove(pair.Key);
                changed = true;
            }

            var boundNotes = trackBindings.Select(pair => pair.Key).ToHashSet();
            var newNotes = track.Song.Notes.Where(note => !boundNotes.Contains(note)).ToList();
            foreach (var note in newNotes)
            {
                var parent = FirstNoteParent(track);
                var node = CreateNoteNode(track);
                var binding = new VoiSonaTreeNoteBinding
                {
                    Node = node,
                    Parent = parent,
                    Track = track,
                    Note = note,
                    OriginalStart = long.MinValue,
                    OriginalDuration = long.MinValue,
                    OriginalPitch = int.MinValue,
                    OriginalLyric = "\u0000"
                };
                parent.Children.Add(node);
                _bindings[note] = binding;
                changed = true;
            }

            foreach (var pair in _bindings
                         .Where(pair => ReferenceEquals(pair.Value.Track, track)))
            {
                var note = pair.Key;
                var binding = pair.Value;
                if (!track.Song.Notes.Contains(note))
                {
                    continue;
                }

                if (note.Start != binding.OriginalStart ||
                    note.Duration != binding.OriginalDuration ||
                    note.Pitch != binding.OriginalPitch ||
                    !string.Equals(note.Lyric, binding.OriginalLyric, StringComparison.Ordinal))
                {
                    changed = true;
                }

                if (note.Start != binding.OriginalStart)
                {
                    binding.Node.Set("Clock", new JuceIntValue((int)Math.Max(0, BlicksToClock(note.Start))));
                }

                if (note.Duration != binding.OriginalDuration)
                {
                    binding.Node.Set("Duration", new JuceIntValue((int)Math.Max(1, BlicksToClock(note.Duration))));
                }

                if (note.Pitch != binding.OriginalPitch)
                {
                    int pitch = Math.Clamp(note.Pitch, 0, 127);
                    binding.Node.Set("PitchStep", new JuceIntValue(pitch % 12));
                    binding.Node.Set("PitchOctave", new JuceIntValue(pitch / 12 - 1));
                }

                if (!string.Equals(note.Lyric, binding.OriginalLyric, StringComparison.Ordinal))
                {
                    binding.Node.Set("Lyric", new JuceStringValue(note.Lyric));
                }
            }

            if (changed)
            {
                track.Plugin.Data = JuceValueTree.Write(track.State);
            }
        }

        MarkSaved();
    }

    private static JuceNode FirstNoteParent(VoiSonaTreeTrack track)
    {
        if (track.NoteParents.Count > 0)
        {
            return track.NoteParents[0];
        }

        var song = track.State.Child("Song") ?? AddChild(track.State, "Song");
        var score = song.Child("Score") ?? AddChild(song, "Score");
        track.NoteParents.Add(score);
        return score;
    }

    private JuceNode CreateNoteNode(VoiSonaTreeTrack track)
    {
        var model = track.NoteParents
            .SelectMany(parent => parent.ChildrenNamed("Note"))
            .FirstOrDefault();
        if (model is not null)
        {
            return CloneNode(model);
        }

        var node = new JuceNode("Note");
        node.Set("Clock", new JuceIntValue(0));
        node.Set("Duration", new JuceIntValue(0));
        node.Set("PitchStep", new JuceIntValue(0));
        node.Set("PitchOctave", new JuceIntValue(0));
        node.Set("Lyric", new JuceStringValue(string.Empty));
        node.Set("Syllabic", new JuceIntValue(0));
        return node;
    }

    private static JuceNode AddChild(JuceNode parent, string name)
    {
        var node = new JuceNode(name);
        parent.Children.Add(node);
        return node;
    }

    private static JuceNode CloneNode(JuceNode source)
    {
        var copy = new JuceNode(source.Name);
        foreach (var property in source.Properties)
        {
            copy.Properties.Add(new JuceProperty(property.Name, CloneValue(property.Value)));
        }

        foreach (var child in source.Children)
        {
            copy.Children.Add(CloneNode(child));
        }

        return copy;
    }

    private static JuceValue? CloneValue(JuceValue? value)
    {
        return value switch
        {
            null => null,
            JuceIntValue integer => new JuceIntValue(integer.Value),
            JuceLongValue integer => new JuceLongValue(integer.Value),
            JuceDoubleValue real => new JuceDoubleValue(real.Value),
            JuceBoolValue boolean => new JuceBoolValue(boolean.Value),
            JuceStringValue text => new JuceStringValue(text.Value),
            JuceBinaryValue binary => new JuceBinaryValue((byte[])binary.Data.Clone()),
            JuceArrayValue array => CloneArray(array),
            JuceUndefinedValue => new JuceUndefinedValue(),
            _ => throw new InvalidDataException("A VoiSona ValueTree value type is not supported.")
        };
    }

    private static JuceArrayValue CloneArray(JuceArrayValue source)
    {
        var copy = new JuceArrayValue();
        foreach (var item in source.Items)
        {
            copy.Items.Add(CloneValue(item));
        }

        return copy;
    }

    private void MarkSaved()
    {
        foreach (var pair in _bindings)
        {
            pair.Value.OriginalStart = pair.Key.Start;
            pair.Value.OriginalDuration = pair.Key.Duration;
            pair.Value.OriginalPitch = pair.Key.Pitch;
            pair.Value.OriginalLyric = pair.Key.Lyric;
        }
    }

    private static long ClockToBlicks(long clock) =>
        (long)Math.Round(clock * (TempoMap.BlicksPerQuarter / TicksPerQuarter),
            MidpointRounding.AwayFromZero);

    private static long BlicksToClock(long blicks) =>
        (long)Math.Round(blicks * (TicksPerQuarter / TempoMap.BlicksPerQuarter),
            MidpointRounding.AwayFromZero);

    private sealed class VoiSonaTreeTrack
    {
        public required JuceNode Node { get; init; }
        public required JuceNode State { get; init; }
        public required JuceBinaryValue Plugin { get; init; }
        public required SongTrack Song { get; init; }
        public List<JuceNode> NoteParents { get; } = new();
    }

    private sealed class VoiSonaTreeNoteBinding
    {
        public required JuceNode Node { get; init; }
        public required JuceNode Parent { get; init; }
        public required VoiSonaTreeTrack Track { get; init; }
        public required Note Note { get; init; }
        public long OriginalStart { get; set; }
        public long OriginalDuration { get; set; }
        public int OriginalPitch { get; set; }
        public string OriginalLyric { get; set; } = string.Empty;
    }
}
