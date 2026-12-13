using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using VokalEdit.Core.Model;
using VokalEdit.Core.Projects;

namespace VokalEdit.Tests;

public class VprTests : IDisposable
{
    private const long Q = TestConstants.Quarter;
    private readonly string _directory;

    public VprTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "vokaledit-vpr-" + Guid.NewGuid().ToString("N"));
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
    public void Vpr_is_detected_and_read_with_tracks_parts_and_resolution()
    {
        string path = TestPaths.Sample("Vocaloid5-Demo.vpr");
        Assert.Equal(ProjectFormat.VocaloidVpr, ProjectFileIO.DetectFormat(path));

        var project = Assert.IsType<VprProjectFile>(ProjectFileIO.Load(path));
        Assert.Equal("5.0.0", project.DeclaredVersion);
        Assert.Equal(960, project.Resolution);
        Assert.Equal(3, project.Song.Tracks.Count);
        Assert.Equal("Lead", project.Song.Tracks[0].Name);
        Assert.Equal(3, project.Song.Tracks[0].Notes.Count);
        Assert.Equal(new[] { "ら", "らら", "る" }, project.Song.Tracks[0].Notes.Select(n => n.Lyric).ToArray());
        Assert.Equal(4 * Q, project.Song.Tracks[0].Notes[2].Start); // second part starts at 3840 ticks
        Assert.Equal("Harmony", project.Song.Tracks[1].Name);
        Assert.True(project.Song.Tracks[2].IsInstrumental);
        Assert.Equal(120, project.Song.TempoBpm, 3);
        Assert.Equal(100, project.Song.Tempo.BpmAt(4 * Q), 3);
    }

    [Fact]
    public void Multiple_sequences_are_kept_as_separate_tracks()
    {
        string path = TestPaths.Sample("Vocaloid6-MultiSequence.vpr");
        Assert.Equal(ProjectFormat.VocaloidVpr, ProjectFileIO.DetectFormat(path));

        var project = VprProjectFile.Load(path);
        Assert.Equal("6.5.1", project.DeclaredVersion);
        Assert.Equal(480, project.Resolution);
        Assert.Equal(2, project.Song.Tracks.Count);
        Assert.Equal("Sequence One", project.Song.Tracks[0].Name);
        Assert.Equal("Sequence Two", project.Song.Tracks[1].Name);
        Assert.Equal("one", project.Song.Tracks[0].Notes[0].Lyric);
        Assert.Equal("two", project.Song.Tracks[1].Notes[0].Lyric);
    }

    [Fact]
    public void Save_keeps_entry_order_and_unknown_data()
    {
        string path = Path.Combine(_directory, "roundtrip.vpr");
        File.Copy(TestPaths.Sample("Vocaloid5-Demo.vpr"), path);
        var before = EntryNames(path);

        var project = VprProjectFile.Load(path);
        project.Save();

        Assert.Equal(before, EntryNames(path));
        using var archive = ZipFile.OpenRead(path);
        using var reader = new StreamReader(archive.GetEntry("Project/notes.txt")!.Open());
        Assert.Equal("keep this entry", reader.ReadToEnd());
        Assert.Equal("not really audio", ReadEntry(path, "Project/Audio/take.wav"));

        var reloaded = VprProjectFile.Load(path);
        Assert.Equal(3, reloaded.Song.Tracks.Count);
        Assert.Equal(3, reloaded.Song.Tracks[0].Notes.Count);
        Assert.Equal("5.0.0", reloaded.DeclaredVersion);
    }

    [Fact]
    public void Save_edits_notes_and_keeps_unknown_fields()
    {
        string path = Path.Combine(_directory, "edited.vpr");
        File.Copy(TestPaths.Sample("Vocaloid5-Demo.vpr"), path);

        var project = VprProjectFile.Load(path);
        var track = project.Song.Tracks[0];
        track.Notes[0].Lyric = "さくら";
        track.Notes[0].Pitch = 61;
        track.Notes[1].Start = 2 * Q;
        track.Notes.RemoveAt(2);
        track.Notes.Add(new Note
        {
            Start = 8 * Q,
            Duration = Q,
            Pitch = 67,
            Lyric = "新"
        });
        project.Save();

        var reloaded = VprProjectFile.Load(path);
        var reloadedTrack = reloaded.Song.Tracks[0];
        Assert.Equal(3, reloadedTrack.Notes.Count);
        Assert.Equal("さくら", reloadedTrack.Notes[0].Lyric);
        Assert.Equal(61, reloadedTrack.Notes[0].Pitch);
        Assert.Equal(2 * Q, reloadedTrack.Notes.Single(n => n.Pitch == 62).Start);
        Assert.Equal(8 * Q, reloadedTrack.Notes.Single(n => n.Pitch == 67).Start);

        string json = ReadEntry(path, "Project/sequence.json");
        Assert.Contains("\"customNote\": \"keep-note\"", json);
        Assert.Contains("\"customTrack\": \"keep-track\"", json);
        Assert.Contains("\"phoneme\": \"4 a\"", json);
        Assert.Contains("\"version\": {", json);
    }

    [Fact]
    public void Malformed_vpr_stops_with_a_clear_error()
    {
        string path = TestPaths.Sample("Vocaloid6-Broken.vpr");
        Assert.Equal(ProjectFormat.VocaloidVpr, ProjectFileIO.DetectFormat(path));
        var error = Assert.Throws<InvalidDataException>(() => VprProjectFile.Load(path));
        Assert.Contains("not supported", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static List<string> EntryNames(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        return archive.Entries.Select(e => e.FullName).ToList();
    }

    private static string ReadEntry(string path, string name)
    {
        using var archive = ZipFile.OpenRead(path);
        using var reader = new StreamReader(archive.GetEntry(name)!.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
