using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using VokalEdit.Core.Model;
using VokalEdit.Core.Projects;

namespace VokalEdit.Tests;

public class MusicXmlTests : IDisposable
{
    private const long Q = TestConstants.Quarter;
    private readonly string _directory;

    public MusicXmlTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "vokaledit-musicxml-" + Guid.NewGuid().ToString("N"));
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
    public void Partwise_score_is_detected_and_read()
    {
        string path = TestPaths.Sample("MusicXml-Partwise.musicxml");
        Assert.Equal(ProjectFormat.MusicXml, ProjectFileIO.DetectFormat(path));

        var project = Assert.IsType<MusicXmlProjectFile>(ProjectFileIO.Load(path));
        var track = Assert.Single(project.Song.Tracks);
        Assert.Equal("Lead Vocal", track.Name);
        Assert.Equal(7, track.Notes.Count);
        Assert.Equal(new[] { "mer", "ha", "ba", "lar", "de" },
            track.Notes.Where(n => n.Lyric != "a").Select(n => n.Lyric).ToArray());
        Assert.Equal(Q, project.TicksToBlicks(96, 96));
        Assert.Equal(2 * Q, track.Notes.Single(n => n.Pitch == 64).Start);
        Assert.Equal(Q, track.Notes.Single(n => n.Pitch == 76).Start); // chord shares the D start
        Assert.Equal(4 * Q, track.Notes.Single(n => n.Pitch == 67).Start);
        Assert.Equal(4, project.Song.TimeSignatures[0].Numerator);
        Assert.Equal(96, project.Song.TempoBpm, 3);
        Assert.Equal(104, project.Song.Tempo.BpmAt(4 * Q), 3);
    }

    [Fact]
    public void Timewise_score_is_read()
    {
        string path = TestPaths.Sample("MusicXml-Timewise.musicxml");
        Assert.Equal(ProjectFormat.MusicXml, ProjectFileIO.DetectFormat(path));

        var project = MusicXmlProjectFile.Load(path);
        var track = Assert.Single(project.Song.Tracks);
        Assert.Equal("Timewise Voice", track.Name);
        Assert.Equal(3, track.Notes.Count);
        Assert.Equal(new[] { "time", "wise", "score" }, track.Notes.Select(n => n.Lyric).ToArray());
        Assert.Equal(4 * Q, track.Notes[2].Start);
    }

    [Fact]
    public void Compressed_mxl_is_read_by_content()
    {
        string path = TestPaths.Sample("MusicXml-Compressed.mxl");
        Assert.Equal(ProjectFormat.MusicXml, ProjectFileIO.DetectFormat(path));

        var project = MusicXmlProjectFile.Load(path);
        Assert.True(project.IsCompressed);
        Assert.Equal(7, project.Song.Tracks[0].Notes.Count);
        Assert.Equal(".mxl", project.FileExtension);
    }

    [Fact]
    public void Save_edits_lyrics_pitch_and_keeps_unknown_elements()
    {
        string path = Path.Combine(_directory, "edited.musicxml");
        File.Copy(TestPaths.Sample("MusicXml-Partwise.musicxml"), path);

        var project = MusicXmlProjectFile.Load(path);
        var track = project.Song.Tracks[0];
        track.Notes[0].Lyric = "sev";
        track.Notes[0].Pitch = 61;
        project.Save();

        string text = File.ReadAllText(path, Encoding.UTF8);
        Assert.Contains("keep this direction", text);
        Assert.Contains("<print", text);
        Assert.Contains("<syllabic>begin</syllabic>", text);
        Assert.Contains("<lyric", text);

        var reloaded = MusicXmlProjectFile.Load(path);
        Assert.Equal("sev", reloaded.Song.Tracks[0].Notes[0].Lyric);
        Assert.Equal(61, reloaded.Song.Tracks[0].Notes[0].Pitch);

        var document = XDocument.Load(path);
        Assert.Equal("score-partwise", document.Root!.Name.LocalName);
        Assert.Equal(1, document.Descendants().Count(e => e.Name.LocalName == "part"));
        Assert.Contains(document.Descendants(), e => e.Name.LocalName == "tie");
        Assert.Contains(document.Descendants(), e => e.Name.LocalName == "syllabic");
    }

    [Fact]
    public void Musicxml_is_detected_by_root_when_the_extension_is_xml()
    {
        string path = Path.Combine(_directory, "score.xml");
        File.Copy(TestPaths.Sample("MusicXml-Partwise.musicxml"), path);
        Assert.Equal(ProjectFormat.MusicXml, ProjectFileIO.DetectFormat(path));
        Assert.IsType<MusicXmlProjectFile>(ProjectFileIO.Load(path));
    }

    [Fact]
    public void Save_after_moving_a_note_writes_new_positions()
    {
        string path = Path.Combine(_directory, "moved.musicxml");
        File.Copy(TestPaths.Sample("MusicXml-Partwise.musicxml"), path);

        var project = MusicXmlProjectFile.Load(path);
        var note = project.Song.Tracks[0].Notes.Single(n => n.Pitch == 67);
        note.Start = 0;
        note.Duration = 2 * Q;
        project.Save();

        var reloaded = MusicXmlProjectFile.Load(path);
        var moved = reloaded.Song.Tracks[0].Notes.Single(n => n.Pitch == 67);
        Assert.Equal(0, moved.Start);
        Assert.Equal(2 * Q, moved.Duration);
        Assert.Equal("lar", moved.Lyric);
    }

    [Fact]
    public void Compressed_save_keeps_other_entries_and_rootfile()
    {
        string path = Path.Combine(_directory, "edited.mxl");
        File.Copy(TestPaths.Sample("MusicXml-Compressed.mxl"), path);

        var project = MusicXmlProjectFile.Load(path);
        project.Song.Tracks[0].Notes[0].Lyric = "zipped";
        project.Save();

        using var archive = ZipFile.OpenRead(path);
        Assert.Contains(archive.Entries, e => e.FullName == "META-INF/container.xml");
        Assert.Contains(archive.Entries, e => e.FullName == "readme.txt");
        using var reader = new StreamReader(archive.GetEntry("score.musicxml")!.Open());
        Assert.Contains("zipped", reader.ReadToEnd());
        Assert.Equal("zipped", MusicXmlProjectFile.Load(path).Song.Tracks[0].Notes[0].Lyric);
    }

    [Fact]
    public void Malformed_musicxml_is_reported()
    {
        string path = Path.Combine(_directory, "broken.musicxml");
        File.WriteAllText(path, "<score-partwise><part>");
        Assert.Throws<InvalidDataException>(() => MusicXmlProjectFile.Load(path));

        string wrong = Path.Combine(_directory, "wrong.xml");
        File.WriteAllText(wrong, "<html></html>");
        Assert.Equal(ProjectFormat.Unknown, ProjectFileIO.DetectFormat(wrong));
    }
}

public class UfDataTests : IDisposable
{
    private const long Q = TestConstants.Quarter;
    private readonly string _directory;

    public UfDataTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "vokaledit-ufdata-" + Guid.NewGuid().ToString("N"));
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
    public void Ufdata_is_detected_and_read()
    {
        string path = TestPaths.Sample("UfData-Demo.ufdata");
        Assert.Equal(ProjectFormat.UfData, ProjectFileIO.DetectFormat(path));

        var project = Assert.IsType<UfDataProjectFile>(ProjectFileIO.Load(path));
        Assert.Equal(1, project.FormatVersion);
        var track = Assert.Single(project.Song.Tracks);
        Assert.Equal("Lead", track.Name);
        Assert.Equal(3, track.Notes.Count);
        Assert.Equal(new[] { "あ", "い", "う" }, track.Notes.Select(n => n.Lyric).ToArray());
        Assert.Equal(120, project.Song.TempoBpm, 3);
        Assert.Equal(100, project.Song.Tempo.BpmAt(4 * Q), 3);
    }

    [Fact]
    public void Ufdata_save_edits_notes_and_keeps_unknown_keys()
    {
        string path = Path.Combine(_directory, "edited.ufdata");
        File.Copy(TestPaths.Sample("UfData-Demo.ufdata"), path);

        var project = UfDataProjectFile.Load(path);
        project.Song.Tracks[0].Notes[0].Lyric = "さくら";
        project.Song.Tracks[0].Notes[0].Pitch = 61;
        project.Song.Tracks[0].Notes[1].Start = 2 * Q;
        project.Song.Tracks[0].Notes.Add(new Note
        {
            Start = 6 * Q,
            Duration = Q,
            Pitch = 67,
            Lyric = "新"
        });
        project.Save();

        string text = File.ReadAllText(path, Encoding.UTF8);
        Assert.Contains("\"formatVersion\": 1", text);
        Assert.Contains("\"x_project\": \"keep-project\"", text);
        Assert.Contains("\"x_track\": \"keep-track\"", text);
        Assert.Contains("\"phoneme\": \"a\"", text);

        var reloaded = UfDataProjectFile.Load(path);
        Assert.Equal(1, reloaded.FormatVersion);
        Assert.Equal(4, reloaded.Song.Tracks[0].Notes.Count);
        Assert.Equal("さくら", reloaded.Song.Tracks[0].Notes[0].Lyric);
        Assert.Equal(61, reloaded.Song.Tracks[0].Notes[0].Pitch);
        Assert.Equal(6 * Q, reloaded.Song.Tracks[0].Notes.Single(n => n.Pitch == 67).Start);
    }

    [Fact]
    public void Ufdata_projects_array_imports_the_first_project()
    {
        string path = Path.Combine(_directory, "projects.ufdata");
        File.WriteAllText(path, """
            {
              "formatVersion": 1,
              "projects": [
                {"name":"first","tracks":[{"name":"A","notes":[{"key":60,"tickOn":0,"tickOff":480,"lyric":"a"}]}]},
                {"name":"second","tracks":[{"name":"B","notes":[{"key":62,"tickOn":0,"tickOff":480,"lyric":"b"}]}]}
              ]
            }
            """);

        var project = UfDataProjectFile.Load(path);
        Assert.Equal("A", project.Song.Tracks[0].Name);
        Assert.Equal("a", project.Song.Tracks[0].Notes[0].Lyric);

        project.Song.Tracks[0].Notes[0].Lyric = "edited";
        project.Save();
        Assert.Contains("\"projects\":", File.ReadAllText(path));
        Assert.Equal("edited", UfDataProjectFile.Load(path).Song.Tracks[0].Notes[0].Lyric);
    }

    [Fact]
    public void Malformed_ufdata_is_reported()
    {
        string badJson = Path.Combine(_directory, "bad.ufdata");
        File.WriteAllText(badJson, "{ \"formatVersion\": 1, ");
        Assert.Throws<InvalidDataException>(() => UfDataProjectFile.Load(badJson));

        string noProject = Path.Combine(_directory, "empty.ufdata");
        File.WriteAllText(noProject, "{ \"formatVersion\": 1 }");
        Assert.Throws<InvalidDataException>(() => UfDataProjectFile.Load(noProject));
    }
}
