namespace VokalEdit.Core.Audio;

public enum QuantizeGrid
{
    Off,
    Quarter,
    Eighth,
    Sixteenth,
    TripletEighth
}

/// <summary>All settings used by the two-stage audio-to-notes analysis.</summary>
public sealed class AudioToNotesOptions
{
    public double PitchConfidenceThreshold { get; set; } = 0.5;
    public double NoteConfidenceThreshold { get; set; } = 0.5;
    public double MinimumNoteLengthMs { get; set; } = 80;
    public double MinimumGapMs { get; set; } = 50;
    public int LowestPitch { get; set; } = 36;
    public int HighestPitch { get; set; } = 96;
    public bool SnapToSemitones { get; set; } = true;
    public double VibratoSmoothing { get; set; } = 0.3;
    public double SilenceGateDb { get; set; } = -45;
    public QuantizeGrid Quantize { get; set; } = QuantizeGrid.Off;
    public double PitchCurveSmoothing { get; set; } = 0.5;

    public AudioToNotesOptions Clone() => (AudioToNotesOptions)MemberwiseClone();

    public void Validate()
    {
        PitchConfidenceThreshold = Math.Clamp(PitchConfidenceThreshold, 0, 1);
        NoteConfidenceThreshold = Math.Clamp(NoteConfidenceThreshold, 0, 1);
        MinimumNoteLengthMs = Math.Clamp(MinimumNoteLengthMs, 10, 5000);
        MinimumGapMs = Math.Clamp(MinimumGapMs, 0, 2000);
        LowestPitch = Math.Clamp(LowestPitch, 0, 127);
        HighestPitch = Math.Clamp(HighestPitch, LowestPitch, 127);
        VibratoSmoothing = Math.Clamp(VibratoSmoothing, 0, 1);
        SilenceGateDb = Math.Clamp(SilenceGateDb, -100, -1);
        PitchCurveSmoothing = Math.Clamp(PitchCurveSmoothing, 0, 1);
    }
}

public sealed record AudioPreset(string Name, AudioToNotesOptions Options);

public static class AudioPresetCatalog
{
    public const string CleanVocal = "Clean vocal";
    public const string NoisyMixed = "Noisy / mixed music";
    public const string RapSpoken = "Rap / spoken";
    public const string InstrumentMelody = "Instrument / melody";
    public const string Custom = "Custom";

    public static IReadOnlyList<string> Names { get; } = new[]
    {
        CleanVocal, NoisyMixed, RapSpoken, InstrumentMelody, Custom
    };

    public static AudioToNotesOptions Create(string name)
    {
        return name switch
        {
            CleanVocal => new AudioToNotesOptions
            {
                PitchConfidenceThreshold = 0.45,
                NoteConfidenceThreshold = 0.45,
                MinimumNoteLengthMs = 80,
                MinimumGapMs = 50,
                LowestPitch = 36,
                HighestPitch = 96,
                SnapToSemitones = true,
                VibratoSmoothing = 0.25,
                SilenceGateDb = -45,
                Quantize = QuantizeGrid.Off,
                PitchCurveSmoothing = 0.45
            },
            NoisyMixed => new AudioToNotesOptions
            {
                PitchConfidenceThreshold = 0.65,
                NoteConfidenceThreshold = 0.60,
                MinimumNoteLengthMs = 100,
                MinimumGapMs = 80,
                LowestPitch = 36,
                HighestPitch = 96,
                SnapToSemitones = true,
                VibratoSmoothing = 0.55,
                SilenceGateDb = -35,
                Quantize = QuantizeGrid.Off,
                PitchCurveSmoothing = 0.7
            },
            RapSpoken => new AudioToNotesOptions
            {
                PitchConfidenceThreshold = 0.55,
                NoteConfidenceThreshold = 0.50,
                MinimumNoteLengthMs = 60,
                MinimumGapMs = 30,
                LowestPitch = 24,
                HighestPitch = 84,
                SnapToSemitones = false,
                VibratoSmoothing = 0.15,
                SilenceGateDb = -40,
                Quantize = QuantizeGrid.Sixteenth,
                PitchCurveSmoothing = 0.3
            },
            InstrumentMelody => new AudioToNotesOptions
            {
                PitchConfidenceThreshold = 0.55,
                NoteConfidenceThreshold = 0.45,
                MinimumNoteLengthMs = 50,
                MinimumGapMs = 40,
                LowestPitch = 21,
                HighestPitch = 108,
                SnapToSemitones = true,
                VibratoSmoothing = 0.35,
                SilenceGateDb = -50,
                Quantize = QuantizeGrid.Off,
                PitchCurveSmoothing = 0.4
            },
            _ => new AudioToNotesOptions()
        };
    }

    public static AudioPreset Get(string name) => new(name, Create(name));
}
