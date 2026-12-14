using System.IO;

namespace VokalEdit.Core.Synth;

/// <summary>
/// Finds the one folder that holds the shared engine models:
/// <c>acoustic</c>, <c>duration</c>, <c>f0</c> and <c>vocoder</c> subfolders,
/// each with <c>&lt;hash&gt;.dnni</c> files. Nothing is copied; the paths are
/// only read.
/// </summary>
public static class SharedModelLocator
{
    /// <summary>True when the folder has at least one role folder with a model file.</summary>
    public static bool LooksLikeModelsRoot(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return false;
        }

        foreach (string role in VoiceBankScanner.ModelRoles)
        {
            string folder = Path.Combine(path, role);
            if (!Directory.Exists(folder))
            {
                continue;
            }

            if (Directory.EnumerateFiles(folder, "*.dnni", SearchOption.TopDirectoryOnly).Any())
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Takes any folder the user picked and returns the models root when one is
    /// close by: the folder itself, its <c>models</c> subfolder, or a
    /// <c>models</c> folder above it (for a voice bank under
    /// <c>databases</c>).
    /// </summary>
    public static string? Find(string? picked)
    {
        if (string.IsNullOrWhiteSpace(picked))
        {
            return null;
        }

        var candidates = new List<string>();
        string? current = picked;
        for (int depth = 0; depth < 6 && !string.IsNullOrWhiteSpace(current); depth++)
        {
            candidates.Add(current);
            candidates.Add(Path.Combine(current, "models"));
            candidates.Add(Path.Combine(current, "resources", "models"));

            string? parent = Path.GetDirectoryName(current);
            if (string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            current = parent;
        }

        foreach (string candidate in candidates)
        {
            if (LooksLikeModelsRoot(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>
    /// Finds the models root from a bank folder. A bank normally sits at
    /// <c>&lt;SynthV install&gt;\databases\&lt;voice&gt;</c>, and the models at
    /// <c>&lt;SynthV install&gt;\models</c>.
    /// </summary>
    public static string? FromBankFolder(string? bankFolder)
    {
        if (string.IsNullOrWhiteSpace(bankFolder))
        {
            return null;
        }

        string folder = File.Exists(bankFolder)
            ? Path.GetDirectoryName(bankFolder) ?? bankFolder
            : bankFolder;

        if (LooksLikeModelsRoot(folder))
        {
            // The user pointed at the models folder itself.
            return folder;
        }

        string? current = folder;
        for (int depth = 0; depth < 6 && !string.IsNullOrWhiteSpace(current); depth++)
        {
            string? above = Path.GetDirectoryName(current);
            if (string.IsNullOrWhiteSpace(above) ||
                string.Equals(above, current, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            string models = Path.Combine(above, "models");
            if (LooksLikeModelsRoot(models))
            {
                return models;
            }

            current = above;
        }

        return Find(folder);
    }

    /// <summary>Finds the models root when the user picked a SynthV install folder.</summary>
    public static string? FromSynthVFolder(string? synthvFolder)
    {
        if (string.IsNullOrWhiteSpace(synthvFolder))
        {
            return null;
        }

        foreach (string candidate in new[]
        {
            synthvFolder,
            Path.Combine(synthvFolder, "models"),
            Path.Combine(synthvFolder, "resources", "models")
        })
        {
            if (LooksLikeModelsRoot(candidate))
            {
                return candidate;
            }
        }

        return Find(synthvFolder);
    }

    /// <summary>A short line for the settings window.</summary>
    public static string Describe(string? modelsRoot)
    {
        if (string.IsNullOrWhiteSpace(modelsRoot))
        {
            return "No shared models folder is set. A voice render needs one.";
        }

        if (!Directory.Exists(modelsRoot))
        {
            return "The shared models folder does not exist.";
        }

        var parts = new List<string>();
        foreach (string role in VoiceBankScanner.ModelRoles)
        {
            string folder = Path.Combine(modelsRoot, role);
            int count = Directory.Exists(folder)
                ? Directory.EnumerateFiles(folder, "*.dnni", SearchOption.TopDirectoryOnly).Count()
                : 0;
            parts.Add($"{role} {count}");
        }

        return $"Active root: {modelsRoot} · {string.Join(" · ", parts)}";
    }
}
