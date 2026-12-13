using System.IO.Compression;
using System.Xml.Linq;
using VokalEdit.Core.Model;
using VokalEdit.Core.Projects;

namespace VokalEdit.Tests;

public class CevioTests : IDisposable
{
    private const long Q = TestConstants.Quarter;
    private readonly string _directory;

    public CevioTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "vokaledit-cevio-" + Guid.NewGuid().ToString("N"));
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
    public void Ccs_is_detected_and_read_with_tracks_cast_and_notes()
    {
        string path = TestPaths.Sample("CeVio-Demo.ccs");
        Assert.Equal(ProjectFormat.CeVioCcs, ProjectFileIO.DetectFormat(path));

        var project = Assert.IsType<CevioProjectFile>(ProjectFileIO.Load(path));
        Assert.Equal("8.5.3.0", project.DeclaredVersion);
        Assert.Equal(480, project.Resolution);
        Assert.True(project.ResolutionWasDeclared);
        Assert.Equal(2, project.Song.Tracks.Count);

        var lead = project.Song.Tracks[0];
        Assert.Equal("Lead", lead.Name);
        Assert.Equal("CSNV-JPF-A", lead.Singer);
        Assert.Equal(3, lead.Notes.Count);
        Assert.Equal(Q, lead.Notes[0].Start);
        Assert.Equal(60, lead.Notes[0].Pitch);
        Assert.Equal("ら", lead.Notes[0].Lyric);
        Assert.Equal("Harmony", project.Song.Tracks[1].Name);
        Assert.Equal(120, project.Song.TempoBpm, 3);
        Assert.Equal(4, project.Song.BeatsPerMeasure, 3);
    }

    [Fact]
    public void Ccst_single_track_is_read_with_its_own_resolution()
    {
        string path = TestPaths.Sample("CeVio-Single.ccst");
        Assert.Equal(ProjectFormat.CeVioCcst, ProjectFileIO.DetectFormat(path));

        var project = CevioProjectFile.Load(path);
        Assert.Equal("8.3.17.0", project.DeclaredVersion);
        Assert.Equal(960, project.Resolution);
        Assert.True(project.ResolutionWasDeclared);
        var track = Assert.Single(project.Song.Tracks);
        Assert.Equal("Single", track.Name);
        Assert.Equal("CSNV-ENF-FP5", track.Singer);
        Assert.Equal(2, track.Notes.Count);
        Assert.Equal(58, track.Notes[0].Pitch);
        Assert.Equal(0, track.Notes[0].Start);
    }

    [Fact]
    public void Zip_ccs_loads_a_separate_track_and_keeps_every_entry()
    {
        string path = Path.Combine(_directory, "zip.ccs");
        File.Copy(TestPaths.Sample("CeVio-Zip.ccs"), path);
        var before = EntryNames(path);
        var beforeBytes = EntryBytes(path);

        var project = CevioProjectFile.Load(path);
        Assert.Equal(2, project.Song.Tracks.Count);
        Assert.Equal("Zipped", project.Song.Tracks[0].Name);
        Assert.Equal("External Track", project.Song.Tracks[1].Name);
        Assert.Equal("track", project.Song.Tracks[1].Notes[0].Lyric);

        project.Song.Tracks[1].Notes[0].Lyric = "changed";
        project.Save();

        Assert.Equal(before, EntryNames(path));
        Assert.Equal(beforeBytes["Project/audio.wav"], EntryBytes(path)["Project/audio.wav"]);
        Assert.Equal(beforeBytes["Project/notes.txt"], EntryBytes(path)["Project/notes.txt"]);
        Assert.Equal(beforeBytes["Project/manifest.xml"], EntryBytes(path)["Project/manifest.xml"]);

        var reloaded = CevioProjectFile.Load(path);
        Assert.Equal("changed", reloaded.Song.Tracks[1].Notes[0].Lyric);
    }

    [Fact]
    public void Save_edits_notes_and_keeps_unknown_fields_and_structure()
    {
        string path = Path.Combine(_directory, "edited.ccs");
        File.Copy(TestPaths.Sample("CeVio-Demo.ccs"), path);

        var project = CevioProjectFile.Load(path);
        var track = project.Song.Tracks[0];
        track.Notes[0].Lyric = "さくら";
        track.Notes[0].Pitch = 61;
        track.Notes[1].Start = 2 * Q;
        track.Notes.RemoveAt(2);
        track.Notes.Add(new Note
        {
            Start = 3 * Q,
            Duration = Q,
            Pitch = 67,
            Lyric = "新"
        });
        project.Save();

        var reloaded = CevioProjectFile.Load(path);
        var reloadedTrack = reloaded.Song.Tracks[0];
        Assert.Equal(3, reloadedTrack.Notes.Count);
        Assert.Equal("さくら", reloadedTrack.Notes[0].Lyric);
        Assert.Equal(61, reloadedTrack.Notes[0].Pitch);
        Assert.Equal(2 * Q, reloadedTrack.Notes.Single(n => n.Pitch == 62).Start);
        Assert.Equal(3 * Q, reloadedTrack.Notes.Single(n => n.Pitch == 67).Start);

        var xml = XDocument.Load(path);
        Assert.Equal("Scenario", xml.Root!.Name.LocalName);
        Assert.Contains(xml.Descendants(), e => e.Name.LocalName == "Unit");
        Assert.Contains(xml.Descendants(), e => e.Name.LocalName == "Group");
        string text = File.ReadAllText(path);
        Assert.Contains("CustomNote=\"keep-note\"", text);
        Assert.Contains("CustomGroup=\"keep-group\"", text);
        Assert.Contains("Phonetic=\"4 a\"", text);
    }

    [Fact]
    public void Unedited_save_keeps_structure_and_unknown_fields()
    {
        string path = Path.Combine(_directory, "unchanged.ccs");
        File.Copy(TestPaths.Sample("CeVio-Demo.ccs"), path);
        var project = CevioProjectFile.Load(path);

        project.Save();

        var xml = XDocument.Load(path);
        Assert.Equal("Scenario", xml.Root!.Name.LocalName);
        Assert.Equal(2, xml.Descendants().Count(e => e.Name.LocalName == "Unit"));
        Assert.Equal(4, xml.Descendants().Count(e => e.Name.LocalName == "Note"));
        Assert.Contains(xml.Descendants(), e => e.Attributes().Any(a => a.Value == "keep-group"));
        Assert.Contains(xml.Descendants(), e => e.Attributes().Any(a => a.Value == "keep-note"));
    }

    [Fact]
    public void Missing_resolution_uses_the_CeVIO_fixed_grid()
    {
        string path = TestPaths.Sample("CeVio-NoResolution.ccs");
        var project = CevioProjectFile.Load(path);

        Assert.False(project.ResolutionWasDeclared);
        Assert.Equal(960, project.Resolution);
        Assert.Equal(Q, project.Song.Tracks[0].Notes[0].Start);
    }

    [Fact]
    public void Malformed_ccs_stops_with_a_clear_error()
    {
        string path = TestPaths.Sample("CeVio-Broken.ccs");
        Assert.Equal(ProjectFormat.CeVioCcs, ProjectFileIO.DetectFormat(path));
        var error = Assert.Throws<InvalidDataException>(() => CevioProjectFile.Load(path));
        Assert.Contains("Clock", error.Message, StringComparison.OrdinalIgnoreCase);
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
