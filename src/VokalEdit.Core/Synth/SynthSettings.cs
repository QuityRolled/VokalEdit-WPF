using System.Text.Json;
using System.Text.Json.Serialization;

namespace VokalEdit.Core.Synth;

/// <summary>Which device the synth should use. GPU is not ready yet.</summary>
public enum SynthDevice
{
    Cpu,
    Gpu
}

/// <summary>The Ses bankları page settings, saved next to the user's application data.</summary>
public sealed class SynthSettings
{
    public string ModelsRoot { get; set; } = string.Empty;
    public string PhonemeDataFolder { get; set; } = string.Empty;
    public List<string> VoiceBanks { get; set; } = new();
    public string SelectedBank { get; set; } = string.Empty;
    public int Threads { get; set; } = Math.Max(1, Environment.ProcessorCount / 2);
    public SynthDevice Device { get; set; } = SynthDevice.Cpu;

    public void Validate()
    {
        Threads = Math.Clamp(Threads, 1, 64);
        if (Device != SynthDevice.Cpu)
        {
            Device = SynthDevice.Cpu;
        }

        VoiceBanks = VoiceBanks
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (!string.IsNullOrWhiteSpace(SelectedBank) &&
            !VoiceBanks.Contains(SelectedBank, StringComparer.OrdinalIgnoreCase))
        {
            SelectedBank = string.Empty;
        }
    }

    /// <summary>The bank the user picked, or the first bank in the list.</summary>
    public string? ActiveVoiceBank()
    {
        if (!string.IsNullOrWhiteSpace(SelectedBank) && Directory.Exists(SelectedBank))
        {
            return SelectedBank;
        }

        return VoiceBanks.FirstOrDefault(Directory.Exists);
    }

    public SynthSettings Clone() => new()
    {
        ModelsRoot = ModelsRoot,
        PhonemeDataFolder = PhonemeDataFolder,
        VoiceBanks = new List<string>(VoiceBanks),
        SelectedBank = SelectedBank,
        Threads = Threads,
        Device = Device
    };
}

public sealed class SynthSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _path;

    public SynthSettingsStore(string? path = null)
    {
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "VokalEdit",
            "synth-settings.json");
    }

    public string FilePath => _path;

    public SynthSettings Load()
    {
        if (!File.Exists(_path))
        {
            return new SynthSettings();
        }

        try
        {
            var settings = JsonSerializer.Deserialize<SynthSettings>(File.ReadAllText(_path), JsonOptions)
                ?? new SynthSettings();
            settings.Validate();
            return settings;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new SynthSettings();
        }
    }

    public void Save(SynthSettings settings)
    {
        settings.Validate();
        string? directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(_path, JsonSerializer.Serialize(settings, JsonOptions));
    }
}
