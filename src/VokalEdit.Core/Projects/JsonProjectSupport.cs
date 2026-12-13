using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using VokalEdit.Core.Svp;

namespace VokalEdit.Core.Projects;

internal sealed class JsonProjectEntry
{
    public required string Name { get; init; }
    public required byte[] Data { get; init; }
    public JsonObject? Project { get; set; }
    public bool HasBom => Data.Length >= 3 && Data[0] == 0xEF && Data[1] == 0xBB && Data[2] == 0xBF;
}

internal static class JsonProjectSupport
{
    public static bool IsZip(byte[] data) => SvpFile.IsZip(data);

    public static List<JsonProjectEntry> ReadZip(byte[] data)
    {
        var entries = new List<JsonProjectEntry>();
        using var input = new MemoryStream(data, writable: false);
        using var archive = new ZipArchive(input, ZipArchiveMode.Read);
        foreach (var item in archive.Entries)
        {
            if (string.IsNullOrEmpty(item.Name))
            {
                continue;
            }

            using var stream = item.Open();
            using var output = new MemoryStream();
            stream.CopyTo(output);
            entries.Add(new JsonProjectEntry { Name = item.FullName, Data = output.ToArray() });
        }

        return entries;
    }

    public static byte[] WriteZip(IEnumerable<JsonProjectEntry> entries)
    {
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in entries)
            {
                var zipEntry = archive.CreateEntry(entry.Name, CompressionLevel.Optimal);
                using var stream = zipEntry.Open();
                if (entry.Project is not null)
                {
                    stream.Write(Serialize(entry.Project, entry.HasBom));
                }
                else
                {
                    stream.Write(entry.Data);
                }
            }
        }

        return output.ToArray();
    }

    public static byte[] Serialize(JsonNode node, bool bom = false)
    {
        string text = node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
        return TextEncodings.Encode(text, new UTF8Encoding(false), bom);
    }

    public static JsonObject? TryParse(byte[] data)
    {
        int offset = data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF ? 3 : 0;
        if (offset >= data.Length)
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(data.AsSpan(offset)) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string? Text(JsonObject? node, params string[] keys)
    {
        if (node is null)
        {
            return null;
        }

        foreach (string key in keys)
        {
            if (node[key] is JsonValue value && value.TryGetValue(out string? text) &&
                !string.IsNullOrWhiteSpace(text))
            {
                return text;
            }
        }

        return null;
    }

    public static long? Long(JsonObject? node, params string[] keys)
    {
        if (node is null)
        {
            return null;
        }

        foreach (string key in keys)
        {
            if (node[key] is not JsonValue value)
            {
                continue;
            }

            if (value.TryGetValue(out long number))
            {
                return number;
            }

            if (value.TryGetValue(out int integer))
            {
                return integer;
            }

            if (value.TryGetValue(out double real))
            {
                return (long)Math.Round(real);
            }
        }

        return null;
    }

    public static double? Double(JsonObject? node, params string[] keys)
    {
        if (node is null)
        {
            return null;
        }

        foreach (string key in keys)
        {
            if (node[key] is not JsonValue value)
            {
                continue;
            }

            if (value.TryGetValue(out double number))
            {
                return number;
            }

            if (value.TryGetValue(out long integer))
            {
                return integer;
            }

            if (value.TryGetValue(out int i))
            {
                return i;
            }
        }

        return null;
    }

    public static bool? Bool(JsonObject? node, params string[] keys)
    {
        if (node is null)
        {
            return null;
        }

        foreach (string key in keys)
        {
            if (node[key] is JsonValue value)
            {
                if (value.TryGetValue(out bool flag))
                {
                    return flag;
                }

                if (value.TryGetValue(out string? text))
                {
                    return text.Equals("true", StringComparison.OrdinalIgnoreCase);
                }
            }
        }

        return null;
    }

    public static JsonArray? Array(JsonObject? node, params string[] keys)
    {
        if (node is null)
        {
            return null;
        }

        foreach (string key in keys)
        {
            if (node[key] is JsonArray array)
            {
                return array;
            }
        }

        return null;
    }

    public static JsonObject? Object(JsonObject? node, params string[] keys)
    {
        if (node is null)
        {
            return null;
        }

        foreach (string key in keys)
        {
            if (node[key] is JsonObject child)
            {
                return child;
            }
        }

        return null;
    }

    public static IEnumerable<JsonObject> Objects(JsonArray? array) =>
        array?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>();

    public static int Resolution(JsonObject root, int fallback)
    {
        return (int)(Long(root, "resolution", "Resolution", "ppq", "PPQ", "ticksPerQuarter",
            "TicksPerQuarter") ?? fallback);
    }
}
