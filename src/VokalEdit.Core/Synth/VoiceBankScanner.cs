using System.Text.Json;

namespace VokalEdit.Core.Synth;

public enum VoiceBankKind
{
    Unknown,
    /// <summary>A folder with a JSON info.&lt;version&gt;.nofs profile (SV1, SV2 or Flat).</summary>
    ProfileJson,
    /// <summary>A .nofs container archive (magic 80 F5 00 00 0A 00 00 00).</summary>
    NofsContainer
}

public sealed record BankModelStatus(string Role, string Hash, string? Path)
{
    public bool Found => Path is not null;
}

/// <summary>Read-only description of one voice bank folder.</summary>
public sealed class VoiceBankStatus
{
    public required string Path { get; init; }
    public string Name { get; init; } = "Unnamed voice";
    public string Vendor { get; init; } = string.Empty;
    public string Language { get; init; } = string.Empty;
    public IReadOnlyList<string> SupportLanguages { get; init; } = Array.Empty<string>();
    public string Version { get; init; } = string.Empty;
    public VoiceBankKind Kind { get; init; }
    public bool Ready { get; init; }
    public string StatusText { get; init; } = string.Empty;
    public IReadOnlyList<BankModelStatus> Models { get; init; } = Array.Empty<BankModelStatus>();
    public string? Error { get; init; }

    public string DisplayName =>
        string.IsNullOrWhiteSpace(Vendor) ? Name : $"{Name} · {Vendor}";
}

/// <summary>
/// Reads a bank profile and resolves the four model hashes against the shared
/// models root. This mirrors the checks the native library does at render time
/// so the Settings page can show a status before a render.
/// </summary>
public static class VoiceBankScanner
{
    public const string AcousticFallbackModel = "base_model_opus.dnni";

    public static readonly string[] ModelRoles = { "acoustic", "duration", "f0", "vocoder" };

    private static readonly byte[] NofsMagic = { 0x80, 0xF5, 0x00, 0x00, 0x0A, 0x00, 0x00, 0x00 };

    public static VoiceBankStatus Inspect(string bankPath, string? modelsRoot)
    {
        try
        {
            if (File.Exists(bankPath))
            {
                return InspectFile(bankPath, modelsRoot);
            }

            if (!Directory.Exists(bankPath))
            {
                return new VoiceBankStatus
                {
                    Path = bankPath,
                    StatusText = "folder not found",
                    Error = "The voice bank folder does not exist."
                };
            }

            var profile = FindProfile(bankPath);
            if (profile is null)
            {
                return new VoiceBankStatus
                {
                    Path = bankPath,
                    Name = System.IO.Path.GetFileName(bankPath.TrimEnd(
                        System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar)),
                    StatusText = "no info.<version>.nofs profile in this folder",
                    Error = "No voice profile was found."
                };
            }

            return InspectFile(profile, modelsRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new VoiceBankStatus
            {
                Path = bankPath,
                StatusText = "could not read the bank: " + ex.Message,
                Error = ex.Message
            };
        }
    }

    private static string? FindProfile(string folder)
    {
        var preferred = Directory
            .EnumerateFiles(folder, "info.*.nofs", SearchOption.TopDirectoryOnly)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        if (preferred is not null)
        {
            return preferred;
        }

        foreach (string name in new[] { "profile.json", "voice.json" })
        {
            string candidate = System.IO.Path.Combine(folder, name);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return Directory
            .EnumerateFiles(folder, "*.nofs", SearchOption.TopDirectoryOnly)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    private static VoiceBankStatus InspectFile(string file, string? modelsRoot)
    {
        byte[] bytes = File.ReadAllBytes(file);
        string folderName = System.IO.Path.GetFileName(
            System.IO.Path.GetDirectoryName(file.TrimEnd(
                System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar)) ?? file);

        if (bytes.Length >= 8 && bytes.AsSpan(0, 8).SequenceEqual(NofsMagic))
        {
            return new VoiceBankStatus
            {
                Path = file,
                Name = string.IsNullOrWhiteSpace(folderName) ? System.IO.Path.GetFileName(file) : folderName,
                Kind = VoiceBankKind.NofsContainer,
                StatusText = "NOFS container · model check runs when you render",
                Ready = true
            };
        }

        using var document = JsonDocument.Parse(bytes);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("The voice profile is not a JSON object.");
        }

        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string role in ModelRoles)
        {
            string? hash = ReadHash(root, role);
            if (!string.IsNullOrWhiteSpace(hash))
            {
                hashes[role] = hash;
            }
        }

        var models = new List<BankModelStatus>();
        foreach (string role in ModelRoles)
        {
            hashes.TryGetValue(role, out string? hash);
            models.Add(new BankModelStatus(role, hash ?? string.Empty, ResolveModel(modelsRoot, role, hash)));
        }

        var missing = models
            .Where(model => !model.Found)
            .Select(model => string.IsNullOrEmpty(model.Hash)
                ? model.Role
                : $"{model.Role} ({model.Hash})")
            .ToList();

        string status = missing.Count == 0
            ? "Ready"
            : "missing model: " + string.Join(", ", missing);

        if (missing.Count > 0 && string.IsNullOrWhiteSpace(modelsRoot))
        {
            status += " · pick the shared models root";
        }

        return new VoiceBankStatus
        {
            Path = file,
            Name = ReadText(root, "name") ?? (string.IsNullOrWhiteSpace(folderName) ? "Unnamed voice" : folderName),
            Vendor = ReadText(root, "vendor") ?? string.Empty,
            Language = ReadText(root, "language") ?? string.Empty,
            SupportLanguages = ReadLanguages(root),
            Version = ReadText(root, "version") ?? VersionFromFileName(file),
            Kind = VoiceBankKind.ProfileJson,
            Ready = missing.Count == 0,
            StatusText = status,
            Models = models
        };
    }

    /// <summary>
    /// Describes a phoneme data folder the user picked. `clf-data` is SV1,
    /// `clf-data2` is SV2; both normally sit under the SynthV resources folder.
    /// </summary>
    public static string DescribePhonemeData(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            return "No phoneme data folder selected. Voice banks can still load without it.";
        }

        if (!Directory.Exists(folder))
        {
            return "The phoneme data folder does not exist.";
        }

        var found = new List<string>();
        foreach (string baseFolder in new[] { folder, System.IO.Path.Combine(folder, "resources") })
        {
            if (Directory.Exists(System.IO.Path.Combine(baseFolder, "clf-data")))
            {
                found.Add("clf-data (SV1)");
            }

            if (Directory.Exists(System.IO.Path.Combine(baseFolder, "clf-data2")))
            {
                found.Add("clf-data2 (SV2)");
            }
        }

        return found.Count > 0
            ? "Found: " + string.Join(" and ", found.Distinct())
            : "No clf-data or clf-data2 folder found here. Pick the SynthV resources folder.";
    }

    private static string? ResolveModel(string? modelsRoot, string role, string? hash)
    {
        if (string.IsNullOrWhiteSpace(modelsRoot) || string.IsNullOrWhiteSpace(hash))
        {
            return null;
        }

        string folder = System.IO.Path.Combine(modelsRoot, role);
        string candidate = System.IO.Path.Combine(folder, hash + ".dnni");
        if (File.Exists(candidate))
        {
            return candidate;
        }

        if (role == "acoustic")
        {
            string fallback = System.IO.Path.Combine(folder, AcousticFallbackModel);
            if (File.Exists(fallback))
            {
                return fallback;
            }
        }

        return null;
    }

    private static string? ReadHash(JsonElement root, string role)
    {
        if (TryReadHash(root, role, out string? direct))
        {
            return direct;
        }

        foreach (string groupName in new[] { "models", "engines", "stageModels", "modelFiles" })
        {
            if (root.TryGetProperty(groupName, out var group) &&
                group.ValueKind == JsonValueKind.Object &&
                TryReadHash(group, role, out string? nested))
            {
                return nested;
            }
        }

        return null;
    }

    private static bool TryReadHash(JsonElement element, string role, out string? hash)
    {
        hash = null;
        if (!element.TryGetProperty(role, out var value) &&
            !element.TryGetProperty(role + "Hash", out value))
        {
            return false;
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            hash = value.GetString();
        }
        else if (value.ValueKind == JsonValueKind.Object &&
                 value.TryGetProperty("hash", out var inner) &&
                 inner.ValueKind == JsonValueKind.String)
        {
            hash = inner.GetString();
        }

        return !string.IsNullOrWhiteSpace(hash);
    }

    private static string? ReadText(JsonElement root, string name)
    {
        if (root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
        {
            string? text = value.GetString()?.Trim();
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }

        return null;
    }

    private static IReadOnlyList<string> ReadLanguages(JsonElement root)
    {
        foreach (string name in new[] { "support_languages", "supportLanguages", "languages" })
        {
            if (!root.TryGetProperty(name, out var value))
            {
                continue;
            }

            if (value.ValueKind == JsonValueKind.Array)
            {
                return value.EnumerateArray()
                    .Where(item => item.ValueKind == JsonValueKind.String)
                    .Select(item => item.GetString()?.Trim())
                    .Where(text => !string.IsNullOrWhiteSpace(text))
                    .Select(text => text!)
                    .ToArray();
            }

            if (value.ValueKind == JsonValueKind.String)
            {
                return (value.GetString() ?? string.Empty)
                    .Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            }
        }

        return Array.Empty<string>();
    }

    private static string VersionFromFileName(string file)
    {
        string name = System.IO.Path.GetFileName(file);
        if (!name.StartsWith("info.", StringComparison.OrdinalIgnoreCase) ||
            !name.EndsWith(".nofs", StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        return name["info.".Length..^(".nofs".Length - 1)];
    }
}
