using System.Buffers.Binary;
using System.Text.Json.Nodes;
using VokalEdit.Core.Model;
using VokalEdit.Core.Projects;
using ZstdSharp;

namespace VokalEdit.Tests;

public class RealContainersTests : IDisposable
{
    private const long Q = TestConstants.Quarter;
    private readonly string _directory;

    public RealContainersTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "vokaledit-real-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void VoiSona_juce_value_tree_is_detected_read_and_saved()
    {
        string path = Path.Combine(_directory, "real.tssprj");
        File.WriteAllBytes(path, BuildVoiSona());
        Assert.Equal(ProjectFormat.VoiSonaTssprj, ProjectFileIO.DetectFormat(path));

        var project = Assert.IsType<VoiSonaValueTreeProjectFile>(ProjectFileIO.Load(path));
        Assert.Contains("JUCE ValueTree", project.Shape);
        Assert.Equal(960, project.Resolution);
        Assert.False(project.ResolutionWasDeclared);
        Assert.Equal("1.9.2.0", project.DeclaredVersion);
        Assert.Equal(120, project.Song.TempoBpm, 3);
        Assert.Equal(3, project.Song.BeatsPerMeasure);
        var track = Assert.Single(project.Song.Tracks);
        Assert.Equal("Lead", track.Name);
        Assert.Equal("Sato", track.Singer);
        Assert.Equal(2, track.Notes.Count);
        Assert.Equal(Q, track.Notes[0].Start);
        Assert.Equal(60, track.Notes[0].Pitch);
        Assert.Equal("la", track.Notes[0].Lyric);

        track.Notes[0].Lyric = "edited";
        track.Notes[0].Pitch = 64;
        track.Notes.Add(new Note { Start = 3 * Q, Duration = Q, Pitch = 67, Lyric = "new" });
        project.Save();

        var reloaded = VoiSonaValueTreeProjectFile.Load(path);
        Assert.Equal(3, reloaded.Song.Tracks[0].Notes.Count);
        Assert.Equal("edited", reloaded.Song.Tracks[0].Notes.Single(n => n.Pitch == 64).Lyric);
        Assert.Equal(3 * Q, reloaded.Song.Tracks[0].Notes.Single(n => n.Pitch == 67).Start);

        var tree = JuceValueTree.Read(File.ReadAllBytes(path));
        Assert.Equal("keep", tree.Text("UnknownRootText"));
        Assert.Equal(77, tree.Child("Tracks")!.Child("Track")!.Int("UnknownTrack"));
        var plugin = tree.Child("Tracks")!.Child("Track")!.Property("PluginData")!.Value as JuceBinaryValue;
        var state = JuceValueTree.Read(plugin!.Data);
        Assert.Equal("keep", state.Text("UnknownStateText"));
        Assert.Equal("loaded", state.ChildrenNamed("Song").First().ChildrenNamed("Score").First()
            .ChildrenNamed("Note").First().Text("UnknownNoteText"));
    }

    [Fact]
    public void VoiSona_unchanged_save_is_byte_identical()
    {
        string path = Path.Combine(_directory, "same.tssprj");
        byte[] original = BuildVoiSona();
        File.WriteAllBytes(path, original);
        var project = VoiSonaValueTreeProjectFile.Load(path);
        project.Save();
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    [Fact]
    public void Acep2_zstd_cbor_is_detected_read_and_saved()
    {
        string path = Path.Combine(_directory, "real.acep");
        File.WriteAllBytes(path, BuildAcep2());
        Assert.Equal(ProjectFormat.AceAcep, ProjectFileIO.DetectFormat(path));

        var project = Assert.IsType<AceProjectFile>(ProjectFileIO.Load(path));
        Assert.Contains("ACEP2", project.Shape);
        Assert.Equal(480, project.Resolution);
        Assert.False(project.ResolutionWasDeclared);
        Assert.Equal(120, project.Song.TempoBpm, 3);
        var track = Assert.Single(project.Song.Tracks);
        Assert.Equal("Lead", track.Name);
        Assert.Equal("Noa", track.Singer);
        Assert.Equal(2, track.Notes.Count);
        Assert.Equal(60, track.Notes[0].Pitch);
        Assert.Equal("la", track.Notes[0].Lyric);

        track.Notes[0].Lyric = "edited";
        track.Notes[0].Pitch = 64;
        track.Notes.Add(new Note { Start = 3 * Q, Duration = Q, Pitch = 67, Lyric = "new" });
        project.Save();

        var reloaded = AceProjectFile.Load(path);
        Assert.Equal(3, reloaded.Song.Tracks[0].Notes.Count);
        Assert.Equal("edited", reloaded.Song.Tracks[0].Notes.Single(n => n.Pitch == 64).Lyric);
        Assert.Equal(3 * Q, reloaded.Song.Tracks[0].Notes.Single(n => n.Pitch == 67).Start);

        var root = ReadAcep2Payload(path);
        Assert.True(root["extraInfo"]!["keepRoot"]!.GetValue<bool>());
        Assert.Equal("keep", root["tracks"]![0]!["unknownTrack"]!.GetValue<string>());
        Assert.Equal("keep", root["tracks"]![0]!["patterns"]![0]!["unknownPattern"]!.GetValue<string>());
        Assert.Equal(new byte[] { 1, 2, 3, 4 },
            Convert.FromBase64String(root["unknownBytes"]!["$vokal_cbor_bytes"]!.GetValue<string>()));
        Assert.Equal("keep", root["tracks"]![0]!["patterns"]![0]!["notes"]![0]!["unknownNote"]!.GetValue<string>());
    }

    [Fact]
    public void Acep2_unchanged_save_is_byte_identical()
    {
        string path = Path.Combine(_directory, "same.acep");
        byte[] original = BuildAcep2();
        File.WriteAllBytes(path, original);
        var project = AceProjectFile.Load(path);
        project.Save();
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    [Fact]
    public void Corrupt_real_containers_stop_before_writing()
    {
        string voisona = Path.Combine(_directory, "broken.tssprj");
        byte[] tree = BuildVoiSona();
        File.WriteAllBytes(voisona, tree[..(tree.Length / 2)]);
        byte[] beforeTree = File.ReadAllBytes(voisona);
        Assert.Throws<InvalidDataException>(() => ProjectFileIO.Load(voisona));
        Assert.Equal(beforeTree, File.ReadAllBytes(voisona));

        string acep = Path.Combine(_directory, "broken.acep");
        byte[] acepBytes = BuildAcep2();
        File.WriteAllBytes(acep, acepBytes[..(acepBytes.Length / 2)]);
        byte[] beforeAcep = File.ReadAllBytes(acep);
        Assert.Throws<InvalidDataException>(() => ProjectFileIO.Load(acep));
        Assert.Equal(beforeAcep, File.ReadAllBytes(acep));
    }

    private static byte[] BuildVoiSona()
    {
        var root = new JuceNode("TSSolution");
        root.Set("VersionOfAppFileSaved", new JuceStringValue("1.9.2.0"));
        root.Set("UnknownRootText", new JuceStringValue("keep"));
        var tracks = new JuceNode("Tracks");
        var track = new JuceNode("Track");
        track.Set("Name", new JuceStringValue("Lead"));
        track.Set("Type", new JuceIntValue(0));
        track.Set("UnknownTrack", new JuceIntValue(77));

        var state = new JuceNode("StateInformation");
        state.Set("UnknownStateText", new JuceStringValue("keep"));
        var voice = new JuceNode("VoiceInformation");
        voice.Set("CharacterName", new JuceStringValue("Sato"));
        state.Children.Add(voice);
        var song = new JuceNode("Song");

        var tempo = new JuceNode("Tempo");
        var sound = new JuceNode("Sound");
        sound.Set("Clock", new JuceIntValue(0));
        sound.Set("Tempo", new JuceDoubleValue(120));
        tempo.Children.Add(sound);
        song.Children.Add(tempo);

        var beat = new JuceNode("Beat");
        var time = new JuceNode("Time");
        time.Set("Clock", new JuceIntValue(0));
        time.Set("Beats", new JuceIntValue(3));
        time.Set("BeatType", new JuceIntValue(4));
        beat.Children.Add(time);
        song.Children.Add(beat);

        var score = new JuceNode("Score");
        score.Children.Add(NoteNode(960, 960, 60, "la", "loaded"));
        score.Children.Add(NoteNode(1920, 960, 62, "li", "second"));
        song.Children.Add(score);
        state.Children.Add(song);

        track.Set("PluginData", new JuceBinaryValue(JuceValueTree.Write(state)));
        tracks.Children.Add(track);
        root.Children.Add(tracks);
        root.Children.Add(new JuceNode("UnknownRootChild"));
        return JuceValueTree.Write(root);
    }

    private static JuceNode NoteNode(int clock, int duration, int pitch, string lyric, string unknown)
    {
        var note = new JuceNode("Note");
        note.Set("Clock", new JuceIntValue(clock));
        note.Set("Duration", new JuceIntValue(duration));
        note.Set("PitchStep", new JuceIntValue(pitch % 12));
        note.Set("PitchOctave", new JuceIntValue(pitch / 12 - 1));
        note.Set("Lyric", new JuceStringValue(lyric));
        note.Set("UnknownNoteText", new JuceStringValue(unknown));
        return note;
    }

    private static byte[] BuildAcep2()
    {
        var note1 = new JsonObject
        {
            ["pos"] = 0,
            ["dur"] = 480,
            ["pitch"] = 60,
            ["lyric"] = "la",
            ["unknownNote"] = "keep"
        };
        var note2 = new JsonObject
        {
            ["pos"] = 480,
            ["dur"] = 480,
            ["pitch"] = 62,
            ["lyric"] = "li"
        };
        var pattern = new JsonObject
        {
            ["name"] = "Verse",
            ["pos"] = 0,
            ["dur"] = 1920,
            ["clipPos"] = 0,
            ["clipDur"] = 1920,
            ["notes"] = new JsonArray(note1, note2),
            ["unknownPattern"] = "keep",
            ["parameters"] = new JsonObject
            {
                ["pitchDelta"] = new JsonArray()
            }
        };
        var track = new JsonObject
        {
            ["type"] = "sing",
            ["name"] = "Lead",
            ["unknownTrack"] = "keep",
            ["singers"] = new JsonArray(new JsonObject
            {
                ["singer"] = new JsonObject
                {
                    ["name"] = "Noa",
                    ["id"] = 1
                }
            }),
            ["patterns"] = new JsonArray(pattern)
        };
        var root = new JsonObject
        {
            ["version"] = 9,
            ["versionRevision"] = 0,
            ["beatsPerBar"] = 4,
            ["extraInfo"] = new JsonObject { ["keepRoot"] = true },
            ["unknownBytes"] = new JsonObject
            {
                ["$vokal_cbor_bytes"] = Convert.ToBase64String(new byte[] { 1, 2, 3, 4 })
            },
            ["tempos"] = new JsonArray(new JsonObject
            {
                ["bpm"] = 120.0,
                ["position"] = 0
            }),
            ["timeSignatures"] = new JsonArray(new JsonObject
            {
                ["barPos"] = 0,
                ["numerator"] = 4,
                ["denominator"] = 4
            }),
            ["tracks"] = new JsonArray(track)
        };

        byte[] cbor = CborJson.Write(root);
        byte[] compressed;
        using (var compressor = new Compressor(3))
        {
            compressed = compressor.Wrap(cbor).ToArray();
        }

        var header = new byte[192];
        "ACEP2"u8.CopyTo(header);
        header[5] = 1;
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(8), 192);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(16), (ulong)compressed.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(24), (ulong)cbor.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(32), 138);
        header[172] = 1;
        var output = new byte[header.Length + compressed.Length];
        header.CopyTo(output, 0);
        compressed.CopyTo(output, header.Length);
        return output;
    }

    private static JsonObject ReadAcep2Payload(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        int offset = (int)BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(8));
        int size = (int)BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(16));
        using var decompressor = new Decompressor();
        byte[] raw = decompressor.Unwrap(bytes.AsSpan(offset, size)).ToArray();
        Assert.True(CborJson.TryRead(raw, out var root));
        return root;
    }
}
