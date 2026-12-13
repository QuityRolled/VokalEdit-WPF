using VokalEdit.Core.Model;

namespace VokalEdit.Core.Audio;

/// <summary>
/// Merges note events from Basic Pitch with the CREPE pitch curve and applies
/// the preset thresholds, range, snapping, gap and quantise rules.
/// </summary>
public static class NoteMerger
{
    public static IReadOnlyList<DetectedNote> Merge(
        IReadOnlyList<DetectedNote> detected,
        PitchCurveData curve,
        AudioToNotesOptions options,
        TempoMap tempo)
    {
        options.Validate();
        double minLength = options.MinimumNoteLengthMs / 1000.0;
        double minGap = options.MinimumGapMs / 1000.0;

        var notes = detected
            .Where(n => n.Confidence >= options.NoteConfidenceThreshold)
            .Where(n => n.DurationSeconds >= minLength)
            .OrderBy(n => n.StartSeconds)
            .Select(n => n.Clone())
            .ToList();

        // Join short gaps between notes of the same pitch.
        var merged = new List<DetectedNote>();
        foreach (var note in notes)
        {
            if (merged.Count > 0)
            {
                var previous = merged[^1];
                double gap = note.StartSeconds - previous.EndSeconds;
                bool samePitch = Math.Abs(note.MidiPitch - previous.MidiPitch) <= 1;
                if (gap <= minGap && samePitch)
                {
                    previous.EndSeconds = Math.Max(previous.EndSeconds, note.EndSeconds);
                    previous.Confidence = Math.Max(previous.Confidence, note.Confidence);
                    continue;
                }
            }

            merged.Add(note);
        }

        // Give every note the real pitch from the continuous curve.
        foreach (var note in merged)
        {
            double? cents = curve.MedianCents(
                note.StartSeconds, note.EndSeconds, options.PitchConfidenceThreshold);
            double realCents = cents ?? note.Cents;
            if (realCents <= 0)
            {
                realCents = note.MidiPitch * 100.0;
            }

            double midi = realCents / 100.0;
            if (options.SnapToSemitones)
            {
                midi = Math.Round(midi);
                realCents = midi * 100.0;
            }

            note.MidiPitch = Math.Clamp((int)Math.Round(midi), 0, 127);
            note.Cents = realCents;
        }

        merged = merged
            .Where(n => (int)Math.Round(n.Cents / 100.0) >= options.LowestPitch &&
                        (int)Math.Round(n.Cents / 100.0) <= options.HighestPitch)
            .ToList();

        // Quantise start and length on the requested grid.
        foreach (var note in merged)
        {
            long start = (long)tempo.SecondsToBlicks(note.StartSeconds);
            long end = (long)tempo.SecondsToBlicks(note.EndSeconds);
            long grid = GridBlicks(options.Quantize);
            if (grid > 0)
            {
                start = (long)Math.Round(start / (double)grid) * grid;
                long duration = Math.Max(grid, (long)Math.Round((end - start) / (double)grid) * grid);
                end = start + duration;
            }

            note.StartSeconds = tempo.BlicksToSeconds(start);
            note.EndSeconds = tempo.BlicksToSeconds(Math.Max(start + 1, end));
        }

        return merged;
    }

    public static long GridBlicks(QuantizeGrid grid) => grid switch
    {
        QuantizeGrid.Quarter => (long)TempoMap.BlicksPerQuarter,
        QuantizeGrid.Eighth => (long)(TempoMap.BlicksPerQuarter / 2),
        QuantizeGrid.Sixteenth => (long)(TempoMap.BlicksPerQuarter / 4),
        QuantizeGrid.TripletEighth => (long)(TempoMap.BlicksPerQuarter / 3),
        _ => 0
    };
}
