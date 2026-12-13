using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using VokalEdit.Core.Model;
using VokalEdit.Core.Svp;

namespace VokalEdit.Tests;

public class SaveRoundTripTests : IDisposable
{
    private readonly string _tempDirectory;

    public SaveRoundTripTests()
    {
        _tempDirectory = Path.Combine(Path.GetTempPath(), "vokaledit-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDirectory);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }

    [Fact]
    public void Editing_notes_and_saving_keeps_unknown_parts()
    {
        string path = Path.Combine(_tempDirectory, "ballad.svp");
        File.Copy(TestPaths.Sample("Studio1-Ballad.svp"), path);

        var project = SvpProjectFile.Load(path);
        var track = project.Song.Tracks[0];

        track.Notes[0].Lyric = "sev";
        track.Notes[1].Start += TestConstants.Quarter;
        var deleted = track.Notes[^1];
        track.Notes.Remove(deleted);
        track.Notes.Add(new Note
        {
            Start = TestConstants.Bar * 2,
            Duration = TestConstants.Quarter / 2,
            Pitch = 65,
            Lyric = "yeni"
        });

        project.Save();

        var text = File.ReadAllText(path);
        var root = JsonNode.Parse(text)!.AsObject();

        Assert.Equal(110, (int)root["version"]!);
        Assert.NotNull(root["customVendorTag"]);
        Assert.True((bool)root["customVendorTag"]!["keep"]!);
        Assert.Equal("ballad.wav", (string)root["renderConfig"]!["fileName"]!);
        Assert.Equal(-3, (int)root["tracks"]![0]!["mixer"]!["gain"]!);
        Assert.NotNull(root["tracks"]![0]!["unknownTrackField"]);

        var reloaded = SvpProjectFile.Load(path);
        var reloadedTrack = reloaded.Song.Tracks[0];
        Assert.Equal(8, reloadedTrack.Notes.Count); // 8 - 1 + 1
        Assert.Equal("sev", reloadedTrack.Notes[0].Lyric);
        Assert.Equal("yeni", reloadedTrack.Notes[^1].Lyric);
        Assert.Contains(reloadedTrack.Notes, n => n.Pitch == 65);
    }

    [Fact]
    public void Unknown_note_fields_survive_a_save()
    {
        string path = Path.Combine(_tempDirectory, "note-fields.svp");
        File.Copy(TestPaths.Sample("Studio1-Ballad.svp"), path);

        var project = SvpProjectFile.Load(path);
        var note = project.Song.Tracks[0].Notes[0];
        note.Source!["customNoteData"] = new JsonObject { ["hint"] = "keep" };
        note.Lyric = "test";

        project.Save();

        var reloaded = SvpProjectFile.Load(path);
        Assert.Equal("test", reloaded.Song.Tracks[0].Notes[0].Lyric);
        Assert.Contains("customNoteData", File.ReadAllText(path));
    }

    [Fact]
    public void Zip_container_keeps_extra_entries()
    {
        string path = Path.Combine(_tempDirectory, "zipped.svp");
        File.Copy(TestPaths.Sample("Studio2-Zipped.svp"), path);

        var project = SvpProjectFile.Load(path);
        project.Song.Tracks[0].Notes[0].Lyric = "zip";
        project.Save();

        using var archive = ZipFile.OpenRead(path);
        Assert.Equal(3, archive.Entries.Count);
        Assert.Contains(archive.Entries, e => e.FullName == "notes/readme.txt");
        Assert.Contains(archive.Entries, e => e.FullName == "thumbnail.json");

        using var reader = new StreamReader(archive.GetEntry("notes/readme.txt")!.Open());
        Assert.Equal("extra data that must survive a save", reader.ReadToEnd());
    }

    [Fact]
    public void Nul_chunks_survive_a_save()
    {
        string path = Path.Combine(_tempDirectory, "chunks.svp");
        File.Copy(TestPaths.Sample("Studio2-Chorus.svp"), path);

        var project = SvpProjectFile.Load(path);
        project.Song.Tracks[0].Notes[0].Lyric = "chunk";
        project.Save();

        var text = File.ReadAllText(path);
        var chunks = text.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, chunks.Length);
        Assert.Contains("old chunk", chunks[0]);
        Assert.Contains("chunk", chunks[1]);

        var reloaded = SvpProjectFile.Load(path);
        Assert.Equal("chunk", reloaded.Song.Tracks[0].Notes[0].Lyric);
        Assert.Equal(201, reloaded.Version);
    }

    [Fact]
    public void Utf16_encoding_survives_a_save()
    {
        string path = Path.Combine(_tempDirectory, "utf16.svp");
        File.Copy(TestPaths.Sample("Utf16-Demo.svp"), path);

        var project = SvpProjectFile.Load(path);
        project.Song.Tracks[0].Notes[0].Lyric = "şarkı";
        project.Save();

        var bytes = File.ReadAllBytes(path);
        Assert.Equal(0xFF, bytes[0]);
        Assert.Equal(0xFE, bytes[1]);

        var reloaded = SvpProjectFile.Load(path);
        Assert.Equal("şarkı", reloaded.Song.Tracks[0].Notes[0].Lyric);
        Assert.Equal(201, reloaded.Version);
    }

    [Fact]
    public void New_empty_project_can_be_saved_and_reloaded()
    {
        string path = Path.Combine(_tempDirectory, "new.svp");
        var project = SvpProjectFile.CreateEmpty();

        Assert.Single(project.Song.Tracks);
        Assert.Equal(4, project.Song.Tracks[0].Notes.Count);
        Assert.Equal("vo", project.Song.Tracks[0].Notes[0].Lyric);

        project.Song.Tracks[0].Notes.Add(new Note
        {
            Start = TestConstants.Bar,
            Duration = TestConstants.Quarter,
            Pitch = 72,
            Lyric = "la"
        });
        project.Save(path);

        var reloaded = SvpProjectFile.Load(path);
        Assert.Equal(5, reloaded.Song.Tracks[0].Notes.Count);
        Assert.Equal(72, reloaded.Song.Tracks[0].Notes[^1].Pitch);
        Assert.Equal(120, reloaded.Song.Tempo.InitialBpm);
    }

    [Fact]
    public void Plain_json_is_accepted_and_saved_in_place()
    {
        string path = Path.Combine(_tempDirectory, "plain.json");
        File.Copy(TestPaths.Sample("Plain-Project.json"), path);

        var project = SvpProjectFile.Load(path);
        project.Song.Tracks[0].Notes[0].Lyric = "json";
        project.Save();

        Assert.EndsWith(".json", path);
        Assert.Equal("json", SvpProjectFile.Load(path).Song.Tracks[0].Notes[0].Lyric);
    }
}
