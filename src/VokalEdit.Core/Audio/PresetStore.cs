using System.Text.Json;
using System.Text.Json.Serialization;

namespace VokalEdit.Core.Audio;

/// <summary>Stores user presets as JSON next to the user's application data.</summary>
public sealed class PresetStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _path;

    public PresetStore(string? path = null)
    {
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "VokalEdit",
            "audio-presets.json");
    }

    public string FilePath => _path;

    public IReadOnlyList<AudioPreset> LoadCustom()
    {
        if (!File.Exists(_path))
        {
            return Array.Empty<AudioPreset>();
        }

        try
        {
            var values = JsonSerializer.Deserialize<Dictionary<string, AudioToNotesOptions>>(
                File.ReadAllText(_path), JsonOptions);
            if (values is null)
            {
                return Array.Empty<AudioPreset>();
            }

            return values
                .Where(pair => !string.IsNullOrWhiteSpace(pair.Key) && pair.Value is not null)
                .Select(pair =>
                {
                    pair.Value.Validate();
                    return new AudioPreset(pair.Key, pair.Value);
                })
                .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return Array.Empty<AudioPreset>();
        }
    }

    public void SaveCustom(string name, AudioToNotesOptions options)
    {
        string trimmed = name.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            throw new ArgumentException("Give the preset a name.", nameof(name));
        }

        if (AudioPresetCatalog.Names.Contains(trimmed, StringComparer.CurrentCultureIgnoreCase))
        {
            throw new ArgumentException("That name belongs to a built-in preset. Choose another name.", nameof(name));
        }

        options.Validate();
        var values = LoadCustom().ToDictionary(p => p.Name, p => p.Options);
        values[trimmed] = options.Clone();

        string? directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(_path, JsonSerializer.Serialize(values, JsonOptions));
    }
}
