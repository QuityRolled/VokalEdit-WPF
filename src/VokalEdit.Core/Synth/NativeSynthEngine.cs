using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using VokalEdit.Core.Model;

namespace VokalEdit.Core.Synth;

/// <summary>
/// Calls the in-repo Rust library (src/vokaledit-synth) through its small JSON
/// C ABI. The DLL sits next to VokalEdit.exe; when it is missing the app keeps
/// working with the pulse synth.
/// </summary>
public sealed class NativeSynthEngine : ISynthesisEngine
{
    public const string LibraryName = "vokaledit_synth";

    private static readonly Lazy<string?> Probe = new(ProbeLibrary, LazyThreadSafetyMode.ExecutionAndPublication);

    public string Name => "vokaledit_synth";

    public bool IsAvailable => Probe.Value is null;

    public string? UnavailableReason => Probe.Value;

    public static string? LibraryVersion
    {
        get
        {
            try
            {
                IntPtr pointer = NativeVersion();
                return pointer == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(pointer);
            }
            catch (Exception ex) when (IsLoadFailure(ex))
            {
                return null;
            }
        }
    }

    public SynthesisResult Render(Song song, SynthRenderOptions options)
    {
        ArgumentNullException.ThrowIfNull(song);
        ArgumentNullException.ThrowIfNull(options);

        if (!IsAvailable)
        {
            return SynthesisResult.Failure(UnavailableReason ?? "The synthesis library is not available.", Name);
        }

        string request = BuildRequest(song, options);
        IntPtr responsePointer = IntPtr.Zero;
        try
        {
            responsePointer = NativeRender(request);
            if (responsePointer == IntPtr.Zero)
            {
                return SynthesisResult.Failure("The synthesis library returned no response.", Name);
            }

            string response = Marshal.PtrToStringUTF8(responsePointer) ?? string.Empty;
            return ParseResponse(response);
        }
        catch (Exception ex) when (IsLoadFailure(ex))
        {
            return SynthesisResult.Failure("Could not call the synthesis library: " + ex.Message, Name);
        }
        finally
        {
            if (responsePointer != IntPtr.Zero)
            {
                try
                {
                    NativeFree(responsePointer);
                }
                catch (Exception ex) when (IsLoadFailure(ex))
                {
                    // Nothing more to do; the process is about to move on.
                }
            }
        }
    }

    /// <summary>Builds the request JSON the C ABI documents.</summary>
    public static string BuildRequest(Song song, SynthRenderOptions options)
    {
        var tempo = new JsonArray();
        foreach (var point in song.Tempo.Points)
        {
            tempo.Add(new JsonObject
            {
                ["position"] = point.PositionBlicks,
                ["bpm"] = point.Bpm
            });
        }

        var meter = new JsonArray();
        foreach (var signature in song.TimeSignatures)
        {
            meter.Add(new JsonObject
            {
                ["bar"] = signature.MeasureIndex,
                ["numerator"] = signature.Numerator,
                ["denominator"] = signature.Denominator
            });
        }

        var tracks = new JsonArray();
        foreach (var track in song.Tracks)
        {
            var notes = new JsonArray();
            foreach (var note in track.Notes.OrderBy(note => note.Start))
            {
                // The project model has no per-note bend list yet, so the list is
                // empty; the library already accepts the field.
                notes.Add(new JsonObject
                {
                    ["start"] = (double)note.Start,
                    ["duration"] = (double)Math.Max(1, note.Duration),
                    ["pitch"] = note.Pitch,
                    ["lyric"] = note.Lyric,
                    ["pitch_bends"] = new JsonArray()
                });
            }

            tracks.Add(new JsonObject
            {
                ["name"] = track.Name,
                ["notes"] = notes
            });
        }

        var score = new JsonObject
        {
            // Blicks are passed as integer ticks: one quarter note is 705600000 blicks.
            ["resolution"] = TempoMap.BlicksPerQuarter,
            ["tempo"] = tempo,
            ["meter"] = meter,
            ["tracks"] = tracks
        };

        var request = new JsonObject
        {
            ["voice_bank_path"] = NullIfEmpty(options.VoiceBankPath),
            ["models_root"] = NullIfEmpty(options.ModelsRoot),
            ["phoneme_data"] = NullIfEmpty(options.PhonemeDataFolder),
            ["sample_rate"] = options.SampleRate,
            ["threads"] = options.Threads,
            ["output_path"] = options.OutputPath,
            ["score"] = score
        };

        return request.ToJsonString();
    }

    private static JsonNode? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : JsonValue.Create(value);

    private static SynthesisResult ParseResponse(string response)
    {
        try
        {
            using var document = JsonDocument.Parse(response);
            var root = document.RootElement;
            bool ok = root.TryGetProperty("ok", out var okValue) &&
                      okValue.ValueKind == JsonValueKind.True;

            var warnings = new List<string>();
            if (root.TryGetProperty("warnings", out var warningList) &&
                warningList.ValueKind == JsonValueKind.Array)
            {
                warnings.AddRange(warningList.EnumerateArray()
                    .Where(item => item.ValueKind == JsonValueKind.String)
                    .Select(item => item.GetString())
                    .Where(text => !string.IsNullOrWhiteSpace(text))
                    .Select(text => text!));
            }

            if (!ok)
            {
                string error = root.TryGetProperty("error", out var errorValue) &&
                               errorValue.ValueKind == JsonValueKind.String
                    ? errorValue.GetString() ?? "Unknown synthesis error."
                    : "Unknown synthesis error.";
                return new SynthesisResult
                {
                    Ok = false,
                    Error = error,
                    Engine = ReadString(root, "engine"),
                    Warnings = warnings
                };
            }

            return new SynthesisResult
            {
                Ok = true,
                OutputPath = ReadString(root, "output"),
                SampleCount = ReadInt(root, "sample_count"),
                SampleRate = ReadInt(root, "sample_rate"),
                DurationSeconds = ReadDouble(root, "duration_seconds"),
                RenderTimeMs = ReadLong(root, "render_time_ms"),
                Engine = ReadString(root, "engine"),
                Warnings = warnings
            };
        }
        catch (JsonException ex)
        {
            return SynthesisResult.Failure(
                "The synthesis library returned text that is not JSON: " + ex.Message,
                "vokaledit_synth");
        }
    }

    private static string ReadString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static int ReadInt(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.TryGetInt32(out int number) ? number : 0;

    private static long ReadLong(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.TryGetInt64(out long number) ? number : 0;

    private static double ReadDouble(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.TryGetDouble(out double number) ? number : 0;

    private static string? ProbeLibrary()
    {
        try
        {
            IntPtr pointer = NativeVersion();
            if (pointer == IntPtr.Zero)
            {
                return "The synthesis library answered with no version text.";
            }

            string? version = Marshal.PtrToStringUTF8(pointer);
            return string.IsNullOrWhiteSpace(version)
                ? "The synthesis library answered with no version text."
                : null;
        }
        catch (Exception ex) when (IsLoadFailure(ex))
        {
            return "The native synthesis library (vokaledit_synth.dll) could not be loaded: " + ex.Message;
        }
    }

    private static bool IsLoadFailure(Exception ex) =>
        ex is DllNotFoundException
            or EntryPointNotFoundException
            or BadImageFormatException
            or MarshalDirectiveException;

    [DllImport(LibraryName, EntryPoint = "vokaledit_synth_version", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr NativeVersion();

    [DllImport(LibraryName, EntryPoint = "vokaledit_synth_render", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr NativeRender([MarshalAs(UnmanagedType.LPUTF8Str)] string requestJson);

    [DllImport(LibraryName, EntryPoint = "vokaledit_synth_free_string", CallingConvention = CallingConvention.Cdecl)]
    private static extern void NativeFree(IntPtr text);
}
