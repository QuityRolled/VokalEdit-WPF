using VokalEdit.Core.Model;

namespace VokalEdit.Core.Projects;

/// <summary>
/// UTAU stores Length in ticks (480 ticks per quarter note) and
/// PreUtterance in milliseconds. The editor uses blicks internally.
/// </summary>
public static class UstTiming
{
    public const int TicksPerQuarter = 480;

    public static long TicksToBlicks(long ticks) =>
        (long)Math.Round(ticks * (TempoMap.BlicksPerQuarter / TicksPerQuarter), MidpointRounding.AwayFromZero);

    public static long BlicksToTicks(long blicks) =>
        (long)Math.Round(blicks * (TicksPerQuarter / TempoMap.BlicksPerQuarter), MidpointRounding.AwayFromZero);

    /// <summary>Milliseconds for a tick length at a given tempo.</summary>
    public static double TicksToMilliseconds(long ticks, double bpm) =>
        bpm <= 0 ? 0 : ticks / (double)TicksPerQuarter * (60_000.0 / bpm);

    /// <summary>Ticks for a millisecond length at a given tempo.</summary>
    public static long MillisecondsToTicks(double milliseconds, double bpm) =>
        bpm <= 0 ? 0 : (long)Math.Round(milliseconds * bpm / 60_000.0 * TicksPerQuarter, MidpointRounding.AwayFromZero);

    /// <summary>Blicks for a millisecond length at a given tempo.</summary>
    public static long MillisecondsToBlicks(double milliseconds, double bpm) =>
        TicksToBlicks(MillisecondsToTicks(milliseconds, bpm));
}
