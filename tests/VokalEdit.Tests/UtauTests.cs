using System.Text;
using VokalEdit.Core.Model;
using VokalEdit.Core.Projects;

namespace VokalEdit.Tests;

public class UtauTests : IDisposable
{
    private const long Q = TestConstants.Quarter;
    private readonly string _directory;

    public UtauTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "vokaledit-utau-" + Guid.NewGuid().ToString("N"));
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
    public void ShiftJis_ust_is_detected_and_parsed()
    {
        string path = TestPaths.Sample("Utau-ShiftJis.ust");
        Assert.Equal(ProjectFormat.Ust, ProjectFileIO.DetectFormat(path));

        var project = Assert.IsType<UstProjectFile>(ProjectFileIO.Load(path));
        var track = Assert.Single(project.Song.Tracks);
        Assert.Equal(4, track.Notes.Count); // the Lyric=R block is a rest, not a note
        Assert.Equal("ら", track.Notes[0].Lyric);
        Assert.Equal(60, track.Notes[0].Pitch);
        Assert.Equal(UstTiming.TicksToBlicks(1680), track.Notes[3].Start); // 3 x 480 ticks, then a 240-tick rest
        Assert.Equal("れ", track.Notes[3].Lyric);
        Assert.Equal(120, project.Song.TempoBpm, 3);
    }

    [Fact]
    public void Utf8_ust_is_detected_and_parsed()
    {
        string path = TestPaths.Sample("Utau-Utf8.ust");
        Assert.Equal(ProjectFormat.Ust, ProjectFileIO.DetectFormat(path));

        var project = UstProjectFile.Load(path);
        var notes = project.Song.Tracks[0].Notes;
        Assert.Equal(3, notes.Count);
        Assert.Equal("çiçek", notes[0].Lyric);
        Assert.Equal("güneş", notes[1].Lyric);
        Assert.Equal(96, project.Song.TempoBpm, 3);
    }

    [Fact]
    public void ShiftJis_save_keeps_the_encoding_and_unknown_data()
    {
        string path = Path.Combine(_directory, "shift-jis.ust");
        File.Copy(TestPaths.Sample("Utau-ShiftJis.ust"), path);

        var project = UstProjectFile.Load(path);
        project.Song.Tracks[0].Notes[0].Lyric = "桜";
        project.Song.Tracks[0].Notes[0].Pitch = 61;
        project.Save();

        byte[] bytes = File.ReadAllBytes(path);
        string text = Encoding.GetEncoding(932).GetString(bytes);
        Assert.Contains("Lyric=桜", text);
        Assert.Contains("NoteNum=61", text);
        Assert.Contains("Comment=この行は保存される", text);
        Assert.Contains("CustomField=keep-this", text);
        Assert.Contains("PreUtterance=25.5", text);
        Assert.Contains("[#TRACK0000END]", text);
        Assert.Contains("\r\n", text);

        // Still Shift-JIS, not silently turned into UTF-8.
        Assert.Throws<DecoderFallbackException>(() =>
            new UTF8Encoding(false, true).GetString(bytes));

        var reloaded = UstProjectFile.Load(path);
        Assert.Equal("桜", reloaded.Song.Tracks[0].Notes[0].Lyric);
    }

    [Fact]
    public void Utf8_save_stays_utf8_and_keeps_unknown_fields()
    {
        string path = Path.Combine(_directory, "utf8.ust");
        File.Copy(TestPaths.Sample("Utau-Utf8.ust"), path);

        var project = UstProjectFile.Load(path);
        project.Song.Tracks[0].Notes[1].Lyric = "yıldız";
        project.Save();

        string text = File.ReadAllText(path, new UTF8Encoding(false, true));
        Assert.Contains("Lyric=yıldız", text);
        Assert.Contains("UnknownUtf8Field=korunur", text);
        Assert.DoesNotContain("\r\n", text);
        Assert.Equal("yıldız", UstProjectFile.Load(path).Song.Tracks[0].Notes[1].Lyric);
    }

    [Fact]
    public void Ust_save_adds_and_removes_notes_and_keeps_timing()
    {
        string path = Path.Combine(_directory, "edited.ust");
        File.Copy(TestPaths.Sample("Utau-ShiftJis.ust"), path);

        var project = UstProjectFile.Load(path);
        var track = project.Song.Tracks[0];
        track.Notes[1].Lyric = "編集";
        track.Notes.RemoveAt(2);
        track.Notes.Add(new Note
        {
            Start = 5 * Q,
            Duration = Q,
            Pitch = 70,
            Lyric = "新"
        });

        project.Save();

        var reloaded = UstProjectFile.Load(path);
        var notes = reloaded.Song.Tracks[0].Notes;
        Assert.Equal(4, notes.Count);
        Assert.Equal("編集", notes[1].Lyric);
        Assert.Equal(70, notes[3].Pitch);
        Assert.Equal(5 * Q, notes[3].Start);

        string text = Encoding.GetEncoding(932).GetString(File.ReadAllBytes(path));
        Assert.Contains("Lyric=R", text); // generated rest keeps the gap
        Assert.Contains("[#TRACK0000]", text);
        Assert.Contains("[#TRACK0000END]", text);
    }

    [Fact]
    public void Utf16_ust_detection_and_save_keep_the_bom()
    {
        string path = Path.Combine(_directory, "utf16.ust");
        string text = "[#VERSION]\r\nVersion=0.4.0.0\r\n[#SETTING]\r\nTempo=100.00\r\n" +
                      "[#TRACK0000]\r\n[#0000]\r\nLength=480\r\nLyric=あ\r\nNoteNum=60\r\n[#TRACK0000END]\r\n";
        File.WriteAllBytes(path, new byte[] { 0xFF, 0xFE }
            .Concat(Encoding.Unicode.GetBytes(text)).ToArray());

        Assert.Equal(ProjectFormat.Ust, ProjectFileIO.DetectFormat(path));
        var project = UstProjectFile.Load(path);
        Assert.Equal("あ", project.Song.Tracks[0].Notes[0].Lyric);

        project.Song.Tracks[0].Notes[0].Lyric = "い";
        project.Save();

        byte[] saved = File.ReadAllBytes(path);
        Assert.Equal(0xFF, saved[0]);
        Assert.Equal(0xFE, saved[1]);
        string decoded = Encoding.Unicode.GetString(saved, 2, saved.Length - 2);
        Assert.Contains("Lyric=い", decoded);
        Assert.Equal("い", UstProjectFile.Load(path).Song.Tracks[0].Notes[0].Lyric);
    }

    [Fact]
    public void Ust_multiple_tracks_are_kept_separate()
    {
        string path = Path.Combine(_directory, "two-tracks.ust");
        File.WriteAllText(path, """
            [#VERSION]
            Version=0.4.0.0
            [#SETTING]
            Tempo=120.00
            Tracks=2
            [#TRACK0000]
            [#0000]
            Length=480
            Lyric=いち
            NoteNum=60
            [#TRACK0000END]
            [#TRACK0001]
            [#0000]
            Length=960
            Lyric=に
            NoteNum=64
            [#TRACK0001END]
            """.Replace("\\r\\n", "\r\n"));

        var project = UstProjectFile.Load(path);
        Assert.Equal(2, project.Song.Tracks.Count);
        Assert.Equal("いち", project.Song.Tracks[0].Notes[0].Lyric);
        Assert.Equal(2 * UstTiming.TicksToBlicks(480), project.Song.Tracks[1].Notes[0].Duration);

        project.Song.Tracks[1].Notes[0].Lyric = "にほん";
        project.Save();

        var reloaded = UstProjectFile.Load(path);
        Assert.Equal(2, reloaded.Song.Tracks.Count);
        Assert.Equal("いち", reloaded.Song.Tracks[0].Notes[0].Lyric);
        Assert.Equal("にほん", reloaded.Song.Tracks[1].Notes[0].Lyric);
    }

    [Fact]
    public void Ustx_is_detected_and_parsed()
    {
        string path = TestPaths.Sample("OpenUtau-Demo.ustx");
        Assert.Equal(ProjectFormat.Ustx, ProjectFileIO.DetectFormat(path));

        var project = Assert.IsType<UstxProjectFile>(ProjectFileIO.Load(path));
        Assert.Equal(2, project.Song.Tracks.Count);
        Assert.Equal("Lead", project.Song.Tracks[0].Name);
        Assert.Equal(2, project.Song.Tracks[0].Notes.Count);
        Assert.Equal("ら", project.Song.Tracks[0].Notes[0].Lyric);
        Assert.Single(project.Song.Tracks[1].Notes);
        Assert.Equal(UstTiming.TicksToBlicks(960), project.Song.Tracks[1].Notes[0].Start);
        Assert.Equal(120, project.Song.TempoBpm, 3);
        Assert.Equal(4, project.Song.BeatsPerMeasure);
    }

    [Fact]
    public void Ustx_save_edits_notes_and_keeps_key_order_and_unknown_data()
    {
        string path = Path.Combine(_directory, "edited.ustx");
        File.Copy(TestPaths.Sample("OpenUtau-Demo.ustx"), path);

        var project = UstxProjectFile.Load(path);
        var track = project.Song.Tracks[0];
        track.Notes[0].Lyric = "歌";
        track.Notes[1].Start = Q;
        track.Notes[1].Pitch = 63;
        track.Notes.Add(new Note
        {
            Start = 4 * Q,
            Duration = Q,
            Pitch = 65,
            Lyric = "新"
        });
        project.Song.Tracks[1].Notes[0].Duration = Q / 2;

        project.Save();

        string text = File.ReadAllText(path, Encoding.UTF8);
        Assert.StartsWith("name: USTX Demo", text); // no document marker, original root first
        Assert.Contains("x_project_tag: keep-project", text);
        Assert.Contains("x_note_tag: keep-note", text);
        Assert.Contains("ustx_version: \"0.6\"", text);

        int leadIndex = text.IndexOf("lyric: 歌", StringComparison.Ordinal);
        Assert.True(leadIndex > 0);
        int noteStart = text.LastIndexOf("- position:", leadIndex, StringComparison.Ordinal);
        string noteBlock = text[noteStart..(text.IndexOf("  - position:", leadIndex, StringComparison.Ordinal) is var next && next > 0 ? next : leadIndex + 400)];
        Assert.True(noteBlock.IndexOf("position:", StringComparison.Ordinal) < noteBlock.IndexOf("duration:", StringComparison.Ordinal));
        Assert.True(noteBlock.IndexOf("duration:", StringComparison.Ordinal) < noteBlock.IndexOf("tone:", StringComparison.Ordinal));
        Assert.True(noteBlock.IndexOf("tone:", StringComparison.Ordinal) < noteBlock.IndexOf("lyric:", StringComparison.Ordinal));

        var reloaded = UstxProjectFile.Load(path);
        Assert.Equal(3, reloaded.Song.Tracks[0].Notes.Count);
        Assert.Equal("歌", reloaded.Song.Tracks[0].Notes[0].Lyric);
        Assert.Equal(63, reloaded.Song.Tracks[0].Notes[1].Pitch);
        Assert.Equal(Q, reloaded.Song.Tracks[0].Notes[1].Start);
        Assert.Equal("新", reloaded.Song.Tracks[0].Notes[2].Lyric);
        Assert.Equal(Q / 2, reloaded.Song.Tracks[1].Notes[0].Duration);

        byte[] bytes = File.ReadAllBytes(path);
        Assert.True(bytes.Length > 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
    }

    [Fact]
    public void Ustx_new_notes_on_a_track_without_a_part_get_one()
    {
        string path = Path.Combine(_directory, "no-part.ustx");
        File.WriteAllText(path, """
            ustx_version: "0.6"
            resolution: 480
            tempos:
            - position: 0
              bpm: 120
            time_signatures:
            - bar_position: 0
              beat_per_bar: 4
              beat_unit: 4
            tracks:
            - track_name: Empty
              singer: Example
            voice_parts: []
            """);

        var project = UstxProjectFile.Load(path);
        Assert.Empty(project.Song.Tracks[0].Notes);

        project.Song.Tracks[0].Notes.Add(new Note
        {
            Start = Q,
            Duration = Q,
            Pitch = 67,
            Lyric = "la"
        });
        project.Save();

        var reloaded = UstxProjectFile.Load(path);
        Assert.Single(reloaded.Song.Tracks[0].Notes);
        Assert.Equal(67, reloaded.Song.Tracks[0].Notes[0].Pitch);
        Assert.Equal(Q, reloaded.Song.Tracks[0].Notes[0].Start);
    }

    [Fact]
    public void Malformed_projects_reports_an_error()
    {
        string ust = Path.Combine(_directory, "broken.ust");
        File.WriteAllText(ust, "[#VERSION]\nVersion=0.4\n[#TRACK0000]\n[#0000]\nLength=abc\nLyric=ら\n");
        Assert.Equal(ProjectFormat.Ust, ProjectFileIO.DetectFormat(ust));
        Assert.Throws<InvalidDataException>(() => UstProjectFile.Load(ust));

        string badYaml = Path.Combine(_directory, "broken.ustx");
        File.WriteAllText(badYaml, "ustx_version: \"0.6\"\nvoice_parts: [oops\n");
        Assert.Equal(ProjectFormat.Ustx, ProjectFileIO.DetectFormat(badYaml));
        Assert.Throws<InvalidDataException>(() => UstxProjectFile.Load(badYaml));

        string unknown = Path.Combine(_directory, "unknown.txt");
        File.WriteAllText(unknown, "hello");
        Assert.Equal(ProjectFormat.Unknown, ProjectFileIO.DetectFormat(unknown));
        Assert.Throws<InvalidDataException>(() => ProjectFileIO.Load(unknown));
    }

    [Theory]
    [InlineData(480, 120, 500.0)]
    [InlineData(960, 120, 1000.0)]
    [InlineData(480, 96, 625.0)]
    public void Ust_ticks_convert_to_milliseconds_with_tempo(long ticks, double bpm, double milliseconds)
    {
        Assert.Equal(milliseconds, UstTiming.TicksToMilliseconds(ticks, bpm), 3);
        Assert.Equal(ticks, UstTiming.MillisecondsToTicks(milliseconds, bpm));
    }

    [Fact]
    public void Ust_tick_and_blick_conversions_round_trip()
    {
        Assert.Equal(Q, UstTiming.TicksToBlicks(480));
        Assert.Equal(480, UstTiming.BlicksToTicks(Q));
        Assert.Equal(Q * 3 / 2, UstTiming.MillisecondsToBlicks(750, 120));
    }
}
