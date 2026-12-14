using VokalEdit.Core.Model;

namespace VokalEdit.Core.Synth;

/// <summary>Everything one render needs, taken from the Ses bankları settings.</summary>
public sealed record SynthRenderOptions
{
    public string? VoiceBankPath { get; init; }
    public string? ModelsRoot { get; init; }
    public string? PhonemeDataFolder { get; init; }
    public int SampleRate { get; init; } = PulseSynth.DefaultSampleRate;
    public int Threads { get; init; } = 4;

    /// <summary>WAV file the engine writes.</summary>
    public required string OutputPath { get; init; }
}

/// <summary>The JSON result a native engine returns, read into C#.</summary>
public sealed class SynthesisResult
{
    public bool Ok { get; init; }
    public string? Error { get; init; }
    public string OutputPath { get; init; } = string.Empty;
    public int SampleCount { get; init; }
    public int SampleRate { get; init; }
    public double DurationSeconds { get; init; }
    public long RenderTimeMs { get; init; }
    public string Engine { get; init; } = string.Empty;
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();

    public static SynthesisResult Failure(string message, string engine = "") =>
        new() { Ok = false, Error = message, Engine = engine };
}

/// <summary>
/// A synthesis backend. The pulse synth is the fallback; the native
/// vokaledit_synth library is used when a voice bank is set up.
/// </summary>
public interface ISynthesisEngine
{
    /// <summary>Short name shown in the UI and in hints.</summary>
    string Name { get; }

    /// <summary>False when the native library is missing, with a reason below.</summary>
    bool IsAvailable { get; }

    /// <summary>Why the engine cannot be used, or null.</summary>
    string? UnavailableReason { get; }

    /// <summary>Renders the song and writes a WAV at <see cref="SynthRenderOptions.OutputPath"/>.</summary>
    SynthesisResult Render(Song song, SynthRenderOptions options);
}
