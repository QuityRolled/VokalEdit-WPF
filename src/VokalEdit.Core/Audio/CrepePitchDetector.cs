using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace VokalEdit.Core.Audio;

/// <summary>
/// CREPE full, 1024-sample frames at 16 kHz. The ONNX graph returns 360
/// sigmoid pitch bins. A weighted local average around the peak gives a
/// sub-bin pitch, and the peak value is the confidence.
/// </summary>
public sealed class CrepePitchDetector : IPitchDetector
{
    public const int FrameSize = 1024;
    public const int HopSize = 160;
    public const int Bins = 360;
    private const int BatchFrames = 64;
    private const double FirstBinCents = 1997.3794084376191;
    private const double CentsPerBin = 7180.0 / 359.0;

    private readonly string _modelPath;
    private readonly OnnxDevice _device;

    public CrepePitchDetector(string modelPath, OnnxDevice device = OnnxDevice.Auto)
    {
        _modelPath = modelPath;
        _device = device;
    }

    public Task<PitchCurveData> DetectAsync(
        AudioBuffer audio,
        AudioToNotesOptions options,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(_modelPath))
        {
            throw new ModelMissingException(ModelFiles.Crepe, _modelPath);
        }

        return Task.Run(() => Detect(audio, progress, cancellationToken), cancellationToken);
    }

    public PitchCurveData Detect(
        AudioBuffer audio,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (audio.SampleRate != 16_000)
        {
            audio = audio.ResampleTo(16_000);
        }

        int paddedLength = audio.Samples.Length + 2 * (FrameSize / 2);
        var padded = new float[paddedLength];
        Array.Copy(audio.Samples, 0, padded, FrameSize / 2, audio.Samples.Length);

        int frameCount = Math.Max(1, (paddedLength - FrameSize) / HopSize + 1);
        var frames = new List<PitchFrame>(frameCount);

        using var session = OnnxSessionFactory.Create(_modelPath, _device);
        string inputName = session.InputMetadata.Keys.First();
        string outputName = session.OutputMetadata.Keys.First();

        for (int batchStart = 0; batchStart < frameCount; batchStart += BatchFrames)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = Math.Min(BatchFrames, frameCount - batchStart);
            var tensor = new DenseTensor<float>(new[] { count, FrameSize });
            for (int i = 0; i < count; i++)
            {
                int start = (batchStart + i) * HopSize;
                double mean = 0;
                for (int j = 0; j < FrameSize; j++)
                {
                    mean += padded[start + j];
                }

                mean /= FrameSize;
                double variance = 0;
                for (int j = 0; j < FrameSize; j++)
                {
                    double value = padded[start + j] - mean;
                    variance += value * value;
                }

                double std = Math.Sqrt(variance / FrameSize);
                if (std < 1e-6)
                {
                    std = 1;
                }

                for (int j = 0; j < FrameSize; j++)
                {
                    tensor[i, j] = (float)((padded[start + j] - mean) / std);
                }
            }

            using var results = session.Run(
                new[] { NamedOnnxValue.CreateFromTensor(inputName, tensor) });
            var output = results.First().AsTensor<float>();
            var dimensions = output.Dimensions;
            if (dimensions.Length != 2 || dimensions[1] < Bins)
            {
                throw new InvalidDataException(
                    "The CREPE model gave an unexpected output shape. Use the 1024-sample CREPE full ONNX model.");
            }

            for (int i = 0; i < count; i++)
            {
                double best = 0;
                int bestBin = 0;
                for (int bin = 0; bin < Bins; bin++)
                {
                    double value = output[i, bin];
                    if (value > best)
                    {
                        best = value;
                        bestBin = bin;
                    }
                }

                double weighted = 0;
                double weight = 0;
                int low = Math.Max(0, bestBin - 4);
                int high = Math.Min(Bins - 1, bestBin + 4);
                for (int bin = low; bin <= high; bin++)
                {
                    double value = Math.Max(0, output[i, bin]);
                    weighted += bin * value;
                    weight += value;
                }

                double binPosition = weight > 0 ? weighted / weight : bestBin;
                double crepeCents = FirstBinCents + binPosition * CentsPerBin;
                // CREPE bins start at 10 Hz, not at MIDI note 0. Convert the
                // frequency to MIDI cents so 440 Hz is 6900 cents.
                double frequency = 10 * Math.Pow(2, crepeCents / 1200.0);
                double cents = PitchCurveData.FrequencyToCents(frequency);
                double time = (batchStart + i) * HopSize / 16_000.0;
                frames.Add(new PitchFrame(time, cents, Math.Clamp(best, 0, 1)));
            }

            progress?.Report((batchStart + count) / (double)frameCount);
        }

        return new PitchCurveData(frames);
    }
}
