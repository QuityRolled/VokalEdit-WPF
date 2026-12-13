using VokalEdit.Core.Model;

namespace VokalEdit.Core.Audio;

/// <summary>
/// Runs the two stages: CREPE pitch tracking and Basic Pitch note detection,
/// then merges them into editable notes. The detectors can be replaced for
/// tests, so no model file is needed in CI.
/// </summary>
public sealed class AudioToNotesAnalyzer
{
    private readonly IPitchDetector? _pitchDetector;
    private readonly INoteDetector? _noteDetector;
    private readonly string? _modelsDirectory;

    public AudioToNotesAnalyzer(
        IPitchDetector? pitchDetector = null,
        INoteDetector? noteDetector = null,
        string? modelsDirectory = null)
    {
        _pitchDetector = pitchDetector;
        _noteDetector = noteDetector;
        _modelsDirectory = modelsDirectory;
    }

    public async Task<AudioToNotesResult> AnalyzeAsync(
        AudioBuffer audio,
        AudioToNotesOptions options,
        OnnxDevice device,
        TempoMap tempo,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        options.Validate();
        progress?.Report(0.02);

        var gated = SilenceGate.Apply(audio, options.SilenceGateDb);
        var pitchDetector = _pitchDetector ??
            new CrepePitchDetector(ModelFiles.PathFor(ModelFiles.Crepe, _modelsDirectory), device);
        var noteDetector = _noteDetector ??
            new BasicPitchNoteDetector(ModelFiles.PathFor(ModelFiles.BasicPitch, _modelsDirectory), device);

        var pitchProgress = new Progress<double>(value => progress?.Report(0.05 + value * 0.55));
        var noteProgress = new Progress<double>(value => progress?.Report(0.60 + value * 0.30));

        var pitchTask = pitchDetector.DetectAsync(gated, options, pitchProgress, cancellationToken);
        var noteTask = noteDetector.DetectAsync(gated, options, noteProgress, cancellationToken);
        await Task.WhenAll(pitchTask, noteTask).ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();
        var curve = pitchTask.Result
            .Smooth(options.PitchCurveSmoothing)
            .SmoothVibrato(options.VibratoSmoothing);
        var notes = NoteMerger.Merge(noteTask.Result, curve, options, tempo);
        progress?.Report(1);
        return new AudioToNotesResult(notes, curve, gated, tempo);
    }
}
