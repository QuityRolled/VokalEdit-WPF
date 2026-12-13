using System.Formats.Cbor;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using VokalEdit.Core.Model;
using VokalEdit.Core.Projects;

namespace VokalEdit.Tests;

public class SmallFormatsTests : IDisposable
{
    private const long Q = TestConstants.Quarter;
    private readonly string _directory;

    public SmallFormatsTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "vokaledit-small-" + Guid.NewGuid().ToString("N"));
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
    public void TuneLab_json_is_detected_by_content_and_read()
    {
        string path = TestPaths.Sample("TuneLab-Small.tlp");
        Assert.Equal(ProjectFormat.TuneLabTlp, ProjectFileIO.DetectFormat(path));

        var project = Assert.IsType<TuneLabProjectFile>(ProjectFileIO.Load(path));
        Assert.Contains("JSON", project.Shape);
        Assert.Equal("7", project.DeclaredVersion);
        Assert.Equal(480, project.Resolution);
        Assert.False(project.ResolutionWasDeclared);
        Assert.Equal(2, project.Song.Tracks.Count);
        Assert.Equal(96, project.Song.TempoBpm, 3);
        Assert.Equal(3, project.Song.BeatsPerMeasure);

        var lead = project.Song.Tracks[0];
        Assert.Equal("Lead", lead.Name);
        Assert.Equal("Singer-A", lead.Singer);
        Assert.Equal(2, lead.Notes.Count);
        Assert.Equal(Q, lead.Notes[0].Start);
        Assert.Equal(Q, lead.Notes[0].Duration);
        Assert.Equal(60, lead.Notes[0].Pitch);
        Assert.Equal("la", lead.Notes[0].Lyric);
        Assert.Equal(2 * Q, lead.Notes[1].Start);
        Assert.Equal("Singer-B", project.Song.Tracks[1].Singer);
    }

    [Fact]
    public void TuneLab_tlpx_is_detected_as_cbor_and_read()
    {
        string path = TestPaths.Sample("TuneLab-Small.tlpx");
        Assert.Equal(ProjectFormat.TuneLabTlpx, ProjectFileIO.DetectFormat(path));

        var project = Assert.IsType<TuneLabProjectFile>(ProjectFileIO.Load(path));
        Assert.Contains("CBOR", project.Shape);
        Assert.Equal(2, project.Song.Tracks.Count);
        Assert.Equal(2, project.Song.Tracks[0].Notes.Count);
    }

    [Fact]
    public void TuneLab_tlp_save_keeps_unknown_fields_and_order()
    {
        string path = Path.Combine(_directory, "edited.tlp");
        File.Copy(TestPaths.Sample("TuneLab-Small.tlp"), path);
        var before = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        var keys = before.Select(p => p.Key).ToList();

        var project = TuneLabProjectFile.Load(path);
        var lead = project.Song.Tracks[0];
        lead.Notes[0].Pitch = 64;
        lead.Notes[0].Lyric = "new";
        lead.Notes[1].Start = 3 * Q;
        lead.Notes.Add(new Note { Start = 4 * Q, Duration = Q, Pitch = 67, Lyric = "add" });
        project.Save();

        var after = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        Assert.Equal(keys, after.Select(p => p.Key));
        Assert.Equal("keep", after["unknownRoot"]!["order"]![0]!.GetValue<string>());
        Assert.Equal(42, after["unknownRoot"]!["value"]!.GetValue<int>());
        Assert.Equal("keep", after["tracks"]![0]!["unknownTrack"]!.GetValue<string>());
        Assert.Equal(1, after["tracks"]![0]!["parts"]![0]!["unknownPart"]!["x"]!.GetValue<int>());
        Assert.Equal("Singer-A", after["tracks"]![0]!["parts"]![0]!["voice"]!["id"]!.GetValue<string>());
        Assert.Equal("take.wav", after["tracks"]![0]!["parts"]![1]!["path"]!.GetValue<string>());

        var notes = after["tracks"]![0]!["parts"]![0]!["notes"]!.AsArray();
        Assert.Equal(3, notes.Count);
        Assert.Equal("new", notes[0]!["lyric"]!.GetValue<string>());
        Assert.Equal("first", notes[0]!["unknownNote"]!.GetValue<string>());
        Assert.Equal(480, notes[0]!["dur"]!.GetValue<int>());
        Assert.Equal(960, notes[1]!["pos"]!.GetValue<int>());
        Assert.Equal("add", notes[2]!["lyric"]!.GetValue<string>());

        var reloaded = TuneLabProjectFile.Load(path);
        Assert.Equal(3, reloaded.Song.Tracks[0].Notes.Count);
        Assert.Equal(4 * Q, reloaded.Song.Tracks[0].Notes[2].Start);
        Assert.Equal(2, reloaded.Song.Tracks.Count);
    }

    [Fact]
    public void TuneLab_tlpx_save_round_trip_keeps_unknown_fields()
    {
        string path = Path.Combine(_directory, "edited.tlpx");
        File.Copy(TestPaths.Sample("TuneLab-Small.tlpx"), path);

        var project = TuneLabProjectFile.Load(path);
        project.Song.Tracks[0].Notes[0].Pitch = 64;
        project.Song.Tracks[0].Notes[0].Lyric = "cb";
        project.Save();

        var after = ReadCbor(File.ReadAllBytes(path));
        Assert.Equal("keep", after["unknownRoot"]!["order"]![0]!.GetValue<string>());
        Assert.Equal("cb", after["tracks"]![0]!["parts"]![0]!["notes"]![0]!["lyric"]!.GetValue<string>());
        Assert.Equal(64, after["tracks"]![0]!["parts"]![0]!["notes"]![0]!["pitch"]!.GetValue<long>());
        Assert.Equal("keep", after["tracks"]![0]!["unknownTrack"]!.GetValue<string>());

        var reloaded = TuneLabProjectFile.Load(path);
        Assert.Equal(64, reloaded.Song.Tracks[0].Notes[0].Pitch);
        Assert.Equal(2, reloaded.Song.Tracks.Count);
    }

    [Fact]
    public void Cadencii_xvsq_is_read_and_save_keeps_unknown_xml()
    {
        string path = Path.Combine(_directory, "edited.xvsq");
        File.Copy(TestPaths.Sample("Cadencii-Small.xvsq"), path);
        Assert.Equal(ProjectFormat.CadenciiXvsq, ProjectFileIO.DetectFormat(path));

        var project = Assert.IsType<XvsqProjectFile>(ProjectFileIO.Load(path));
        Assert.Contains("XML", project.Shape);
        Assert.Equal(480, project.Resolution);
        Assert.False(project.ResolutionWasDeclared);
        Assert.Equal("UnknownVersion", project.DeclaredVersion);
        Assert.Single(project.Song.Tracks);
        Assert.Equal("Singer-A", project.Song.Tracks[0].Singer);
        Assert.Equal(96, project.Song.TempoBpm, 3);
        Assert.Equal(3, project.Song.BeatsPerMeasure);
        Assert.Equal(Q, project.Song.Tracks[0].Notes[0].Start);
        Assert.Equal("la", project.Song.Tracks[0].Notes[0].Lyric);

        var note = project.Song.Tracks[0].Notes[0];
        note.Pitch = 65;
        note.Lyric = "edited";
        note.Start = 2 * Q;
        project.Song.Tracks[0].Notes.Add(new Note
        {
            Start = 3 * Q,
            Duration = Q,
            Pitch = 67,
            Lyric = "new"
        });
        project.Save();

        var document = XDocument.Load(path, LoadOptions.PreserveWhitespace);
        var root = document.Root!;
        Assert.Equal("keep", root.Attribute("unknownRoot")!.Value);
        Assert.Equal("keep", root.Element("Master")!.Element("UnknownMaster")!.Value);
        Assert.Equal("keep", root.Element("UnknownTail")!.Element("Item")!.Value);
        var track = root.Element("Track")!.Elements("VsqTrack").Last();
        Assert.Equal("keep", track.Element("MetaText")!.Element("Common")!.Element("UnknownCommon")!.Value);
        var notes = track.Element("MetaText")!.Element("Events")!.Element("Events")!
            .Elements("VsqEvent")
            .Where(e => e.Element("ID")?.Element("type")?.Value == "Anote")
            .ToList();
        Assert.Equal(2, notes.Count);
        Assert.Equal("960", notes[0].Element("Clock")!.Value);
        Assert.Equal("65", notes[0].Element("ID")!.Element("Note")!.Value);
        Assert.Equal("edited", notes[0].Element("ID")!.Element("LyricHandle")!.Element("L0")!.Element("Phrase")!.Value);
        Assert.Equal("keep", notes[0].Element("ID")!.Element("UnknownID")!.Value);
        Assert.Equal("keep", notes[0].Element("ID")!.Element("LyricHandle")!.Element("L0")!.Element("UnknownLyric")!.Value);

        var reloaded = XvsqProjectFile.Load(path);
        Assert.Equal(2, reloaded.Song.Tracks[0].Notes.Count);
        Assert.Equal(2 * Q, reloaded.Song.Tracks[0].Notes[0].Start);
        Assert.Equal("new", reloaded.Song.Tracks[0].Notes[1].Lyric);
    }

    [Fact]
    public void Vx_beta_vxf_is_read_and_save_keeps_unknown_records()
    {
        string path = Path.Combine(_directory, "edited.vxf");
        File.Copy(TestPaths.Sample("Vxf-Small.vxf"), path);
        Assert.Equal(ProjectFormat.VocaloidVxf, ProjectFileIO.DetectFormat(path));

        var project = Assert.IsType<VxfProjectFile>(ProjectFileIO.Load(path));
        Assert.Contains("SMF2CLIP", project.Shape);
        Assert.Equal(480, project.Resolution);
        Assert.True(project.ResolutionWasDeclared);
        Assert.Single(project.Song.Tracks);
        Assert.Equal("Lead", project.Song.Tracks[0].Name);
        Assert.Equal(96, project.Song.TempoBpm, 3);
        Assert.Equal(3, project.Song.BeatsPerMeasure);
        Assert.Equal(0, project.Song.Tracks[0].Notes[0].Start);
        Assert.Equal(Q, project.Song.Tracks[0].Notes[0].Duration);
        Assert.Equal("la", project.Song.Tracks[0].Notes[0].Lyric);

        var note = project.Song.Tracks[0].Notes[0];
        note.Pitch = 65;
        note.Lyric = "edit";
        note.Start = Q;
        project.Song.Tracks[0].Notes.Add(new Note
        {
            Start = 2 * Q,
            Duration = Q,
            Pitch = 67,
            Lyric = "new"
        });
        project.Save();

        byte[] bytes = File.ReadAllBytes(path);
        Assert.Equal("SMF2CLIP", System.Text.Encoding.ASCII.GetString(bytes, 0, 8));
        Assert.Contains(Convert.ToHexString(System.Text.Encoding.ASCII.GetBytes("keep-me")), Convert.ToHexString(bytes));
        Assert.Contains(Convert.ToHexString(System.Text.Encoding.ASCII.GetBytes("Lead")), Convert.ToHexString(bytes));

        var reloaded = VxfProjectFile.Load(path);
        Assert.Equal(2, reloaded.Song.Tracks[0].Notes.Count);
        Assert.Equal(Q, reloaded.Song.Tracks[0].Notes[0].Start);
        Assert.Equal(65, reloaded.Song.Tracks[0].Notes[0].Pitch);
        Assert.Equal("edit", reloaded.Song.Tracks[0].Notes[0].Lyric);
        Assert.Equal(2 * Q, reloaded.Song.Tracks[0].Notes[1].Start);
        Assert.Equal("new", reloaded.Song.Tracks[0].Notes[1].Lyric);
        Assert.Equal(96, reloaded.Song.TempoBpm, 3);
    }

    [Fact]
    public void Broken_small_formats_stop_and_keep_the_file()
    {
        AssertBroken("TuneLab-Broken.tlp", ".tlp");
        AssertBroken("TuneLab-Broken.tlpx", ".tlpx");
        AssertBroken("Cadencii-Broken.xvsq", ".xvsq");
        AssertBroken("Vxf-Broken.vxf", ".vxf");
    }

    private void AssertBroken(string sample, string extension)
    {
        string path = Path.Combine(_directory, "broken" + extension);
        File.Copy(TestPaths.Sample(sample), path);
        byte[] before = File.ReadAllBytes(path);
        Assert.Throws<InvalidDataException>(() => ProjectFileIO.Load(path));
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    private static JsonObject ReadCbor(byte[] bytes)
    {
        var reader = new CborReader(bytes);
        var result = ReadValue(reader) as JsonObject
                     ?? throw new InvalidDataException("Expected a CBOR map.");
        Assert.Equal(0, reader.BytesRemaining);
        return result;
    }

    private static JsonNode? ReadValue(CborReader reader)
    {
        switch (reader.PeekState())
        {
            case CborReaderState.StartMap:
                reader.ReadStartMap();
                var map = new JsonObject();
                while (reader.PeekState() != CborReaderState.EndMap)
                {
                    string key = reader.ReadTextString();
                    map[key] = ReadValue(reader);
                }

                reader.ReadEndMap();
                return map;
            case CborReaderState.StartArray:
                reader.ReadStartArray();
                var array = new JsonArray();
                while (reader.PeekState() != CborReaderState.EndArray)
                {
                    array.Add(ReadValue(reader));
                }

                reader.ReadEndArray();
                return array;
            case CborReaderState.TextString:
                return JsonValue.Create(reader.ReadTextString());
            case CborReaderState.UnsignedInteger or CborReaderState.NegativeInteger:
                return JsonValue.Create(reader.ReadInt64());
            case CborReaderState.DoublePrecisionFloat or CborReaderState.SinglePrecisionFloat or
                CborReaderState.HalfPrecisionFloat:
                return JsonValue.Create(reader.ReadDouble());
            case CborReaderState.Boolean:
                return JsonValue.Create(reader.ReadBoolean());
            case CborReaderState.Null:
                reader.ReadNull();
                return null;
            default:
                throw new InvalidDataException($"Unexpected CBOR state {reader.PeekState()}.");
        }
    }
}
