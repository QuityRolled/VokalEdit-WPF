using System.Text;
using System.Text.Json.Nodes;
using VokalEdit.Core.Model;
using VokalEdit.Core.Projects;

namespace VokalEdit.Tests;

public class ObscureFormatsTests : IDisposable
{
    private const long Q = TestConstants.Quarter;
    private readonly string _directory;

    public ObscureFormatsTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "vokaledit-obscure-" + Guid.NewGuid().ToString("N"));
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
    public void NiaoNiao_is_detected_read_edited_and_saved()
    {
        string path = Path.Combine(_directory, "song.nn");
        File.WriteAllText(path, BuildNn(), new UTF8Encoding(false));
        Assert.Equal(ProjectFormat.NiaoNiaoNn, ProjectFileIO.DetectFormat(path));

        var project = Assert.IsType<NiaoNiaoProjectFile>(ProjectFileIO.Load(path));
        Assert.Equal(120, project.Song.TempoBpm, 3);
        Assert.Equal(4, project.Song.BeatsPerMeasure);
        var track = Assert.Single(project.Song.Tracks);
        Assert.Equal(3, track.Notes.Count);
        Assert.Equal(60, track.Notes[0].Pitch);
        Assert.Equal("la", track.Notes[0].Lyric);
        Assert.Equal(Q, track.Notes[1].Start);

        track.Notes[0].Lyric = "edited";
        track.Notes[0].Pitch = 64;
        track.Notes[0].Duration = Q / 2;
        project.Save();

        var reloaded = NiaoNiaoProjectFile.Load(path);
        Assert.Equal("edited", reloaded.Song.Tracks[0].Notes[0].Lyric);
        Assert.Equal(64, reloaded.Song.Tracks[0].Notes[0].Pitch);
        Assert.Equal(Q / 2, reloaded.Song.Tracks[0].Notes[0].Duration);

        var lines = File.ReadAllLines(path);
        Assert.Equal(5, lines.Length);
        Assert.Equal("edited", lines[2].TrimStart().Split(' ')[0]);
        Assert.Equal("keep", lines[2].TrimStart().Split(' ')[14]);
    }

    [Fact]
    public void NiaoNiao_malformed_file_stops_before_writing()
    {
        string path = Path.Combine(_directory, "bad.nn");
        string text = BuildNn().Replace("\n3\n", "\n4\n", StringComparison.Ordinal);
        File.WriteAllText(path, text, new UTF8Encoding(false));
        byte[] before = File.ReadAllBytes(path);
        Assert.Throws<InvalidDataException>(() => NiaoNiaoProjectFile.Load(path));
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void AiSingers_is_detected_read_edited_and_saved()
    {
        string path = Path.Combine(_directory, "song.aisp");
        File.WriteAllText(path, BuildAisp(), new UTF8Encoding(false));
        Assert.Equal(ProjectFormat.AiSingersAisp, ProjectFileIO.DetectFormat(path));

        var project = Assert.IsType<AiSingersProjectFile>(ProjectFileIO.Load(path));
        Assert.Equal(120, project.Song.TempoBpm, 3);
        Assert.Equal(4, project.Song.BeatsPerMeasure);
        var track = Assert.Single(project.Song.Tracks);
        Assert.Equal("Lead", track.Name);
        Assert.Equal("Sato", track.Singer);
        Assert.Equal(2, track.Notes.Count);
        Assert.Equal(60, track.Notes[0].Pitch);
        Assert.Equal("la", track.Notes[0].Lyric);

        track.Notes[0].Lyric = "edited";
        track.Notes[0].Pitch = 64;
        project.Save();

        var reloaded = AiSingersProjectFile.Load(path);
        Assert.Equal("edited", reloaded.Song.Tracks[0].Notes[0].Lyric);
        Assert.Equal(64, reloaded.Song.Tracks[0].Notes[0].Pitch);

        string[] parts = File.ReadAllText(path).Split('\n');
        var head = JsonNode.Parse(parts[0])!.AsObject();
        var body = JsonNode.Parse(parts[1])!.AsObject();
        Assert.Equal("keep", head["unknownHead"]!.GetValue<string>());
        Assert.Equal("keep", body["unknownBody"]!.GetValue<string>());
        Assert.Equal("keep", body["tracks"]![0]!["unknownTrack"]!.GetValue<string>());
        Assert.Equal("keep", body["tracks"]![0]!["im"]![0]!["n"]![0]!["unknownNote"]!.GetValue<string>());
    }

    [Fact]
    public void AiSingers_malformed_file_stops_before_writing()
    {
        string path = Path.Combine(_directory, "bad.aisp");
        File.WriteAllText(path, BuildAisp().Replace("\"m\":48,", string.Empty, StringComparison.Ordinal), new UTF8Encoding(false));
        byte[] before = File.ReadAllBytes(path);
        Assert.Throws<InvalidDataException>(() => AiSingersProjectFile.Load(path));
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void DiffSinger_is_detected_read_edited_and_saved()
    {
        string path = Path.Combine(_directory, "song.ds");
        File.WriteAllText(path, BuildDs(), new UTF8Encoding(false));
        Assert.Equal(ProjectFormat.DiffSingerDs, ProjectFileIO.DetectFormat(path));

        var project = Assert.IsType<DiffSingerProjectFile>(ProjectFileIO.Load(path));
        Assert.Equal(120, project.Song.TempoBpm, 3);
        Assert.Equal(4, project.Song.BeatsPerMeasure);
        var track = Assert.Single(project.Song.Tracks);
        Assert.Equal(2, track.Notes.Count);
        Assert.Equal(60, track.Notes[0].Pitch);
        Assert.Equal(Q, track.Notes[1].Start);
        Assert.Equal("la", track.Notes[0].Lyric);

        track.Notes[0].Lyric = "edited";
        track.Notes[0].Pitch = 64;
        project.Save();

        var reloaded = DiffSingerProjectFile.Load(path);
        Assert.Equal("edited", reloaded.Song.Tracks[0].Notes[0].Lyric);
        Assert.Equal(64, reloaded.Song.Tracks[0].Notes[0].Pitch);

        var root = JsonNode.Parse(File.ReadAllText(path))!.AsArray();
        Assert.Equal("keep", root[0]!["unknownSegment"]!.GetValue<string>());
        Assert.Equal("E4 D4", root[0]!["note_seq"]!.GetValue<string>());
        Assert.Equal("edited li", root[0]!["text"]!.GetValue<string>());
    }

    [Fact]
    public void DiffSinger_timing_change_is_rejected_and_file_is_unchanged()
    {
        string path = Path.Combine(_directory, "timing.ds");
        File.WriteAllText(path, BuildDs(), new UTF8Encoding(false));
        var project = DiffSingerProjectFile.Load(path);
        project.Song.Tracks[0].Notes[0].Start += Q;
        byte[] before = File.ReadAllBytes(path);
        Assert.Throws<InvalidDataException>(() => project.Save());
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void DiffSinger_malformed_file_stops_before_writing()
    {
        string path = Path.Combine(_directory, "bad.ds");
        File.WriteAllText(path, BuildDs().Replace("\"0.5 0.5\"", "\"0.5\"", StringComparison.Ordinal),
            new UTF8Encoding(false));
        byte[] before = File.ReadAllBytes(path);
        Assert.Throws<InvalidDataException>(() => DiffSingerProjectFile.Load(path));
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    private static string BuildNn()
    {
        string points = "100," + string.Join(',', Enumerable.Repeat("50", 100));
        return
            "120 4 4 4 19 0 0 0 0 0 EXTRA\n" +
            "3\n" +
            $" la la 0 8 23 0 50 0 0 0 0 {points} {points} 1 keep\n" +
            $" li li 8 8 21 0 50 0 0 0 0 {points} {points} 1\n" +
            $" lu lu 16 8 19 0 50 0 0 0 0 {points} {points} 1\n";
    }

    private static string BuildAisp()
    {
        var head = new JsonObject
        {
            ["tempo"] = new JsonArray(new JsonObject
            {
                ["tempo_float"] = 120.0,
                ["start_128"] = 0,
                ["start_bar"] = 0
            }),
            ["signature"] = new JsonArray(new JsonObject
            {
                ["beat_zi"] = 4,
                ["beat_mu"] = 4,
                ["start_bar"] = 0
            }),
            ["flags"] = -256,
            ["flage"] = -128,
            ["time"] = 100,
            ["bar"] = 100,
            ["unknownHead"] = "keep"
        };
        var note1 = new JsonObject
        {
            ["s"] = 0,
            ["l"] = 32,
            ["m"] = 48,
            ["ly"] = "la",
            ["py"] = "la",
            ["vel"] = 50,
            ["pit"] = "0x500",
            ["unknownNote"] = "keep"
        };
        var note2 = new JsonObject
        {
            ["s"] = 32,
            ["l"] = 32,
            ["m"] = 50,
            ["ly"] = "li",
            ["py"] = "li"
        };
        var body = new JsonObject
        {
            ["tracks"] = new JsonArray(new JsonObject
            {
                ["i"] = 0,
                ["s"] = false,
                ["m"] = false,
                ["v"] = 0,
                ["n"] = "Lead",
                ["t"] = 0,
                ["sn"] = "Sato",
                ["se"] = "Sato",
                ["sh"] = "",
                ["im"] = new JsonArray(new JsonObject
                {
                    ["s"] = 0,
                    ["l"] = 64,
                    ["n"] = new JsonArray(note1, note2)
                }),
                ["unknownTrack"] = "keep"
            }),
            ["num_track"] = 1,
            ["unknownBody"] = "keep"
        };
        return head.ToJsonString() + "\n" + body.ToJsonString();
    }

    private static string BuildDs()
    {
        return """
        [
          {
            "offset": 0.0,
            "text": "la li",
            "ph_seq": "l a l i",
            "note_seq": "C4 D4",
            "note_dur": "0.5 0.5",
            "note_slur": "0 0",
            "ph_dur": "0.1 0.4 0.1 0.4",
            "ph_num": "2 2",
            "f0_timestep": 0.005,
            "f0_seq": "261.6 261.6 293.7 293.7",
            "unknownSegment": "keep"
          }
        ]
        """;
    }
}
