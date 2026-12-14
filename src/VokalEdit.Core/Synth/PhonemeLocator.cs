using System.IO;

namespace VokalEdit.Core.Synth;

/// <summary>
/// Finds the phoneme data folder. Accepts the <c>resources</c> folder, its
/// parent (the SynthV install), a folder with <c>clf-data</c> / <c>clf-data2</c>
/// below it, or the phoneme folder itself.
/// </summary>
public static class PhonemeLocator
{
    private static readonly string[] Leaves = { "clf-data2", "clf-data" };

    /// <summary>Returns the folder that holds the phoneme files, or null.</summary>
    public static string? Locate(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            return null;
        }

        string trimmed = folder.TrimEnd(
            Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string name = Path.GetFileName(trimmed);

        // The user pointed at the phoneme folder itself.
        if (name.Equals("clf-data", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("clf-data2", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }

        foreach (string baseFolder in new[] { trimmed, Path.Combine(trimmed, "resources") })
        {
            foreach (string leaf in Leaves)
            {
                string candidate = Path.Combine(baseFolder, leaf);
                if (Directory.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        // The user picked a folder just above the data folders.
        if (Directory.Exists(Path.Combine(trimmed, "databases")) ||
            Directory.Exists(Path.Combine(trimmed, "resources")))
        {
            foreach (string leaf in Leaves)
            {
                string candidate = Path.Combine(trimmed, "resources", leaf);
                if (Directory.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    /// <summary>Describes the picked folder and returns the data folder it resolves to.</summary>
    public static string Describe(string? folder, out string? dataFolder)
    {
        dataFolder = Locate(folder);
        if (string.IsNullOrWhiteSpace(folder))
        {
            return "No phoneme data folder selected. Voice banks can still load without it.";
        }

        if (!Directory.Exists(folder))
        {
            return "The phoneme data folder does not exist.";
        }

        return dataFolder is null
            ? "No clf-data or clf-data2 folder found here. Pick the SynthV resources folder, or the phoneme folder itself."
            : "Found phoneme data: " + dataFolder;
    }

    public static string Describe(string? folder) => Describe(folder, out _);
}
