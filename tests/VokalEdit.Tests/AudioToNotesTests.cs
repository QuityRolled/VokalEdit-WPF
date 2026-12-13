using VokalEdit.Core.Audio;
using VokalEdit.Core.Model;

namespace VokalEdit.Tests;

public class AudioToNotesTests
{
    private static readonly TempoMap Tempo = new();

    [Fact]
    public void Downmix_averages_all_channels()
    {
        var mono = Resampler.Downmix(new[] { 0.5f, 0.5f, -0.5f, 0.5f }, 2);
        Assert.Equal(new[] { 0.5f, 0f }, mono);
    }

    [Fact]
    public void Resampling_keeps_a_sine_wave_at_the_right_pitch()
    {
        var source = Sine(440, 1.0, 44_100);
        var resampled = new AudioBuffer(source, 44_100).ResampleTo(16_000);

        Assert.InRange(resampled.Samples.Length, 15_900, 16_100);
        var curve = new DspPitchDetector().Detect(resampled, new AudioToNotesOptions());
        double median = curve.Frames
            .Where(f => f.Confidence > 0.5)
            .Select(f => f.Cents)
            .OrderBy(c => c)
            .ElementAt(curve.Frames.Count(f => f.Confidence > 0.5) / 2);
        Assert.InRange(median, 6880, 6920); // MIDI 69 is 6900 cents
    }

    [Fact]
    public void Frames_are_ten_milliseconds_apart_and_centered()
    {
        var curve = new DspPitchDetector().Detect(
            new AudioBuffer(Sine(220, 0.5, 16_000), 16_000),
            new AudioToNotesOptions());
        Assert.True(curve.Frames.Count > 20);
        Assert.Equal(0.032, curve.Frames[0].TimeSeconds, 3);
        Assert.Equal(0.01, curve.Frames[1].TimeSeconds - curve.Frames[0].TimeSeconds, 3);
    }

    [Fact]
    public void Note_merger_joins_small_gaps_and_uses_the_pitch_curve()
    {
        var notes = new[]
        {
            Detected(0.0, 0.20, 60, 0.9),
            Detected(0.21, 0.40, 60, 0.9)
        };
        var curve = new PitchCurveData(new[]
        {
            new PitchFrame(0.05, 6100, 0.9),
            new PitchFrame(0.30, 6100, 0.9)
        });

        var options = new AudioToNotesOptions
        {
            SnapToSemitones = false,
            MinimumGapMs = 50,
            MinimumNoteLengthMs = 50
        };
        var merged = NoteMerger.Merge(notes, curve, options, Tempo);

        var note = Assert.Single(merged);
        Assert.Equal(61, note.MidiPitch);
        Assert.Equal(6100, note.Cents, 3);
        Assert.Equal(0.40, note.EndSeconds, 3);
    }

    [Fact]
    public void Semitone_snapping_rounds_the_real_pitch()
    {
        var notes = new[] { Detected(0.0, 0.2, 60, 0.9) };
        var curve = new PitchCurveData(new[] { new PitchFrame(0.1, 6140, 0.9) });

        var off = NoteMerger.Merge(notes, curve, new AudioToNotesOptions { SnapToSemitones = false }, Tempo);
        var on = NoteMerger.Merge(notes, curve, new AudioToNotesOptions { SnapToSemitones = true }, Tempo);

        Assert.Equal(61, off[0].MidiPitch);
        Assert.Equal(6140, off[0].Cents, 3);
        Assert.Equal(61, on[0].MidiPitch);
        Assert.Equal(6100, on[0].Cents, 3);
    }

    [Theory]
    [InlineData(QuantizeGrid.Quarter, 0.5)]
    [InlineData(QuantizeGrid.Eighth, 0.25)]
    [InlineData(QuantizeGrid.Sixteenth, 0.25)]
    [InlineData(QuantizeGrid.TripletEighth, 1.0 / 3.0)]
    public void Quantise_grid_snaps_start_and_length(QuantizeGrid grid, double expected)
    {
        var notes = new[] { Detected(0.01, 0.26, 60, 0.9) };
        var options = new AudioToNotesOptions
        {
            Quantize = grid,
            SnapToSemitones = true,
            MinimumNoteLengthMs = 10
        };
        var merged = NoteMerger.Merge(notes, new PitchCurveData(Array.Empty<PitchFrame>()), options, Tempo);

        var note = Assert.Single(merged);
        Assert.Equal(0, note.StartSeconds, 3);
        Assert.Equal(expected, note.DurationSeconds, 3);
    }

    [Fact]
    public void Silence_gate_mutes_quiet_frames()
    {
        var samples = new float[32_000];
        for (int i = 0; i < 16_000; i++)
        {
            samples[i] = (float)(0.5 * Math.Sin(2 * Math.PI * 440 * i / 16_000.0));
        }

        var gated = SilenceGate.Apply(new AudioBuffer(samples, 16_000), -40);
        Assert.Contains(gated.Samples.Take(16_000), value => Math.Abs(value) > 0.01);
        Assert.All(gated.Samples.Skip(17_000), value => Assert.Equal(0, value));
    }

    [Fact]
    public void Presets_change_the_thresholds_and_custom_presets_round_trip()
    {
        var clean = AudioPresetCatalog.Create(AudioPresetCatalog.CleanVocal);
        var noisy = AudioPresetCatalog.Create(AudioPresetCatalog.NoisyMixed);
        Assert.True(noisy.PitchConfidenceThreshold > clean.PitchConfidenceThreshold);
        Assert.True(noisy.SilenceGateDb > clean.SilenceGateDb);

        string path = Path.Combine(Path.GetTempPath(), "vokaledit-preset-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var store = new PresetStore(path);
            var custom = clean.Clone();
            custom.MinimumNoteLengthMs = 123;
            store.SaveCustom("My preset", custom);

            var loaded = Assert.Single(store.LoadCustom());
            Assert.Equal("My preset", loaded.Name);
            Assert.Equal(123, loaded.Options.MinimumNoteLengthMs, 3);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Synthetic_sine_becomes_one_note_at_MIDI_69()
    {
        var audio = new AudioBuffer(Sine(440, 1.0, 16_000), 16_000);
        var analyzer = new AudioToNotesAnalyzer(new DspPitchDetector(), new EnergyNoteDetector());
        var options = AudioPresetCatalog.Create(AudioPresetCatalog.CleanVocal);

        var result = await analyzer.AnalyzeAsync(
            audio, options, OnnxDevice.Cpu, Tempo);

        var note = Assert.Single(result.Notes);
        Assert.Equal(69, note.MidiPitch);
        Assert.InRange(note.Cents, 6880, 6920);
        Assert.InRange(note.DurationSeconds, 0.5, 1.1);

        var song = result.CreateSong();
        Assert.Single(song.Tracks);
        Assert.Equal(69, song.Tracks[0].Notes[0].Pitch);
        Assert.False(song.Tracks[0].GroupPitchDelta.IsEmpty);
    }

    [Fact]
    public async Task Real_models_are_skipped_when_the_files_are_absent()
    {
        if (!ModelFiles.Exists(ModelFiles.Crepe) || !ModelFiles.Exists(ModelFiles.BasicPitch))
        {
            return;
        }

        var audio = new AudioBuffer(Sine(440, 1.0, 16_000), 16_000);
        var analyzer = new AudioToNotesAnalyzer();
        var result = await analyzer.AnalyzeAsync(
            audio, AudioPresetCatalog.Create(AudioPresetCatalog.CleanVocal), OnnxDevice.Cpu, Tempo);
        Assert.NotEmpty(result.Notes);
    }

    private static DetectedNote Detected(double start, double end, int midi, double confidence) => new()
    {
        StartSeconds = start,
        EndSeconds = end,
        MidiPitch = midi,
        Cents = midi * 100.0,
        Confidence = confidence
    };

    private static float[] Sine(double frequency, double seconds, int sampleRate)
    {
        var samples = new float[(int)(seconds * sampleRate)];
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] = (float)(0.5 * Math.Sin(2 * Math.PI * frequency * i / sampleRate));
        }

        return samples;
    }
}
