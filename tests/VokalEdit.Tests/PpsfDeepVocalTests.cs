using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using VokalEdit.Core.Model;
using VokalEdit.Core.Projects;

namespace VokalEdit.Tests;

public class PpsfDeepVocalTests : IDisposable
{
    private const long Q = TestConstants.Quarter;
    private readonly string _directory;

    public PpsfDeepVocalTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "vokaledit-ppsf-dv-" + Guid.NewGuid().ToString("N"));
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
    public void Ppsf_zip_is_detected_by_content_and_read()
    {
        string path = TestPaths.Sample("Piapro-Demo.ppsf");
        Assert.Equal(ProjectFormat.PiaproPpsf, ProjectFileIO.DetectFormat(path));

        var project = Assert.IsType<PpsfProjectFile>(ProjectFileIO.Load(path));
        Assert.Contains("ZIP", project.Shape);
        Assert.Equal("3.0.0.0", project.DeclaredVersion);
        Assert.Equal(480, project.Resolution);
        Assert.False(project.ResolutionWasDeclared);
        Assert.Equal(2, project.Song.Tracks.Count);
        Assert.Equal(120, project.Song.TempoBpm, 3);
        Assert.Equal(4, project.Song.BeatsPerMeasure, 3);

        var lead = project.Song.Tracks[0];
        Assert.Equal("Lead", lead.Name);
        Assert.Equal("Miku", lead.Singer);
        Assert.Equal(3, lead.Notes.Count);
        Assert.Equal(Q, lead.Notes[0].Start);
        Assert.Equal(60, lead.Notes[0].Pitch);
        Assert.Equal("ら", lead.Notes[0].Lyric);
        Assert.Equal("Harmony", project.Song.Tracks[1].Name);
        Assert.Equal("Rin", project.Song.Tracks[1].Singer);
    }

    [Fact]
    public void Ppsf_save_round_trip_keeps_entries_order_and_unknown_fields()
    {
        string path = Path.Combine(_directory, "edited.ppsf");
        File.Copy(TestPaths.Sample("Piapro-Demo.ppsf"), path);
        var beforeNames = EntryNames(path);
        var beforeBytes = EntryBytes(path);

        var project = PpsfProjectFile.Load(path);
        var track = project.Song.Tracks[0];
        track.Notes[0].Lyric = "さくら";
        track.Notes[0].Pitch = 61;
        track.Notes[1].Start = 2 * Q;
        track.Notes.RemoveAt(2);
        track.Notes.Add(new Note { Start = 3 * Q, Duration = Q, Pitch = 67, Lyric = "新" });

        project.Save();

        Assert.Equal(beforeNames, EntryNames(path));
        var afterBytes = EntryBytes(path);
        Assert.Equal(beforeBytes["audio.wav"], afterBytes["audio.wav"]);
        Assert.Equal(beforeBytes["notes.txt"], afterBytes["notes.txt"]);
        Assert.Equal(beforeBytes["manifest.xml"], afterBytes["manifest.xml"]);

        var root = JsonNode.Parse(afterBytes["ppsf.json"])!.AsObject();
        Assert.Equal("keep-container", root["CustomContainer"]!.GetValue<string>());
        Assert.Equal("gui", root["ppsf"]!["gui_settings"]!["keep"]!.GetValue<string>());
        var events = root["ppsf"]!["project"]!["dvl_track"]![0]!["events"]!.AsArray();
        Assert.Equal(3, events.Count);
        Assert.Equal("keep-note", events[0]!["CustomNote"]!.GetValue<string>());
        Assert.True(root["ppsf"]!["project"]!["dvl_track"]![0]!["mixer"]!["keep"]!.GetValue<bool>());

        var reloaded = PpsfProjectFile.Load(path);
        Assert.Equal(3, reloaded.Song.Tracks[0].Notes.Count);
        Assert.Equal("さくら", reloaded.Song.Tracks[0].Notes.Single(n => n.Pitch == 61).Lyric);
        Assert.Equal(2 * Q, reloaded.Song.Tracks[0].Notes.Single(n => n.Pitch == 62).Start);
        Assert.Equal(3 * Q, reloaded.Song.Tracks[0].Notes.Single(n => n.Pitch == 67).Start);
    }

    [Fact]
    public void Ppsf_plain_json_without_resolution_uses_480()
    {
        string path = TestPaths.Sample("Piapro-Plain.ppsf");
        Assert.Equal(ProjectFormat.PiaproPpsf, ProjectFileIO.DetectFormat(path));

        var project = PpsfProjectFile.Load(path);
        Assert.Contains("plain JSON", project.Shape);
        Assert.False(project.ResolutionWasDeclared);
        Assert.Equal(480, project.Resolution);
        Assert.Equal(90, project.Song.TempoBpm, 3);
        Assert.Equal(3, project.Song.BeatsPerMeasure, 3);
        var track = Assert.Single(project.Song.Tracks);
        Assert.Equal("Plain", track.Name);
        Assert.Equal(65, track.Notes[0].Pitch);
        Assert.Equal("pa", track.Notes[0].Lyric);
    }

    [Fact]
    public void DeepVocal_binary_is_detected_and_read()
    {
        string path = TestPaths.Sample("DeepVocal-Demo.dv");
        Assert.Equal(ProjectFormat.DeepVocalDv, ProjectFileIO.DetectFormat(path));

        var project = Assert.IsType<DeepVocalProjectFile>(ProjectFileIO.Load(path));
        Assert.Contains("binary", project.Shape);
        Assert.Contains("SHARPKEY", project.Shape);
        Assert.Equal("5", project.DeclaredVersion);
        Assert.Equal(480, project.Resolution);
        Assert.False(project.ResolutionWasDeclared);
        Assert.Equal(120, project.Song.TempoBpm, 3);
        Assert.Equal(4, project.Song.BeatsPerMeasure, 3);
        Assert.Equal(2, project.Song.Tracks.Count);

        var lead = project.Song.Tracks[0];
        Assert.Equal("Lead", lead.Name);
        Assert.Equal("Miku", lead.Singer);
        Assert.Equal(3, lead.Notes.Count);
        Assert.Equal(0, lead.Notes[0].Start);
        Assert.Equal(60, lead.Notes[0].Pitch);
        Assert.Equal("ら", lead.Notes[0].Lyric);
        Assert.Equal(Q, lead.Notes[1].Start);
        Assert.Equal("Harmony", project.Song.Tracks[1].Name);
    }

    [Fact]
    public void DeepVocal_save_round_trip_keeps_raw_blocks_and_note_order()
    {
        string path = Path.Combine(_directory, "edited.dv");
        File.Copy(TestPaths.Sample("DeepVocal-Demo.dv"), path);
        byte[] unchanged = File.ReadAllBytes(path);

        var project = DeepVocalProjectFile.Load(path);
        project.Save();
        Assert.Equal(unchanged, File.ReadAllBytes(path));

        project.Song.Tracks[0].Notes[0].Lyric = "edited";
        project.Song.Tracks[0].Notes[0].Pitch = 61;
        project.Song.Tracks[0].Notes[1].Start = 2 * Q;
        project.Song.Tracks[0].Notes.RemoveAt(2);
        project.Song.Tracks[0].Notes.Add(new Note { Start = 3 * Q, Duration = Q, Pitch = 67, Lyric = "new" });
        project.Save();

        var raw = File.ReadAllBytes(path);
        Assert.Equal("SHARPKEY", Encoding.ASCII.GetString(raw, 0, 8));
        Assert.Contains("KEEP-NOTE", Encoding.ASCII.GetString(raw));

        var reloaded = DeepVocalProjectFile.Load(path);
        var notes = reloaded.Song.Tracks[0].Notes;
        Assert.Equal(3, notes.Count);
        Assert.Equal("edited", notes.Single(n => n.Pitch == 61).Lyric);
        Assert.Equal(2 * Q, notes.Single(n => n.Pitch == 62).Start);
        Assert.Equal(3 * Q, notes.Single(n => n.Pitch == 67).Start);
        Assert.Equal("new", notes.Single(n => n.Pitch == 67).Lyric);
    }

    [Fact]
    public void Malformed_layouts_stop_with_an_error()
    {
        var ppsf = Assert.Throws<InvalidDataException>(() =>
            PpsfProjectFile.Load(TestPaths.Sample("Piapro-Broken.ppsf")));
        Assert.Contains("note", ppsf.Message, StringComparison.OrdinalIgnoreCase);

        var deepVocal = Assert.Throws<InvalidDataException>(() =>
            DeepVocalProjectFile.Load(TestPaths.Sample("DeepVocal-Broken.dv")));
        Assert.Contains("vocal track", deepVocal.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Legacy_binary_ppsf_is_detected_but_never_loaded_or_overwritten()
    {
        string path = Path.Combine(_directory, "legacy.ppsf");
        byte[] original = Encoding.ASCII.GetBytes("PPSF legacy binary payload");
        File.WriteAllBytes(path, original);

        Assert.Equal(ProjectFormat.PiaproPpsfLegacy, ProjectFileIO.DetectFormat(path));
        var error = Assert.Throws<InvalidDataException>(() => ProjectFileIO.Load(path));
        Assert.Contains("Old binary", error.Message);
        Assert.Equal(original, File.ReadAllBytes(path));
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
