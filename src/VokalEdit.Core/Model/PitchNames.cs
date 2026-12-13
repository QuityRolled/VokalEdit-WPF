namespace VokalEdit.Core.Model;

public static class PitchNames
{
    private static readonly string[] Names = { "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B" };

    /// <summary>MIDI pitch number to name, for example 60 becomes C4.</summary>
    public static string Name(int midiPitch)
    {
        int pitch = Math.Clamp(midiPitch, 0, 127);
        int octave = pitch / 12 - 1;
        return Names[pitch % 12] + octave;
    }

    public static bool IsBlackKey(int midiPitch)
    {
        int step = ((midiPitch % 12) + 12) % 12;
        return step is 1 or 3 or 6 or 8 or 10;
    }

    public static double Frequency(int midiPitch) => 440.0 * Math.Pow(2.0, (midiPitch - 69) / 12.0);

    public static double Frequency(double midiPitch) => 440.0 * Math.Pow(2.0, (midiPitch - 69) / 12.0);
}
