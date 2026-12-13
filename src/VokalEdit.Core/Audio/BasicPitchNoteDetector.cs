using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace VokalEdit.Core.Audio;

/// <summary>
/// Spotify Basic Pitch (nmp.onnx). The model reads 22.05 kHz mono audio and
/// returns note, onset and contour tensors. Note and onset are decoded into
/// note events; the CREPE stage later replaces the quantised pitch.
/// </summary>
public sealed class BasicPitchNoteDetector : INoteDetector
{
    private const int ModelSampleRate = 22_050;
    private const int DefaultWindow = 43_844;

    private readonly string _modelPath;
    private readonly OnnxDevice _device;

    public BasicPitchNoteDetector(string modelPath, OnnxDevice device = OnnxDevice.Auto)
    {
        _modelPath = modelPath;
        _device = device;
    }

    public Task<IReadOnlyList<DetectedNote>> DetectAsync(
        AudioBuffer audio,
        AudioToNotesOptions options,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(_modelPath))
        {
            throw new ModelMissingException(ModelFiles.BasicPitch, _modelPath);
        }

        return Task.Run(() => Detect(audio, options, progress, cancellationToken), cancellationToken);
    }

    public IReadOnlyList<DetectedNote> Detect(
        AudioBuffer audio,
        AudioToNotesOptions options,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (audio.SampleRate != ModelSampleRate)
        {
            audio = audio.ResampleTo(ModelSampleRate);
        }

        using var session = OnnxSessionFactory.Create(_modelPath, _device);
        string inputName = session.InputMetadata.Keys.First();
        var inputInfo = session.InputMetadata[inputName];
        int window = ResolveWindow(inputInfo.Dimensions);
        int windowSamples = window;

        var notes = new List<DetectedNote>();
        int chunkCount = Math.Max(1, (int)Math.Ceiling(audio.Samples.Length / (double)windowSamples));
        for (int chunk = 0; chunk < chunkCount; chunk++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int start = chunk * windowSamples;
            int available = Math.Max(0, Math.Min(windowSamples, audio.Samples.Length - start));
            if (available == 0)
            {
                break;
            }

            var samples = new float[windowSamples];
            Array.Copy(audio.Samples, start, samples, 0, available);
            double chunkStartSeconds = start / (double)ModelSampleRate;

            var tensor = CreateInputTensor(inputInfo.Dimensions, samples);
            using var results = session.Run(new[] { NamedOnnxValue.CreateFromTensor(inputName, tensor) });
            var outputs = results
                .Select(result => (Name: result.Name, Tensor: result.AsTensor<float>()))
                .ToArray();

            var pitchOutputs = outputs
                .Where(output => output.Tensor.Dimensions.Length >= 2 &&
                                 output.Tensor.Dimensions[^1] == 88)
                .ToArray();
            if (pitchOutputs.Length < 2)
            {
                throw new InvalidDataException(
                    "The Basic Pitch model gave an unexpected output. Use the official nmp.onnx model.");
            }

            // nmp.onnx order: StatefulPartitionedCall:2 is onset, :1 is note.
            var noteTensor = pitchOutputs
                .FirstOrDefault(output => output.Name.Contains("note", StringComparison.OrdinalIgnoreCase))
                .Tensor ?? pitchOutputs[^1].Tensor;
            var onsetTensor = pitchOutputs
                .FirstOrDefault(output => output.Name.Contains("onset", StringComparison.OrdinalIgnoreCase))
                .Tensor ?? pitchOutputs[0].Tensor;

            DecodeChunk(
                noteTensor, onsetTensor, chunkStartSeconds,
                windowSamples / (double)ModelSampleRate, options, notes);

            progress?.Report((chunk + 1) / (double)chunkCount);
        }

        progress?.Report(1);
        return notes;
    }

    private static int ResolveWindow(int[] dimensions)
    {
        foreach (int dimension in dimensions)
        {
            if (dimension > 1024 && dimension < 1_000_000)
            {
                return dimension;
            }
        }

        return DefaultWindow;
    }

    private static DenseTensor<float> CreateInputTensor(int[] dimensions, float[] samples)
    {
        if (dimensions.Length == 3)
        {
            var tensor = new DenseTensor<float>(new[] { 1, samples.Length, 1 });
            for (int i = 0; i < samples.Length; i++)
            {
                tensor[0, i, 0] = samples[i];
            }

            return tensor;
        }

        var flat = new DenseTensor<float>(new[] { 1, samples.Length });
        for (int i = 0; i < samples.Length; i++)
        {
            flat[0, i] = samples[i];
        }

        return flat;
    }

    private static void DecodeChunk(
        Tensor<float> noteTensor,
        Tensor<float> onsetTensor,
        double chunkStartSeconds,
        double chunkSeconds,
        AudioToNotesOptions options,
        List<DetectedNote> notes)
    {
        var noteDimensions = noteTensor.Dimensions;
        var onsetDimensions = onsetTensor.Dimensions;
        if (noteDimensions.Length < 2 || onsetDimensions.Length < 2)
        {
            return;
        }

        int frames = Math.Min(noteDimensions[^2], onsetDimensions[^2]);
        int bins = Math.Min(noteDimensions[^1], onsetDimensions[^1]);
        double frameSeconds = frames <= 0 ? 0.01 : chunkSeconds / frames;
        double noteThreshold = options.NoteConfidenceThreshold;
        double pitchThreshold = options.PitchConfidenceThreshold;

        for (int bin = 0; bin < bins; bin++)
        {
            int startFrame = -1;
            double best = 0;
            for (int frame = 0; frame < frames; frame++)
            {
                double onset = onsetTensor[0, frame, bin];
                double note = noteTensor[0, frame, bin];
                if (startFrame < 0)
                {
                    if (onset >= noteThreshold && onset >= pitchThreshold * 0.8)
                    {
                        startFrame = frame;
                        best = Math.Max(onset, note);
                    }
                }
                else
                {
                    best = Math.Max(best, note);
                    bool silent = note < noteThreshold * 0.55;
                    bool last = frame == frames - 1;
                    if (silent || last)
                    {
                        AddNote(notes, bin, startFrame, frame, chunkStartSeconds, frameSeconds, best);
                        startFrame = -1;
                        best = 0;
                    }
                }
            }

            if (startFrame >= 0)
            {
                AddNote(notes, bin, startFrame, frames - 1, chunkStartSeconds, frameSeconds, best);
            }
        }
    }

    private static void AddNote(
        List<DetectedNote> notes,
        int bin,
        int startFrame,
        int endFrame,
        double chunkStartSeconds,
        double frameSeconds,
        double confidence)
    {
        if (endFrame <= startFrame)
        {
            return;
        }

        notes.Add(new DetectedNote
        {
            StartSeconds = chunkStartSeconds + startFrame * frameSeconds,
            EndSeconds = chunkStartSeconds + endFrame * frameSeconds,
            MidiPitch = 21 + bin,
            Cents = (21 + bin) * 100.0,
            Confidence = Math.Clamp(confidence, 0, 1)
        });
    }
}
