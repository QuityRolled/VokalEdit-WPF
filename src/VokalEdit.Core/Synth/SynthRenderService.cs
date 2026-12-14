using System.Text;
using VokalEdit.Core.Model;

namespace VokalEdit.Core.Synth;

/// <summary>Result of a playback render: audio plus a short description.</summary>
public sealed record PlaybackRender(RenderedAudio Audio, string Engine, string? Warning);

/// <summary>
/// One place that decides between the native engine and the pulse synth.
/// A voice bank is used only when the user set one up; otherwise, or when the
/// native library fails, the pulse synth keeps the app usable.
/// </summary>
public sealed class SynthRenderService
{
    private readonly ISynthesisEngine _native;
    private readonly PulseSynth _pulse = new();

    public SynthRenderService(ISynthesisEngine? native = null)
    {
        _native = native ?? new NativeSynthEngine();
    }

    public ISynthesisEngine Native => _native;

    /// <summary>Writes a WAV with the native engine when a bank is set up.</summary>
    public SynthesisResult RenderToFile(Song song, SynthSettings settings, string outputPath)
    {
        string? bank = settings.ActiveVoiceBank();
        if (bank is null)
        {
            return SynthesisResult.Failure(
                "No voice bank is set up. Add a bank on the Ses bankları page first.",
                _native.Name);
        }

        var options = new SynthRenderOptions
        {
            VoiceBankPath = bank,
            ModelsRoot = ResolveModelsRoot(settings, bank),
            PhonemeDataFolder = settings.PhonemeDataFolder,
            SampleRate = PulseSynth.DefaultSampleRate,
            Threads = settings.Threads,
            OutputPath = outputPath
        };

        return _native.Render(song, options);
    }

    /// <summary>
    /// Returns the folder that really holds the shared models. An empty or
    /// wrong setting (for example the bank folder) is corrected here, so the
    /// engine never looks for models under the bank.
    /// </summary>
    public static string? ResolveModelsRoot(SynthSettings settings, string? bank)
    {
        if (SharedModelLocator.LooksLikeModelsRoot(settings.ModelsRoot))
        {
            return settings.ModelsRoot;
        }

        string? found = SharedModelLocator.FromBankFolder(bank) ??
                        SharedModelLocator.Find(settings.ModelsRoot) ??
                        SharedModelLocator.FromSynthVFolder(settings.PhonemeDataFolder);

        return found ?? settings.ModelsRoot;
    }

    /// <summary>Renders for playback, with the pulse synth as the fallback.</summary>
    public PlaybackRender RenderForPlayback(Song song, SynthSettings settings)
    {
        string? bank = settings.ActiveVoiceBank();

        if (bank is not null && _native.IsAvailable)
        {
            string temp = Path.Combine(
                Path.GetTempPath(),
                "vokaledit-playback-" + Guid.NewGuid().ToString("N") + ".wav");

            try
            {
                var options = new SynthRenderOptions
                {
                    VoiceBankPath = bank,
                    ModelsRoot = ResolveModelsRoot(settings, bank),
                    PhonemeDataFolder = settings.PhonemeDataFolder,
                    SampleRate = PulseSynth.DefaultSampleRate,
                    Threads = settings.Threads,
                    OutputPath = temp
                };

                var result = _native.Render(song, options);
                if (result.Ok && File.Exists(temp))
                {
                    var audio = ReadWav(temp);
                    string warning = result.Warnings.Count > 0
                        ? string.Join(" ", result.Warnings)
                        : string.Empty;
                    return new PlaybackRender(
                        audio,
                        "vokaledit_synth",
                        string.IsNullOrWhiteSpace(warning) ? null : warning);
                }

                string fallbackWarning = result.Error ?? "The voice engine could not render this project.";
                return new PlaybackRender(
                    _pulse.Render(song),
                    "pulse tone",
                    fallbackWarning + " Playing the pulse tone instead.");
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException)
            {
                return new PlaybackRender(
                    _pulse.Render(song),
                    "pulse tone",
                    "The voice render could not be read: " + ex.Message + " Playing the pulse tone instead.");
            }
            finally
            {
                try
                {
                    if (File.Exists(temp))
                    {
                        File.Delete(temp);
                    }
                }
                catch (IOException)
                {
                    // A leftover temp file is harmless.
                }
            }
        }

        string reason = bank is null
            ? "No voice bank is set up. Playing the pulse tone."
            : _native.UnavailableReason ?? "The synthesis library is not available. Playing the pulse tone.";
        return new PlaybackRender(_pulse.Render(song), "pulse tone", reason);
    }

    /// <summary>Reads a 16-bit PCM WAV written by the native library.</summary>
    public static RenderedAudio ReadWav(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        if (bytes.Length < 44 || Encoding.ASCII.GetString(bytes, 0, 4) != "RIFF" ||
            Encoding.ASCII.GetString(bytes, 8, 4) != "WAVE")
        {
            throw new InvalidDataException("The file is not a RIFF/WAVE file.");
        }

        int sampleRate = 0;
        int channels = 0;
        int bitsPerSample = 0;
        int dataOffset = -1;
        int dataLength = 0;

        int offset = 12;
        while (offset + 8 <= bytes.Length)
        {
            string id = Encoding.ASCII.GetString(bytes, offset, 4);
            int size = BitConverter.ToInt32(bytes, offset + 4);
            int body = offset + 8;

            if (size < 0 || body + size > bytes.Length)
            {
                break;
            }

            if (id == "fmt " && size >= 16)
            {
                channels = BitConverter.ToUInt16(bytes, body + 2);
                sampleRate = BitConverter.ToInt32(bytes, body + 4);
                bitsPerSample = BitConverter.ToUInt16(bytes, body + 14);
            }
            else if (id == "data")
            {
                dataOffset = body;
                dataLength = size;
                break;
            }

            offset = body + size + (size % 2);
        }

        if (dataOffset < 0 || sampleRate <= 0 || channels <= 0)
        {
            throw new InvalidDataException("The WAV file has no usable fmt or data chunk.");
        }

        int bytesPerSample = Math.Max(1, bitsPerSample / 8);
        int frames = dataLength / (bytesPerSample * channels);
        var samples = new float[frames];

        for (int frame = 0; frame < frames; frame++)
        {
            float sum = 0;
            for (int channel = 0; channel < channels; channel++)
            {
                int index = dataOffset + ((frame * channels) + channel) * bytesPerSample;
                sum += bitsPerSample switch
                {
                    16 => BitConverter.ToInt16(bytes, index) / 32768f,
                    8 => (bytes[index] - 128) / 128f,
                    _ => 0f
                };
            }

            samples[frame] = sum / channels;
        }

        return new RenderedAudio(samples, sampleRate);
    }
}
