using System.IO.Compression;
using System.Text.Json.Nodes;
using VokalEdit.Core.Model;
using VokalEdit.Core.Projects;

namespace VokalEdit.Tests;

public class VoiSonaAceTests : IDisposable
{
    private const long Q = TestConstants.Quarter;
    private readonly string _directory;

    public VoiSonaAceTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "vokaledit-voisona-ace-" + Guid.NewGuid().ToString("N"));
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
    public void Tssprj_plain_json_is_detected_and_read()
    {
        string path = TestPaths.Sample("VoiSona-Demo.tssprj");
        Assert.Equal(ProjectFormat.VoiSonaTssprj, ProjectFileIO.DetectFormat(path));

        var project = Assert.IsType<VoiSonaProjectFile>(ProjectFileIO.Load(path));
        Assert.Contains("plain JSON root TSSolution", project.Shape);
        Assert.Equal("1.9.2.0", project.DeclaredVersion);
        Assert.Equal(960, project.Resolution);
        Assert.True(project.ResolutionWasDeclared);
        Assert.Equal(2, project.Song.Tracks.Count);

        var lead = project.Song.Tracks[0];
        Assert.Equal("Lead", lead.Name);
        Assert.Equal("Sato", lead.Singer);
        Assert.Equal(3, lead.Notes.Count);
        Assert.Equal(Q, lead.Notes[0].Start);
        Assert.Equal(60, lead.Notes[0].Pitch);
        Assert.Equal("ら", lead.Notes[0].Lyric);
        Assert.Equal("Harmony", project.Song.Tracks[1].Name);
        Assert.Equal(120, project.Song.TempoBpm, 3);
        Assert.Equal(4, project.Song.BeatsPerMeasure, 3);
    }

    [Fact]
    public void Tssln_zip_keeps_entries_and_order_on_save()
    {
        string path = Path.Combine(_directory, "shared.tssln");
        File.Copy(TestPaths.Sample("VoiSona-Shared.tssln"), path);
        var before = EntryNames(path);
        var beforeBytes = EntryBytes(path);

        var project = Assert.IsType<VoiSonaProjectFile>(ProjectFileIO.Load(path));
        Assert.Contains("ZIP container", project.Shape);
        Assert.Equal(ProjectFormat.VoiSonaTssln, ProjectFileIO.DetectFormat(path));
        Assert.Single(project.Song.Tracks);
        Assert.Equal("Shared", project.Song.Tracks[0].Name);
        Assert.Equal("Mio", project.Song.Tracks[0].Singer);
        Assert.Equal("し", project.Song.Tracks[0].Notes[0].Lyric);

        project.Song.Tracks[0].Notes[0].Lyric = "zip edit";
        project.Save();

        Assert.Equal(before, EntryNames(path));
        Assert.Equal(beforeBytes["Extra/track.txt"], EntryBytes(path)["Extra/track.txt"]);
        Assert.Equal(beforeBytes["manifest.xml"], EntryBytes(path)["manifest.xml"]);
        Assert.Equal(beforeBytes["assets/voice.dat"], EntryBytes(path)["assets/voice.dat"]);
        Assert.Equal("zip edit", VoiSonaProjectFile.Load(path).Song.Tracks[0].Notes[0].Lyric);
    }

    [Fact]
    public void Tsmsln_without_resolution_uses_960()
    {
        string path = TestPaths.Sample("VoiSona-Mobile.tsmsln");
        Assert.Equal(ProjectFormat.VoiSonaTsmsln, ProjectFileIO.DetectFormat(path));

        var project = VoiSonaProjectFile.Load(path);
        Assert.False(project.ResolutionWasDeclared);
        Assert.Equal(960, project.Resolution);
        Assert.Equal("2.0.0.0", project.DeclaredVersion);
        var track = Assert.Single(project.Song.Tracks);
        Assert.Equal("Mobile", track.Name);
        Assert.Equal("Hina", track.Singer);
        Assert.Equal(57, track.Notes[0].Pitch);
        Assert.Equal(Q, track.Notes[0].Start);
    }

    [Fact]
    public void Acep_zip_reads_notes_and_keeps_unknown_data()
    {
        string path = Path.Combine(_directory, "demo.acep");
        File.Copy(TestPaths.Sample("Ace-Demo.acep"), path);
        var before = EntryNames(path);
        var beforeBytes = EntryBytes(path);

        var project = Assert.IsType<AceProjectFile>(ProjectFileIO.Load(path));
        Assert.Contains("ZIP container", project.Shape);
        Assert.Equal(ProjectFormat.AceAcep, ProjectFileIO.DetectFormat(path));
        Assert.False(project.IsTemplate);
        Assert.Equal("9.2", project.DeclaredVersion);
        Assert.Equal(480, project.Resolution);
        Assert.True(project.ResolutionWasDeclared);
        var track = Assert.Single(project.Song.Tracks);
        Assert.Equal("Lead", track.Name);
        Assert.Equal("Noa", track.Singer);
        Assert.Equal(3, track.Notes.Count);
        Assert.Equal(0, track.Notes[0].Start);
        Assert.Equal(60, track.Notes[0].Pitch);
        Assert.Equal("la", track.Notes[0].Lyric);
        Assert.Equal(120, project.Song.TempoBpm, 3);

        track.Notes[0].Lyric = "edited";
        track.Notes[1].Start = 2 * Q;
        track.Notes.RemoveAt(2);
        track.Notes.Add(new Note { Start = 3 * Q, Duration = Q, Pitch = 67, Lyric = "new" });
        project.Save();

        Assert.Equal(before, EntryNames(path));
        Assert.Equal(beforeBytes["Project/audio.wav"], EntryBytes(path)["Project/audio.wav"]);
        Assert.Equal(beforeBytes["Project/notes.txt"], EntryBytes(path)["Project/notes.txt"]);
        Assert.Equal(beforeBytes["manifest.xml"], EntryBytes(path)["manifest.xml"]);

        var reloaded = AceProjectFile.Load(path);
        Assert.Equal(3, reloaded.Song.Tracks[0].Notes.Count);
        Assert.Equal("edited", reloaded.Song.Tracks[0].Notes.Single(n => n.Pitch == 60).Lyric);
        Assert.Equal(2 * Q, reloaded.Song.Tracks[0].Notes.Single(n => n.Pitch == 62).Start);
        Assert.Equal(3 * Q, reloaded.Song.Tracks[0].Notes.Single(n => n.Pitch == 67).Start);

        var projectJson = JsonNode.Parse(EntryBytes(path)["Project/project.json"])!.AsObject();
        Assert.True(projectJson["tracks"]![0]!["extraInfo"]!["keepTrack"]!.GetValue<bool>());
        Assert.True(projectJson["extraInfo"]!["keepRoot"]!.GetValue<bool>());
        Assert.Equal(3, projectJson["customNested"]!["a"]!.AsArray().Count);
    }

    [Fact]
    public void Acep_plain_json_without_resolution_uses_480()
    {
        string path = TestPaths.Sample("Ace-Plain.acep");
        Assert.Equal(ProjectFormat.AceAcep, ProjectFileIO.DetectFormat(path));

        var project = AceProjectFile.Load(path);
        Assert.False(project.ResolutionWasDeclared);
        Assert.Equal(480, project.Resolution);
        Assert.Equal("9", project.DeclaredVersion);
        Assert.Equal(3, project.Song.BeatsPerMeasure, 3);
        Assert.Equal(96, project.Song.TempoBpm, 3);
        var track = Assert.Single(project.Song.Tracks);
        Assert.Equal("Plain", track.Name);
        Assert.Equal("Kai", track.Singer);
        Assert.Equal(65, track.Notes[0].Pitch);
    }

    [Fact]
    public void Acet_template_opens_empty_and_saves_as_template()
    {
        string path = Path.Combine(_directory, "empty.acet");
        File.Copy(TestPaths.Sample("Ace-Template.acet"), path);
        var before = EntryNames(path);

        var project = Assert.IsType<AceProjectFile>(ProjectFileIO.Load(path));
        Assert.Equal(ProjectFormat.AceAcet, ProjectFileIO.DetectFormat(path));
        Assert.True(project.IsTemplate);
        Assert.Empty(project.Song.AllNotes);
        Assert.Equal(".acet", project.FileExtension);
        Assert.Equal(128, project.Song.TempoBpm, 3);
        Assert.Equal(4, project.Song.BeatsPerMeasure, 3);

        project.Save();

        Assert.Equal(before, EntryNames(path));
        var reloaded = AceProjectFile.Load(path);
        Assert.Equal(".acet", reloaded.FileExtension);
        Assert.True(reloaded.IsTemplate);
        Assert.Empty(reloaded.Song.AllNotes);

        reloaded.Song.Tracks[0].Notes.Add(new Note { Start = 0, Duration = Q, Pitch = 60, Lyric = "new" });
        reloaded.Save();

        var withNote = AceProjectFile.Load(path);
        Assert.Equal(".acet", withNote.FileExtension);
        Assert.True(withNote.IsTemplate);
        Assert.Single(withNote.Song.AllNotes);
        Assert.Equal("new", withNote.Song.AllNotes.Single().Lyric);
    }

    [Fact]
    public void VoiSona_save_round_trip_keeps_unknown_fields_and_structure()
    {
        string path = Path.Combine(_directory, "edited.tssprj");
        File.Copy(TestPaths.Sample("VoiSona-Demo.tssprj"), path);
        var project = VoiSonaProjectFile.Load(path);
        var track = project.Song.Tracks[0];
        track.Notes[0].Lyric = "さくら";
        track.Notes[0].Pitch = 61;
        track.Notes[1].Start = 2 * Q;
        track.Notes.RemoveAt(2);
        track.Notes.Add(new Note { Start = 3 * Q, Duration = Q, Pitch = 67, Lyric = "新" });

        project.Save();

        var reloaded = VoiSonaProjectFile.Load(path);
        var reloadedTrack = reloaded.Song.Tracks[0];
        Assert.Equal(3, reloadedTrack.Notes.Count);
        Assert.Equal("さくら", reloadedTrack.Notes.Single(n => n.Pitch == 61).Lyric);
        Assert.Equal(2 * Q, reloadedTrack.Notes.Single(n => n.Pitch == 62).Start);
        Assert.Equal(3 * Q, reloadedTrack.Notes.Single(n => n.Pitch == 67).Start);
        string text = File.ReadAllText(path);
        Assert.Contains("keep-note", text);
        Assert.Contains("keep-track", text);
        Assert.Contains("keep-container", text);
        Assert.Contains("CustomRoot", text);
    }

    [Fact]
    public void Malformed_layout_stops_with_an_error()
    {
        var voisona = Assert.Throws<InvalidDataException>(() =>
            VoiSonaProjectFile.Load(TestPaths.Sample("VoiSona-Broken.tssprj")));
        Assert.Contains("note", voisona.Message, StringComparison.OrdinalIgnoreCase);

        var ace = Assert.Throws<InvalidDataException>(() =>
            AceProjectFile.Load(TestPaths.Sample("Ace-Broken.acep")));
        Assert.Contains("note", ace.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static List<string> EntryNames(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        return archive.Entries.Select(e => e.FullName).ToList();
    }

    private static Dictionary<string, byte[]> EntryBytes(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        var result = new Dictionary<string, byte[]>();
        foreach (var entry in archive.Entries)
        {
            using var stream = entry.Open();
            using var output = new MemoryStream();
            stream.CopyTo(output);
            result[entry.FullName] = output.ToArray();
        }

        return result;
    }
}
