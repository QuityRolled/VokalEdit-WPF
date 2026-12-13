using System.Text;

namespace VokalEdit.Core.Midi;

internal sealed class IniSection
{
    public IniSection(string name)
    {
        Name = name;
    }

    public string Name { get; }
    public List<string> Lines { get; } = new();

    public string? Get(string key)
    {
        foreach (var line in Lines)
        {
            int equals = line.IndexOf('=');
            if (equals > 0 && string.Equals(line[..equals].Trim(), key, StringComparison.OrdinalIgnoreCase))
            {
                return line[(equals + 1)..];
            }
        }

        return null;
    }

    public bool TryGetInteger(string key, out long value) =>
        long.TryParse(Get(key)?.Trim(), System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out value);

    public void Set(string key, string value)
    {
        for (int i = 0; i < Lines.Count; i++)
        {
            int equals = Lines[i].IndexOf('=');
            if (equals > 0 && string.Equals(Lines[i][..equals].Trim(), key, StringComparison.OrdinalIgnoreCase))
            {
                Lines[i] = key + "=" + value;
                return;
            }
        }

        Lines.Add(key + "=" + value);
    }

    public List<(string Key, string Value)> Entries()
    {
        var result = new List<(string, string)>();
        foreach (var line in Lines)
        {
            int equals = line.IndexOf('=');
            if (equals > 0)
            {
                result.Add((line[..equals].Trim(), line[(equals + 1)..]));
            }
        }

        return result;
    }
}

internal sealed class IniDocument
{
    public List<IniSection> Sections { get; } = new();

    public IniSection? Find(string name) =>
        Sections.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

    public IniSection GetOrAdd(string name)
    {
        var section = Find(name);
        if (section is not null)
        {
            return section;
        }

        section = new IniSection(name);
        Sections.Add(section);
        return section;
    }

    public static IniDocument Parse(string text)
    {
        var document = new IniDocument();
        IniSection? current = null;
        foreach (var raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            string line = raw.TrimEnd();
            if (line.Length == 0)
            {
                continue;
            }

            if (line.Length >= 2 && line[0] == '[' && line[^1] == ']')
            {
                current = new IniSection(line[1..^1].Trim());
                document.Sections.Add(current);
                continue;
            }

            current?.Lines.Add(line);
        }

        return document;
    }

    public string Serialize()
    {
        var builder = new StringBuilder();
        foreach (var section in Sections)
        {
            builder.Append('[').Append(section.Name).Append(']').Append('\n');
            foreach (var line in section.Lines)
            {
                builder.Append(line).Append('\n');
            }
        }

        return builder.ToString();
    }
}

internal sealed class VsqTrackData
{
    public required MidiTrack Track { get; init; }
    public required IniDocument Ini { get; init; }
    public required List<MidiEvent> TextEvents { get; set; }
}

internal static class VsqFormat
{
    public const int MaxTextEventBytes = 127;

    public static bool HasVsqChunk(MidiFile file) =>
        file.Chunks.OfType<MidiRawChunk>().Any(c =>
            c.Id.StartsWith("VSQ", StringComparison.OrdinalIgnoreCase));

    public static List<VsqTrackData> Read(MidiFile file)
    {
        var result = new List<VsqTrackData>();
        foreach (var track in file.Tracks)
        {
            var textEvents = track.Events
                .Where(e => e.IsMeta && e.MetaType == 0x01)
                .OrderBy(e => e.OriginalOrder)
                .ToList();

            if (textEvents.Count == 0)
            {
                continue;
            }

            var bytes = new List<byte>();
            var usedEvents = new List<MidiEvent>();
            foreach (var textEvent in textEvents)
            {
                if (!TryStripPrefix(textEvent.Data, out int start))
                {
                    continue;
                }

                usedEvents.Add(textEvent);
                bytes.AddRange(textEvent.Data[start..]);
            }

            if (usedEvents.Count == 0)
            {
                continue;
            }

            string iniText = Encoding.GetEncoding(932).GetString(bytes.ToArray());
            if (!iniText.Contains("[EventList]", StringComparison.OrdinalIgnoreCase) &&
                !iniText.Contains("[Common]", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            result.Add(new VsqTrackData
            {
                Track = track,
                Ini = IniDocument.Parse(iniText),
                TextEvents = usedEvents
            });
        }

        return result;
    }

    /// <summary>Replaces the track's DM text events with new 127-byte chunks of the INI text.</summary>
    public static void WriteTextEvents(VsqTrackData data)
    {
        var events = data.Track.Events;
        foreach (var old in data.TextEvents)
        {
            events.Remove(old);
        }

        byte[] iniBytes = Encoding.GetEncoding(932).GetBytes(data.Ini.Serialize());
        var written = new List<MidiEvent>();
        int offset = 0;
        int index = 0;
        while (offset < iniBytes.Length || index == 0)
        {
            string prefix = $"DM:{index:0000}:";
            byte[] prefixBytes = Encoding.ASCII.GetBytes(prefix);
            int count = Math.Min(MaxTextEventBytes - prefixBytes.Length, iniBytes.Length - offset);
            if (count < 0)
            {
                count = 0;
            }

            var payload = new byte[prefixBytes.Length + count];
            prefixBytes.CopyTo(payload, 0);
            Array.Copy(iniBytes, offset, payload, prefixBytes.Length, count);
            var textEvent = new MidiEvent
            {
                Tick = 0,
                OriginalOrder = -1000 + index,
                Status = 0xFF,
                MetaType = 0x01,
                Data = payload
            };
            events.Add(textEvent);
            written.Add(textEvent);

            offset += count;
            index++;
            if (count == 0)
            {
                break;
            }
        }

        data.TextEvents = written;
        data.Track.Modified = true;
    }

    public static bool TryStripPrefix(byte[] data, out int start)
    {
        start = 0;
        if (data.Length < 7 || data[0] != 'D' || data[1] != 'M' || data[2] != ':')
        {
            return false;
        }

        int position = 3;
        bool digits = false;
        while (position < data.Length && data[position] >= '0' && data[position] <= '9')
        {
            digits = true;
            position++;
        }

        if (!digits || position >= data.Length || data[position] != ':')
        {
            return false;
        }

        start = position + 1;
        return true;
    }

    public static string? ReadLyric(IniDocument ini, string handle)
    {
        var section = ini.Find(handle);
        string? line = section?.Get("L0");
        return line is null ? null : FirstQuoted(line);
    }

    public static void WriteLyric(IniDocument ini, string handle, string lyric)
    {
        var section = ini.GetOrAdd(handle);
        string? line = section.Get("L0");
        if (line is null)
        {
            section.Set("L0", $"\"{Escape(lyric)}\",\"\",0.000000,64,0,0");
            return;
        }

        section.Set("L0", ReplaceFirstQuoted(line, lyric));
    }

    public static string? FirstQuoted(string text)
    {
        int start = text.IndexOf('"');
        if (start < 0)
        {
            return null;
        }

        var builder = new StringBuilder();
        for (int i = start + 1; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\\' && i + 1 < text.Length)
            {
                builder.Append(text[++i]);
                continue;
            }

            if (c == '"')
            {
                return builder.ToString();
            }

            builder.Append(c);
        }

        return builder.ToString();
    }

    private static string ReplaceFirstQuoted(string text, string value)
    {
        int start = text.IndexOf('"');
        if (start < 0)
        {
            return text;
        }

        int end = start + 1;
        while (end < text.Length)
        {
            if (text[end] == '\\')
            {
                end += 2;
                continue;
            }

            if (text[end] == '"')
            {
                break;
            }

            end++;
        }

        if (end >= text.Length)
        {
            return text;
        }

        return text[..(start + 1)] + Escape(value) + text[end..];
    }

    private static string Escape(string value) => value.Replace("\\", "\\\\").Replace("\"", "\\\"");
}
