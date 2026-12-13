using System.Text;
using VokalEdit.Core.Model;
using VokalEdit.Core.Projects;

namespace VokalEdit.Tests;

public class MidiTests : IDisposable
{
    private const long Q = TestConstants.Quarter;
    private readonly string _directory;

    public MidiTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "vokaledit-midi-" + Guid.NewGuid().ToString("N"));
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
    public void Format1_midi_is_detected_and_read_with_running_status()
    {
        string path = TestPaths.Sample("Midi-Ballad.mid");
        Assert.Equal(ProjectFormat.Midi, ProjectFileIO.DetectFormat(path));

        var project = Assert.IsType<MidiProjectFile>(ProjectFileIO.Load(path));
        Assert.Equal(1, project.SmfFormat);
        Assert.Equal("480 ticks/quarter", project.DivisionDescription);
        var track = Assert.Single(project.Song.Tracks);
        Assert.Equal("Lead Vocal", track.Name);
        Assert.Equal(4, track.Notes.Count);
        Assert.Equal(new[] { 60, 62, 64, 67 }, track.Notes.Select(n => n.Pitch).ToArray());
        Assert.Equal(new[] { "mer", "ha", "ba", "lar" }, track.Notes.Select(n => n.Lyric).ToArray());
        Assert.Equal(120, project.Song.TempoBpm, 3);
        Assert.Equal(100, project.Song.Tempo.BpmAt(2 * Q), 3);
        Assert.Equal(4, project.Song.TimeSignatures[0].Numerator);
        Assert.Equal(4, project.Song.BeatsPerMeasure);
    }

    [Fact]
    public void Format1_save_keeps_format_events_and_chunks()
    {
        string path = Path.Combine(_directory, "ballad.mid");
        File.Copy(TestPaths.Sample("Midi-Ballad.mid"), path);

        var project = MidiProjectFile.Load(path);
        project.Song.Tracks[0].Notes[0].Lyric = "sev";
        project.Song.Tracks[0].Notes[1].Start = 2 * Q;
        project.Song.Tracks[0].Notes[1].Pitch = 63;
        project.Save();

        byte[] saved = File.ReadAllBytes(path);
        Assert.Equal((byte)'M', saved[0]);
        Assert.Contains("Xtra", Encoding.ASCII.GetString(saved));
        Assert.Contains("Section A", Encoding.ASCII.GetString(saved));
        Assert.Contains("(c) VokalEdit sample", Encoding.ASCII.GetString(saved));
        Assert.Contains("vendor-meta", Encoding.ASCII.GetString(saved));
        Assert.True(ContainsBytes(saved, new byte[] { 0x7D, 0x01, 0x02 }));
        Assert.True(ContainsBytes(saved, new byte[] { 0xB0, 0x40, 0x7F }));
        Assert.True(ContainsBytes(saved, new byte[] { 0xE0, 0x00, 0x40 }));

        var reloaded = MidiProjectFile.Load(path);
        Assert.Equal(1, reloaded.SmfFormat);
        Assert.Equal("sev", reloaded.Song.Tracks[0].Notes[0].Lyric);
        Assert.Equal(63, reloaded.Song.Tracks[0].Notes[1].Pitch);
        Assert.Equal(2 * Q, reloaded.Song.Tracks[0].Notes[1].Start);
        Assert.Equal(100, reloaded.Song.Tempo.BpmAt(2 * Q), 3);
    }

    [Fact]
    public void Format0_midi_and_velocity_zero_note_off_are_read()
    {
        string path = TestPaths.Sample("Midi-Format0.mid");
        Assert.Equal(ProjectFormat.Midi, ProjectFileIO.DetectFormat(path));

        var project = MidiProjectFile.Load(path);
        Assert.Equal(0, project.SmfFormat);
        Assert.Equal("96 ticks/quarter", project.DivisionDescription);
        var notes = Assert.Single(project.Song.Tracks).Notes;
        Assert.Equal(3, notes.Count);
        Assert.Equal(new[] { "one", "two", "three" }, notes.Select(n => n.Lyric).ToArray());
        Assert.Equal(96, project.BlicksToTicks(notes[1].Duration));
        Assert.Equal(3, project.Song.BeatsPerMeasure);
    }

    [Fact]
    public void Smpte_division_is_read_and_kept_on_save()
    {
        string path = Path.Combine(_directory, "smpte.mid");
        File.Copy(TestPaths.Sample("Midi-Smpte.mid"), path);

        var project = MidiProjectFile.Load(path);
        Assert.Contains("25 fps", project.DivisionDescription);
        var notes = Assert.Single(project.Song.Tracks).Notes;
        Assert.Equal(3, notes.Count);
        Assert.Equal(new[] { "smpte", "time", "code" }, notes.Select(n => n.Lyric).ToArray());
        Assert.Equal(1000, project.BlicksToTicks(notes[1].Start));

        project.Song.Tracks[0].Notes[0].Lyric = "edited";
        project.Save();

        var reloaded = MidiProjectFile.Load(path);
        Assert.Contains("25 fps", reloaded.DivisionDescription);
        Assert.Equal(3, reloaded.Song.Tracks[0].Notes.Count);
        Assert.Equal("edited", reloaded.Song.Tracks[0].Notes[0].Lyric);
    }

    [Fact]
    public void Lyrics_move_with_edited_notes_and_stay_matched()
    {
        string path = Path.Combine(_directory, "lyrics.mid");
        File.Copy(TestPaths.Sample("Midi-Format0.mid"), path);

        var project = MidiProjectFile.Load(path);
        var note = project.Song.Tracks[0].Notes[0];
        note.Lyric = "moved";
        note.Start = Q;
        project.Save();

        var reloaded = MidiProjectFile.Load(path);
        var moved = reloaded.Song.Tracks[0].Notes.Single(n => n.Lyric == "moved");
        Assert.Equal(Q, moved.Start);
    }

    [Fact]
    public void Binary_vsq_is_detected_and_reads_ini_notes()
    {
        string path = TestPaths.Sample("Vocaloid2-Binary.vsq");
        Assert.Equal(ProjectFormat.VocaloidVsqBinary, ProjectFileIO.DetectFormat(path));

        var project = Assert.IsType<MidiProjectFile>(ProjectFileIO.Load(path));
        Assert.True(project.IsVsqBinary);
        Assert.Equal(1, project.SmfFormat);
        var track = Assert.Single(project.Song.Tracks);
        Assert.Equal("Voice1", track.Name);
        Assert.Equal(3, track.Notes.Count);
        Assert.Equal(new[] { 60, 62, 64 }, track.Notes.Select(n => n.Pitch).ToArray());
        Assert.Equal(new[] { "ら", "らら", "る" }, track.Notes.Select(n => n.Lyric).ToArray());
        Assert.Equal(4 * Q, track.Notes[0].Start);
        Assert.Equal(120, project.Song.TempoBpm, 3);
    }

    [Fact]
    public void Binary_vsq_save_updates_ini_notes_and_keeps_the_vsq_shape()
    {
        string path = Path.Combine(_directory, "binary.vsq");
        File.Copy(TestPaths.Sample("Vocaloid2-Binary.vsq"), path);

        var project = MidiProjectFile.Load(path);
        var track = project.Song.Tracks[0];
        track.Notes[0].Lyric = "桜";
        track.Notes[0].Pitch = 61;
        track.Notes[1].Start += 2 * Q;
        track.Notes.Add(new Note
        {
            Start = 8 * Q,
            Duration = Q,
            Pitch = 67,
            Lyric = "新"
        });
        project.Save();

        Assert.Equal(ProjectFormat.VocaloidVsqBinary, ProjectFileIO.DetectFormat(path));
        var reloaded = MidiProjectFile.Load(path);
        var reloadedTrack = Assert.Single(reloaded.Song.Tracks);
        Assert.Equal(4, reloadedTrack.Notes.Count);
        Assert.Equal("桜", reloadedTrack.Notes[0].Lyric);
        Assert.Equal(61, reloadedTrack.Notes[0].Pitch);
        Assert.Equal(7 * Q, reloadedTrack.Notes.Single(n => n.Pitch == 62).Start);
        Assert.Contains(reloadedTrack.Notes, n => n.Lyric == "新" && n.Pitch == 67);

        byte[] bytes = File.ReadAllBytes(path);
        string text = Encoding.GetEncoding(932).GetString(bytes);
        Assert.Contains("DM:0000:", text);
        Assert.Contains("Type=Anote", text);
        Assert.Contains("L0=\"", text);
        Assert.Contains("ら", text);
        Assert.Contains("[Mixer]", text); // untouched VSQ parameters

        var map = FindTextMeta(bytes);
        Assert.Contains(map, data => data.Contains("L0=\"", StringComparison.Ordinal));
    }

    [Fact]
    public void Plain_smf_with_vsq_chunk_reads_midi_notes_and_keeps_the_chunk()
    {
        string path = Path.Combine(_directory, "chunk.mid");
        File.Copy(TestPaths.Sample("Midi-VsqChunk.mid"), path);

        Assert.Equal(ProjectFormat.VocaloidVsqBinary, ProjectFileIO.DetectFormat(path));
        var project = MidiProjectFile.Load(path);
        var track = Assert.Single(project.Song.Tracks);
        Assert.Single(track.Notes);
        Assert.Equal("chunk", track.Notes[0].Lyric);

        track.Notes[0].Lyric = "kept";
        project.Save();

        Assert.Contains("keep-chunk", Encoding.ASCII.GetString(File.ReadAllBytes(path)));
        Assert.Equal("kept", MidiProjectFile.Load(path).Song.Tracks[0].Notes[0].Lyric);
    }

    [Fact]
    public void Saving_more_than_once_does_not_duplicate_notes()
    {
        string midi = Path.Combine(_directory, "twice.mid");
        File.Copy(TestPaths.Sample("Midi-Ballad.mid"), midi);
        var midiProject = MidiProjectFile.Load(midi);
        midiProject.Song.Tracks[0].Notes[0].Lyric = "twice";
        midiProject.Save();
        midiProject.Save();
        Assert.Equal(4, MidiProjectFile.Load(midi).Song.Tracks[0].Notes.Count);

        string vsq = Path.Combine(_directory, "twice.vsq");
        File.Copy(TestPaths.Sample("Vocaloid2-Binary.vsq"), vsq);
        var vsqProject = MidiProjectFile.Load(vsq);
        vsqProject.Song.Tracks[0].Notes[0].Lyric = "二度";
        vsqProject.Save();
        vsqProject.Save();
        var reloaded = MidiProjectFile.Load(vsq);
        Assert.Equal(3, reloaded.Song.Tracks[0].Notes.Count);
        Assert.Equal("二度", reloaded.Song.Tracks[0].Notes[0].Lyric);
    }

    [Fact]
    public void Broken_midi_is_reported()
    {
        string path = Path.Combine(_directory, "broken.mid");
        File.WriteAllBytes(path, new byte[] { (byte)'M', (byte)'T', (byte)'h', (byte)'d', 0, 0, 0, 6, 0, 1, 0, 1, 0, 0 });

        Assert.Equal(ProjectFormat.Midi, ProjectFileIO.DetectFormat(path));
        Assert.Throws<InvalidDataException>(() => MidiProjectFile.Load(path));
    }

    private static bool ContainsBytes(byte[] haystack, byte[] needle)
    {
        for (int i = 0; i + needle.Length <= haystack.Length; i++)
        {
            bool match = true;
            for (int j = 0; j < needle.Length; j++)
            {
                if (haystack[i + j] != needle[j])
                {
                    match = false;
                    break;
                }
            }

            if (match)
            {
                return true;
            }
        }

        return false;
    }

    private static List<string> FindTextMeta(byte[] bytes)
    {
        var result = new List<string>();
        for (int i = 0; i + 2 < bytes.Length; i++)
        {
            if (bytes[i] == 0xFF && bytes[i + 1] == 0x01)
            {
                int length = bytes[i + 2];
                if (i + 3 + length <= bytes.Length)
                {
                    Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                    result.Add(Encoding.GetEncoding(932).GetString(bytes, i + 3, length));
                }
            }
        }

        return result;
    }
}
