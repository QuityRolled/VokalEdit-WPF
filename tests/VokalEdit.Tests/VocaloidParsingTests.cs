using System.Xml.Linq;
using VokalEdit.Core.Model;
using VokalEdit.Core.Projects;

namespace VokalEdit.Tests;

public class VocaloidParsingTests
{
    private const long Q = TestConstants.Quarter;

    [Fact]
    public void VsQ3_sample_is_detected_and_parsed()
    {
        string path = TestPaths.Sample("Vocaloid3-Ballad.vsqx");

        Assert.Equal(ProjectFormat.VocaloidVsq3, ProjectFileIO.DetectFormat(path));

        var project = Assert.IsType<VocaloidProjectFile>(ProjectFileIO.Load(path));
        Assert.Equal(VocaloidVariant.VsQ3, project.Variant);
        Assert.Equal(480, project.Resolution);
        Assert.Single(project.Song.Tracks);

        var track = project.Song.Tracks[0];
        Assert.Equal("Lead Vocal", track.Name);
        Assert.Equal(8, track.Notes.Count);
        Assert.Equal(new[] { 60, 62, 64, 67, 69, 67, 64, 62 }, track.Notes.Select(n => n.Pitch).ToArray());
        Assert.Equal(new[] { "mer", "ha", "ba", "lar", "gö", "nül", "den", "de" }, track.Notes.Select(n => n.Lyric).ToArray());
        Assert.Equal(0L, track.Notes[0].Start);
        Assert.Equal(Q, track.Notes[0].Duration);
        Assert.Equal(4 * Q, track.Notes[4].Start);

        Assert.Equal(96, project.Song.TempoBpm, 3);
        Assert.Equal(104, project.Song.Tempo.BpmAt(project.TicksToBlicks(3840)), 3);
        Assert.Equal(4.0, project.Song.BeatsPerMeasure);
    }

    [Fact]
    public void VsQ3_pitch_control_points_are_converted_to_cents()
    {
        var project = VocaloidProjectFile.Load(TestPaths.Sample("Vocaloid3-Ballad.vsqx"));
        var track = project.Song.Tracks[0];

        long position = project.TicksToBlicks(480);
        double cents = track.GroupPitchDelta.Evaluate(position);

        // PIT 1024 with PBS 2: 1024 / 8192 * 2 semitones = 25 cents.
        Assert.Equal(25, cents, 3);
        Assert.Equal(0, track.GroupPitchDelta.Evaluate(0), 3);
        Assert.Equal(0, track.GroupPitchDelta.Evaluate(project.TicksToBlicks(960)), 3);
    }

    [Fact]
    public void VsQ4_sample_uses_compact_tags_and_part_offsets()
    {
        string path = TestPaths.Sample("Vocaloid4-Chorus.vsqx");
        Assert.Equal(ProjectFormat.VocaloidVsq4, ProjectFileIO.DetectFormat(path));

        var project = VocaloidProjectFile.Load(path);
        Assert.Equal(2, project.Song.Tracks.Count);

        var lead = project.Song.Tracks[0];
        Assert.Equal("Lead", lead.Name);
        Assert.Equal(5, lead.Notes.Count);
        Assert.Equal("sen", lead.Notes[0].Lyric);
        Assert.Equal(4 * Q, lead.Notes[0].Start); // part starts at tick 1920
        Assert.Equal(new[] { 64, 65, 67, 64, 62 }, lead.Notes.Select(n => n.Pitch).ToArray());

        var harmony = project.Song.Tracks[1];
        Assert.Equal(3, harmony.Notes.Count);
        Assert.Equal(new[] { 52, 53, 55 }, harmony.Notes.Select(n => n.Pitch).ToArray());

        Assert.Equal(120, project.Song.TempoBpm, 3);
        Assert.Equal(132, project.Song.Tempo.BpmAt(project.TicksToBlicks(3840)), 3);

        // cc P with value 2048 and PBS 2 gives 50 cents at that point.
        Assert.Equal(50, lead.GroupPitchDelta.Evaluate(project.TicksToBlicks(1920 + 480)), 3);
    }

    [Fact]
    public void VsQ_xml_sample_is_detected_and_parsed()
    {
        string path = TestPaths.Sample("Vocaloid2-Demo.vsq");
        Assert.Equal(ProjectFormat.VocaloidVsq, ProjectFileIO.DetectFormat(path));

        var project = VocaloidProjectFile.Load(path);
        Assert.Equal(VocaloidVariant.VsQ2Xml, project.Variant);

        var track = project.Song.Tracks[0];
        Assert.Equal(4, track.Notes.Count);
        Assert.Equal("vo", track.Notes[0].Lyric);
        Assert.Equal(120, project.Song.TempoBpm, 3);
        Assert.Equal("VSQ3",
            XDocument.Load(path).Root!.Elements().First(e => e.Name.LocalName == "VSQVersion").Value);
    }

    [Fact]
    public void VsQ_pitch_bend_points_are_read()
    {
        var project = VocaloidProjectFile.Load(TestPaths.Sample("Vocaloid2-Demo.vsq"));
        var track = project.Song.Tracks[0];

        // BP 4096 at tick 240 with sensitivity 2 = 100 cents.
        Assert.Equal(100, track.GroupPitchDelta.Evaluate(project.TicksToBlicks(240)), 3);
    }

    [Fact]
    public void Tick_conversion_respects_the_file_resolution()
    {
        string directory = Path.Combine(Path.GetTempPath(), "vokaledit-resolution-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "resolution960.vsq");
        File.WriteAllText(path, MinimalVsq(resolution: 960, noteStartTick: 960, noteDurationTicks: 960));

        try
        {
            var project = VocaloidProjectFile.Load(path);

            Assert.Equal(960, project.Resolution);
            Assert.Equal(Q, project.TicksToBlicks(960)); // 960 ticks at 960 per quarter = one quarter
            Assert.Equal(960, project.BlicksToTicks(Q));
            Assert.Equal(Q, project.Song.Tracks[0].Notes[0].Start);
            Assert.Equal(Q, project.Song.Tracks[0].Notes[0].Duration);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Format_detection_uses_content_not_the_extension()
    {
        string directory = Path.Combine(Path.GetTempPath(), "vokaledit-detect-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string wrongName = Path.Combine(directory, "project.svp");
            File.Copy(TestPaths.Sample("Vocaloid3-Ballad.vsqx"), wrongName);
            Assert.Equal(ProjectFormat.VocaloidVsq3, ProjectFileIO.DetectFormat(wrongName));

            string svpAsVsqx = Path.Combine(directory, "project.vsqx");
            File.Copy(TestPaths.Sample("Studio1-Ballad.svp"), svpAsVsqx);
            Assert.Equal(ProjectFormat.SynthesizerV, ProjectFileIO.DetectFormat(svpAsVsqx));
            Assert.IsType<VokalEdit.Core.Svp.SvpProjectFile>(ProjectFileIO.Load(svpAsVsqx));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Truncated_midi_vsq_is_rejected_with_a_clear_error()
    {
        string directory = Path.Combine(Path.GetTempPath(), "vokaledit-binary-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "old.vsq");
        File.WriteAllBytes(path, new byte[] { 0x4D, 0x54, 0x68, 0x64, 0, 0, 0, 6 });

        try
        {
            var error = Assert.Throws<InvalidDataException>(() => ProjectFileIO.Load(path));
            Assert.Contains("MIDI", error.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Malformed_vocaloid_files_throw_invalid_data()
    {
        string directory = Path.Combine(Path.GetTempPath(), "vokaledit-bad-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string brokenXml = Path.Combine(directory, "broken.vsqx");
            File.WriteAllText(brokenXml, "<vsq4><masterTrack>");
            Assert.Throws<InvalidDataException>(() => VocaloidProjectFile.Load(brokenXml));

            string wrongRoot = Path.Combine(directory, "wrong.vsqx");
            File.WriteAllText(wrongRoot, "<?xml version=\"1.0\"?><html><body/></html>");
            Assert.Throws<InvalidDataException>(() => ProjectFileIO.Load(wrongRoot));

            string noMaster = Path.Combine(directory, "nomaster.vsq");
            File.WriteAllText(noMaster, "<?xml version=\"1.0\"?><vsq><vsTrack/></vsq>");
            Assert.Throws<InvalidDataException>(() => VocaloidProjectFile.Load(noMaster));

            string emptyZip = Path.Combine(directory, "empty.vsqx");
            using (var archive = System.IO.Compression.ZipFile.Open(emptyZip, System.IO.Compression.ZipArchiveMode.Create))
            {
                archive.CreateEntry("readme.txt");
            }

            Assert.Throws<InvalidDataException>(() => VocaloidProjectFile.Load(emptyZip));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Missing_resolution_defaults_to_480()
    {
        string directory = Path.Combine(Path.GetTempPath(), "vokaledit-default-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "default.vsq");
        File.WriteAllText(path, MinimalVsq(resolution: null, noteStartTick: 480, noteDurationTicks: 480));

        try
        {
            var project = VocaloidProjectFile.Load(path);
            Assert.Equal(480, project.Resolution);
            Assert.Equal(Q, project.Song.Tracks[0].Notes[0].Start);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    internal static string MinimalVsq(int? resolution, long noteStartTick, long noteDurationTicks)
    {
        string resolutionXml = resolution is null ? string.Empty : $"<resolution>{resolution}</resolution>";
        return $"""
            <?xml version="1.0" encoding="UTF-8" standalone="no"?>
            <vsq xmlns="http://www.yamaha.co.jp/vocaloid/schema/vsq/">
              <VSQVersion>VSQ3</VSQVersion>
              <masterTrack>
                <seqName>Minimal</seqName>
                {resolutionXml}
                <timeSig><posMes>0</posMes><nume>4</nume><denomi>4</denomi></timeSig>
                <tempo><posTick>0</posTick><bpm>12000</bpm></tempo>
              </masterTrack>
              <vsTrack>
                <vsTrackNo>0</vsTrackNo>
                <trackName>Track 1</trackName>
                <comment></comment>
                <musicalPart>
                  <posTick>0</posTick>
                  <playTime>1920</playTime>
                  <partName>Part</partName>
                  <comment></comment>
                  <note>
                    <posTick>{noteStartTick}</posTick>
                    <durTick>{noteDurationTicks}</durTick>
                    <noteNum>60</noteNum>
                    <velocity>64</velocity>
                    <lyric>a</lyric>
                    <phn></phn>
                  </note>
                </musicalPart>
              </vsTrack>
            </vsq>
            """;
    }
}
