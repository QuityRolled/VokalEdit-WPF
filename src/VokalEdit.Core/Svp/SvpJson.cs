using System.Globalization;
using System.Text.Json.Nodes;

namespace VokalEdit.Core.Svp;

internal static class SvpJson
{
    public static JsonObject? Object(JsonObject? parent, string key) => parent?[key] as JsonObject;

    public static JsonArray? Array(JsonObject? parent, string key) => parent?[key] as JsonArray;

    public static string? String(JsonObject? parent, string key)
    {
        var node = parent?[key];
        if (node is null)
        {
            return null;
        }

        if (node is JsonValue value && value.TryGetValue<string>(out var text))
        {
            return text;
        }

        return node.ToString();
    }

    public static double? Number(JsonObject? parent, string key)
    {
        var node = parent?[key];
        if (node is not JsonValue value)
        {
            return null;
        }

        if (value.TryGetValue<double>(out var number))
        {
            return number;
        }

        if (value.TryGetValue<long>(out var integer))
        {
            return integer;
        }

        if (value.TryGetValue<string>(out var text) &&
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        return null;
    }

    public static long? Long(JsonObject? parent, string key)
    {
        var number = Number(parent, key);
        return number is null ? null : (long)Math.Round(number.Value);
    }

    public static int? Int(JsonObject? parent, string key)
    {
        var number = Number(parent, key);
        return number is null ? null : (int)Math.Round(number.Value);
    }

    public static bool? Bool(JsonObject? parent, string key)
    {
        var node = parent?[key];
        if (node is JsonValue value)
        {
            if (value.TryGetValue<bool>(out var flag))
            {
                return flag;
            }

            if (value.TryGetValue<string>(out var text) && bool.TryParse(text, out var parsed))
            {
                return parsed;
            }
        }

        return null;
    }

    public static IEnumerable<JsonObject> Objects(JsonArray? array)
    {
        if (array is null)
        {
            yield break;
        }

        foreach (var node in array)
        {
            if (node is JsonObject obj)
            {
                yield return obj;
            }
        }
    }
}
