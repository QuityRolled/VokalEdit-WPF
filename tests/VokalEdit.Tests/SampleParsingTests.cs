using System.Text.Json.Nodes;
using VokalEdit.Core.Svp;

namespace VokalEdit.Tests;

public class SampleParsingTests
{
    public static TheoryData<string> AllSamples => new()
    {
        "Studio1-Ballad.svp",
        "Studio2-Chorus.svp",
        "Studio2-Zipped.svp",
        "Utf16-Demo.svp",
        "Plain-Project.json"
    };

    [Theory]
    [MemberData(nameof(AllSamples))]
    public void Every_sample_parses_and_has_notes(string name)
    {
        var project = SvpProjectFile.Load(TestPaths.Sample(name));

        Assert.True(project.Version > 0);
        Assert.NotEmpty(project.Song.Tracks);
        Assert.NotEmpty(project.Song.AllNotes);
        Assert.All(project.Song.Tracks, track =>
            Assert.All(track.Notes, note => Assert.False(string.IsNullOrWhiteSpace(note.Lyric))));
    }

    [Fact]
    public void Studio1_ballad_reads_tempo_notes_and_curves()
    {
        var project = SvpProjectFile.Load(TestPaths.Sample("Studio1-Ballad.svp"));
        var song = project.Song;

        Assert.Equal(110, project.Version);
        Assert.Single(song.Tracks);
        Assert.Equal("Lead Vocal", song.Tracks[0].Name);
        Assert.Equal(96, song.Tempo.InitialBpm);
        Assert.Equal(104, song.Tempo.BpmAt(TestConstants.Bar * 3));

        var track = song.Tracks[0];
        Assert.Equal(8, track.Notes.Count);
        Assert.Equal(new[] { 60, 62, 64, 67, 69, 67, 64, 62 }, track.Notes.Select(n => n.Pitch).ToArray());
        Assert.Equal("mer", track.Notes[0].Lyric);
        Assert.Equal("de", track.Notes[^1].Lyric);
        Assert.Equal(TestConstants.Bar + 3 * TestConstants.Quarter + 2 * TestConstants.Quarter, track.Notes[^1].End);
        Assert.False(track.GroupPitchDelta.IsEmpty);
        Assert.False(track.TrackPitchDelta.IsEmpty);
        Assert.Equal("Example Voice", track.Singer);
    }

    [Fact]
    public void Studio2_chorus_merges_all_group_references()
    {
        var project = SvpProjectFile.Load(TestPaths.Sample("Studio2-Chorus.svp"));
        var song = project.Song;

        Assert.Equal(201, project.Version); // the newest auto-save chunk wins
        Assert.Equal(3, song.Tracks.Count);

        var lead = song.Tracks[0];
        Assert.Equal(8, lead.Notes.Count);
        Assert.Equal("bir", lead.Notes[0].Lyric);
        Assert.Equal("sen", lead.Notes[4].Lyric);
        Assert.Equal(TestConstants.Bar, lead.Notes[4].Start);
        Assert.Empty(lead.PitchControls); // the first group has no absolute pitch line

        var harmony = song.Tracks[1];
        Assert.Equal(4, harmony.Notes.Count);
        Assert.Equal(4, harmony.PitchControls.Count);
        Assert.Equal(new[] { 52, 53, 55, 52 }, harmony.Notes.Select(n => n.Pitch).ToArray());
        Assert.Equal(TestConstants.Bar, harmony.Notes[0].Start);

        Assert.True(song.Tracks[2].IsInstrumental);
        Assert.Empty(song.Tracks[2].Notes);

        Assert.Equal(132, song.Tempo.BpmAt(TestConstants.Bar * 2));
        Assert.Equal(2, song.TimeSignatures.Count); // sample writes two meters
    }

    [Fact]
    public void Zipped_sample_is_detected_as_zip()
    {
        var project = SvpProjectFile.Load(TestPaths.Sample("Studio2-Zipped.svp"));

        Assert.Equal(SvpStorage.ZipArchive, project.Container.Storage);
        Assert.Equal(3, project.Container.ZipEntries.Count);
        Assert.Contains(project.Container.ZipEntries, e => e.Name == "notes/readme.txt");
        Assert.Equal(8, project.Song.Tracks[0].Notes.Count);
    }

    [Fact]
    public void Nul_separated_sample_keeps_its_old_chunk()
    {
        var project = SvpProjectFile.Load(TestPaths.Sample("Studio2-Chorus.svp"));

        Assert.Contains('\0', project.Container.Text);
        Assert.Contains("old chunk", project.Container.Text);
    }

    [Fact]
    public void Utf16_sample_is_detected()
    {
        var project = SvpProjectFile.Load(TestPaths.Sample("Utf16-Demo.svp"));

        Assert.True(project.Container.HasBom);
        Assert.Equal("utf-16", project.Container.Encoding.WebName);
        Assert.Equal(8, project.Song.Tracks[0].Notes.Count);
    }

    [Fact]
    public void Garbage_file_is_rejected_with_a_clear_error()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vokaledit-bad-{Guid.NewGuid():N}.svp");
        File.WriteAllText(path, "{\"hello\": 1}");
        try
        {
            Assert.Throws<InvalidDataException>(() => SvpProjectFile.Load(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}

internal static class TestConstants
{
    public const long Quarter = 705_600_000;
    public const long Bar = Quarter * 4;
}

internal static class TestPaths
{
    public static string Sample(string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "samples", name);
        if (File.Exists(path))
        {
            return path;
        }

        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "samples", name);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException($"Sample not found: {name}");
    }
}
