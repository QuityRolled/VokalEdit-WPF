namespace VokalEdit.Core.Audio;

/// <summary>A note found by the note detector, before it is merged with the pitch curve.</summary>
public sealed class DetectedNote
{
    public double StartSeconds { get; set; }
    public double EndSeconds { get; set; }
    public int MidiPitch { get; set; }
    public double Cents { get; set; }
    public double Confidence { get; set; }

    public double DurationSeconds => Math.Max(0, EndSeconds - StartSeconds);

    public DetectedNote Clone() => new()
    {
        StartSeconds = StartSeconds,
        EndSeconds = EndSeconds,
        MidiPitch = MidiPitch,
        Cents = Cents,
        Confidence = Confidence
    };
}
