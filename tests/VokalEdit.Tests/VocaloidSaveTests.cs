using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using VokalEdit.Core.Model;
using VokalEdit.Core.Projects;

namespace VokalEdit.Tests;

public class VocaloidSaveTests : IDisposable
{
    private const long Q = TestConstants.Quarter;
    private readonly string _directory;

    public VocaloidSaveTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "vokaledit-vocaloid-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("Vocaloid3-Ballad.vsqx")]
    [InlineData("Vocaloid4-Chorus.vsqx")]
    [InlineData("Vocaloid2-Demo.vsq")]
    public void Unchanged_save_keeps_the_xml_structure(string sample)
    {
        string path = Path.Combine(_directory, sample);
        File.Copy(TestPaths.Sample(sample), path);
        var original = ReadProjectXml(path);

        var project = ProjectFileIO.Load(path);
        project.Save();

        var saved = ReadProjectXml(path);
        AssertSameXml(original, saved);
    }

    [Fact]
    public void VsQ3_edits_are_saved_and_unknown_parts_survive()
    {
        string path = Path.Combine(_directory, "edited.vsqx");
        File.Copy(TestPaths.Sample("Vocaloid3-Ballad.vsqx"), path);

        var project = Assert.IsType<VocaloidProjectFile>(ProjectFileIO.Load(path));
        var track = project.Song.Tracks[0];

        track.Notes[0].Lyric = "sev";
        track.Notes[1].Start += Q;
        track.Notes[1].Pitch = 63;
        track.Notes.RemoveAt(track.Notes.Count - 1);
        track.Notes.Add(new Note
        {
            Start = 8 * Q,
            Duration = Q / 2,
            Pitch = 65,
            Lyric = "yeni"
        });

        project.Save();

        var reloaded = VocaloidProjectFile.Load(path);
        var reloadedTrack = reloaded.Song.Tracks[0];
        Assert.Equal(8, reloadedTrack.Notes.Count); // 8 - 1 + 1
        Assert.Equal("sev", reloadedTrack.Notes[0].Lyric);
        Assert.Equal(2 * Q, reloadedTrack.Notes[1].Start);
        Assert.Equal(63, reloadedTrack.Notes[1].Pitch);
        Assert.Contains(reloadedTrack.Notes, n => n.Lyric == "yeni" && n.Pitch == 65);

        var savedXml = ReadProjectXml(path);
        Assert.Contains("VOCALOID unknown data must survive", savedXml.ToString(SaveOptions.DisableFormatting));
        Assert.Contains("\"accent\"", savedXml.ToString(SaveOptions.DisableFormatting));

        using var archive = ZipFile.OpenRead(path);
        Assert.Equal(2, archive.Entries.Count);
        using var reader = new StreamReader(archive.GetEntry("thumbnail.png")!.Open());
        Assert.Equal("not really a png", reader.ReadToEnd());
    }

    [Fact]
    public void VsQ4_save_keeps_extra_zip_entries_and_other_tracks()
    {
        string path = Path.Combine(_directory, "chorus.vsqx");
        File.Copy(TestPaths.Sample("Vocaloid4-Chorus.vsqx"), path);

        var project = VocaloidProjectFile.Load(path);
        project.Song.Tracks[0].Notes[0].Lyric = "söz";
        project.Song.Tracks[1].Notes[0].Pitch = 50;
        project.Save();

        var reloaded = VocaloidProjectFile.Load(path);
        Assert.Equal("söz", reloaded.Song.Tracks[0].Notes[0].Lyric);
        Assert.Equal(50, reloaded.Song.Tracks[1].Notes[0].Pitch);
        Assert.Contains("keep this node", ReadProjectXml(path).ToString(SaveOptions.DisableFormatting));

        using var archive = ZipFile.OpenRead(path);
        Assert.Contains(archive.Entries, e => e.FullName == "readme.txt");
        using var reader = new StreamReader(archive.GetEntry("readme.txt")!.Open());
        Assert.Equal("extra entry that must survive", reader.ReadToEnd());
    }

    [Fact]
    public void VsQ_xml_save_keeps_the_declaration_and_root()
    {
        string path = Path.Combine(_directory, "demo.vsq");
        File.Copy(TestPaths.Sample("Vocaloid2-Demo.vsq"), path);

        var project = VocaloidProjectFile.Load(path);
        project.Song.Tracks[0].Notes[0].Lyric = "şarkı";
        project.Save();

        var text = File.ReadAllText(path, Encoding.UTF8);
        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"no\"?>", text);

        var document = XDocument.Parse(text);
        Assert.Equal("vsq", document.Root!.Name.LocalName);
        Assert.Equal("VSQ3", document.Root.Elements().First(e => e.Name.LocalName == "VSQVersion").Value);
        Assert.Equal("şarkı", VocaloidProjectFile.Load(path).Song.Tracks[0].Notes[0].Lyric);
    }

    [Fact]
    public void Adding_a_note_to_a_track_without_a_part_creates_one()
    {
        string path = Path.Combine(_directory, "empty-track.vsq");
        File.WriteAllText(path, """
            <?xml version="1.0" encoding="UTF-8" standalone="no"?>
            <vsq xmlns="http://www.yamaha.co.jp/vocaloid/schema/vsq/">
              <VSQVersion>VSQ3</VSQVersion>
              <masterTrack>
                <resolution>480</resolution>
                <timeSig><posMes>0</posMes><nume>4</nume><denomi>4</denomi></timeSig>
                <tempo><posTick>0</posTick><bpm>12000</bpm></tempo>
              </masterTrack>
              <vsTrack><vsTrackNo>0</vsTrackNo><trackName>Empty</trackName></vsTrack>
            </vsq>
            """);

        var project = VocaloidProjectFile.Load(path);
        Assert.Empty(project.Song.Tracks[0].Notes);

        project.Song.Tracks[0].Notes.Add(new Note
        {
            Start = Q,
            Duration = Q,
            Pitch = 67,
            Lyric = "la"
        });
        project.Save();

        var reloaded = VocaloidProjectFile.Load(path);
        Assert.Single(reloaded.Song.Tracks[0].Notes);
        Assert.Equal(67, reloaded.Song.Tracks[0].Notes[0].Pitch);
        Assert.Equal("la", reloaded.Song.Tracks[0].Notes[0].Lyric);
    }

    [Fact]
    public void Unreadable_notes_are_not_dropped_on_save()
    {
        string path = Path.Combine(_directory, "zero-length.vsq");
        File.WriteAllText(path, """
            <?xml version="1.0" encoding="UTF-8" standalone="no"?>
            <vsq xmlns="http://www.yamaha.co.jp/vocaloid/schema/vsq/">
              <VSQVersion>VSQ3</VSQVersion>
              <masterTrack>
                <resolution>480</resolution>
                <timeSig><posMes>0</posMes><nume>4</nume><denomi>4</denomi></timeSig>
                <tempo><posTick>0</posTick><bpm>12000</bpm></tempo>
              </masterTrack>
              <vsTrack><vsTrackNo>0</vsTrackNo><trackName>T</trackName>
                <musicalPart><posTick>0</posTick><playTime>1920</playTime><partName>P</partName>
                  <note><posTick>480</posTick><durTick>0</durTick><noteNum>61</noteNum><velocity>64</velocity><lyric>zero</lyric><phn></phn></note>
                  <note><posTick>960</posTick><durTick>480</durTick><noteNum>62</noteNum><velocity>64</velocity><lyric>keep</lyric><phn></phn></note>
                </musicalPart>
              </vsTrack>
            </vsq>
            """);

        var project = VocaloidProjectFile.Load(path);
        Assert.Single(project.Song.Tracks[0].Notes); // the zero-length note is not editable

        project.Song.Tracks[0].Notes[0].Lyric = "edited";
        project.Save();

        var xml = ReadProjectXml(path);
        var notes = xml.Descendants().Where(e => e.Name.LocalName == "note").ToList();
        Assert.Equal(2, notes.Count);
        Assert.Contains(notes, n => n.Elements().Any(e => e.Name.LocalName == "lyric" && e.Value == "zero"));
        Assert.Contains(notes, n => n.Elements().Any(e => e.Name.LocalName == "lyric" && e.Value == "edited"));
    }

    [Fact]
    public void Saved_notes_are_compatible_with_the_original_note_shape()
    {
        string path = Path.Combine(_directory, "shape.vsqx");
        File.Copy(TestPaths.Sample("Vocaloid3-Ballad.vsqx"), path);

        var project = VocaloidProjectFile.Load(path);
        project.Song.Tracks[0].Notes[0].Lyric = "test";
        project.Save();

        var xml = ReadProjectXml(path);
        var note = xml.Descendants().First(e => e.Name.LocalName == "note");
        Assert.NotNull(note.Elements().FirstOrDefault(e => e.Name.LocalName == "posTick"));
        Assert.NotNull(note.Elements().FirstOrDefault(e => e.Name.LocalName == "durTick"));
        Assert.NotNull(note.Elements().FirstOrDefault(e => e.Name.LocalName == "noteNum"));
        Assert.NotNull(note.Elements().FirstOrDefault(e => e.Name.LocalName == "lyric"));
        Assert.NotNull(note.Elements().FirstOrDefault(e => e.Name.LocalName == "velocity"));
        Assert.Equal("test", note.Elements().First(e => e.Name.LocalName == "lyric").Value);
    }

    private static XElement ReadProjectXml(string path)
    {
        if (path.EndsWith(".vsqx", StringComparison.OrdinalIgnoreCase))
        {
            using var archive = ZipFile.OpenRead(path);
            var entry = archive.Entries.First(e => !e.Name.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                                                    && !e.Name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase));
            using var stream = entry.Open();
            return XDocument.Load(stream, LoadOptions.PreserveWhitespace).Root!;
        }

        return XDocument.Load(path, LoadOptions.PreserveWhitespace).Root!;
    }

    private static void AssertSameXml(XElement expected, XElement actual, string path = "/")
    {
        Assert.True(expected.Name == actual.Name, $"{path}: element {expected.Name} became {actual.Name}");

        var expectedAttributes = expected.Attributes().OrderBy(a => a.Name.ToString()).ToList();
        var actualAttributes = actual.Attributes().OrderBy(a => a.Name.ToString()).ToList();
        Assert.Equal(expectedAttributes.Count, actualAttributes.Count);
        for (int i = 0; i < expectedAttributes.Count; i++)
        {
            Assert.Equal(expectedAttributes[i].Name, actualAttributes[i].Name);
            Assert.Equal(expectedAttributes[i].Value, actualAttributes[i].Value);
        }

        var expectedChildren = expected.Elements().ToList();
        var actualChildren = actual.Elements().ToList();
        Assert.True(
            expectedChildren.Count == actualChildren.Count,
            $"{path}: child count {expectedChildren.Count} became {actualChildren.Count}");

        for (int i = 0; i < expectedChildren.Count; i++)
        {
            AssertSameXml(expectedChildren[i], actualChildren[i], path + expectedChildren[i].Name.LocalName + "/");
        }

        if (!expected.HasElements && !actual.HasElements)
        {
            Assert.Equal(expected.Value.Trim(), actual.Value.Trim());
        }
    }
}
