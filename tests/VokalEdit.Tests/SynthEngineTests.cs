using System.Text;
using System.Text.Json;
using VokalEdit.Core.Model;
using VokalEdit.Core.Synth;

namespace VokalEdit.Tests;

public class SynthEngineTests
{
    private const string Profile = """
        {
          "name": "Test Voice",
          "vendor": "Example",
          "language": "japanese",
          "support_languages": ["japanese", "english"],
          "acoustic": "2c233d8e9b19f1f4dc0276ba3a5542c1",
          "vocoder": "b0dbc93ad9636601a8a24425788a884e",
          "duration": "7b0ea690ada94b4484b50d9d64a21cae",
          "f0": "dcee89442f69984189a5b2aedbf9f090"
        }
        """;

    private static string TempFolder()
    {
        string path = Path.Combine(Path.GetTempPath(), "vokaledit-synth-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    [Fact]
    public void Request_json_carries_blicks_tempo_and_notes()
    {
        var song = new Song { Tempo = new TempoMap(new[] { new TempoPoint(0, 120) }) };
        var track = new SongTrack { Name = "Lead" };
        track.Notes.Add(new Note { Start = 0, Duration = TestConstants.Quarter, Pitch = 64, Lyric = "ka" });
        song.Tracks.Add(track);

        string request = NativeSynthEngine.BuildRequest(song, new SynthRenderOptions
        {
            VoiceBankPath = @"C:\banks\test",
            ModelsRoot = @"C:\models",
            PhonemeDataFolder = @"C:\SynthV\resources",
            Threads = 6,
            OutputPath = @"C:\out\render.wav"
        });

        using var document = JsonDocument.Parse(request);
        var root = document.RootElement;
        Assert.Equal(@"C:\banks\test", root.GetProperty("voice_bank_path").GetString());
        Assert.Equal(@"C:\models", root.GetProperty("models_root").GetString());
        Assert.Equal(6, root.GetProperty("threads").GetInt32());
        Assert.Equal(@"C:\out\render.wav", root.GetProperty("output_path").GetString());

        var score = root.GetProperty("score");
        Assert.Equal(TempoMap.BlicksPerQuarter, score.GetProperty("resolution").GetDouble());
        Assert.Equal(120, score.GetProperty("tempo")[0].GetProperty("bpm").GetDouble());

        var note = score.GetProperty("tracks")[0].GetProperty("notes")[0];
        Assert.Equal(64, note.GetProperty("pitch").GetInt32());
        Assert.Equal("ka", note.GetProperty("lyric").GetString());
        Assert.Equal(TestConstants.Quarter, note.GetProperty("duration").GetDouble());
        Assert.Equal(JsonValueKind.Array, note.GetProperty("pitch_bends").ValueKind);
    }

    [Fact]
    public void Scanner_calls_out_the_missing_f0_model()
    {
        string bank = TempFolder();
        string models = TempFolder();
        File.WriteAllText(Path.Combine(bank, "info.1.0.0.nofs"), Profile);

        foreach (string role in new[] { "acoustic", "duration", "vocoder" })
        {
            Directory.CreateDirectory(Path.Combine(models, role));
            string hash = role switch
            {
                "acoustic" => "2c233d8e9b19f1f4dc0276ba3a5542c1",
                "duration" => "7b0ea690ada94b4484b50d9d64a21cae",
                _ => "b0dbc93ad9636601a8a24425788a884e"
            };
            File.WriteAllText(Path.Combine(models, role, hash + ".dnni"), "model");
        }

        var status = VoiceBankScanner.Inspect(bank, models);

        Assert.False(status.Ready);
        Assert.Equal("Test Voice", status.Name);
        Assert.Contains("missing model: f0", status.StatusText);
        Assert.Equal(VoiceBankKind.ProfileJson, status.Kind);

        Directory.Delete(bank, true);
        Directory.Delete(models, true);
    }

    [Fact]
    public void Scanner_reports_ready_when_all_four_models_are_there()
    {
        string bank = TempFolder();
        string models = TempFolder();
        File.WriteAllText(Path.Combine(bank, "info.1.0.0.nofs"), Profile);

        foreach (string role in VoiceBankScanner.ModelRoles)
        {
            Directory.CreateDirectory(Path.Combine(models, role));
            string hash = role switch
            {
                "acoustic" => "2c233d8e9b19f1f4dc0276ba3a5542c1",
                "duration" => "7b0ea690ada94b4484b50d9d64a21cae",
                "f0" => "dcee89442f69984189a5b2aedbf9f090",
                _ => "b0dbc93ad9636601a8a24425788a884e"
            };
            File.WriteAllText(Path.Combine(models, role, hash + ".dnni"), "model");
        }

        var status = VoiceBankScanner.Inspect(bank, models);

        Assert.True(status.Ready);
        Assert.Equal("Ready", status.StatusText);
        Assert.Contains("english", status.SupportLanguages);

        Directory.Delete(bank, true);
        Directory.Delete(models, true);
    }

    [Fact]
    public void Shared_models_are_found_above_a_bank_folder()
    {
        string root = TempFolder();
        string models = Path.Combine(root, "models");
        Directory.CreateDirectory(Path.Combine(models, "acoustic"));
        Directory.CreateDirectory(Path.Combine(models, "f0"));
        File.WriteAllText(Path.Combine(models, "acoustic", "a.dnni"), "x");
        string bank = Path.Combine(root, "databases", "Kasane Teto");
        Directory.CreateDirectory(bank);

        string? found = SharedModelLocator.FromBankFolder(bank);

        Assert.Equal(models, found);
        Assert.True(SharedModelLocator.LooksLikeModelsRoot(models));
        Assert.Equal(models, SharedModelLocator.FromBankFolder(Path.Combine(root, "databases")));

        Directory.Delete(root, true);
    }

    [Fact]
    public void Phoneme_detection_accepts_the_clf_data_folder_itself()
    {
        string root = TempFolder();
        string clf = Path.Combine(root, "clf-data");
        Directory.CreateDirectory(clf);
        File.WriteAllText(Path.Combine(clf, "japanese-romaji-phones.txt"), "a");

        string line = VoiceBankScanner.DescribePhonemeData(clf, out string? dataFolder);

        Assert.Equal(clf, dataFolder);
        Assert.Contains("Found phoneme data", line);

        Directory.Delete(root, true);
    }

    [Fact]
    public void Wav_reader_reads_16_bit_mono_samples()
    {
        string path = Path.Combine(Path.GetTempPath(), "vokaledit-wav-" + Guid.NewGuid().ToString("N") + ".wav");
        var samples = new short[] { 0, 16384, -32768, 8192 };
        using (var stream = new FileStream(path, FileMode.Create))
        using (var writer = new BinaryWriter(stream))
        {
            int dataBytes = samples.Length * 2;
            writer.Write(Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(36 + dataBytes);
            writer.Write(Encoding.ASCII.GetBytes("WAVE"));
            writer.Write(Encoding.ASCII.GetBytes("fmt "));
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(44100);
            writer.Write(44100 * 2);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write(Encoding.ASCII.GetBytes("data"));
            writer.Write(dataBytes);
            foreach (short sample in samples)
            {
                writer.Write(sample);
            }
        }

        var audio = SynthRenderService.ReadWav(path);

        Assert.Equal(44100, audio.SampleRate);
        Assert.Equal(samples.Length, audio.Samples.Length);
        Assert.Equal(0f, audio.Samples[0]);
        Assert.True(audio.Samples[2] <= -0.99f);

        File.Delete(path);
    }
}
