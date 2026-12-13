using System.Text;

namespace VokalEdit.Core.Projects;

/// <summary>
/// JUCE ValueTree binary stream. Each node is: UTF-8 name + NUL, compressed
/// property count, name/value pairs, compressed child count, then child nodes.
/// Property values are length-prefixed variants. This follows JUCE's
/// ValueTree::writeToStream and LibreSVIP's value_tree.py reader.
/// </summary>
internal static class JuceValueTree
{
    private const int MaxDepth = 128;
    private const int MaxNodes = 1_000_000;

    public static JuceNode Read(byte[] bytes) =>
        Read(bytes, out _);

    public static JuceNode Read(byte[] bytes, out byte[] trailing)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        int nodes = 0;
        var root = ReadNode(stream, 0, ref nodes);
        trailing = bytes.AsSpan((int)stream.Position).ToArray();
        return root;
    }

    public static byte[] Write(JuceNode root)
    {
        using var stream = new MemoryStream();
        WriteNode(stream, root);
        return stream.ToArray();
    }

    private static JuceNode ReadNode(Stream stream, int depth, ref int nodes)
    {
        if (depth > MaxDepth)
        {
            throw new InvalidDataException("The JUCE ValueTree is nested too deeply.");
        }

        if (++nodes > MaxNodes)
        {
            throw new InvalidDataException("The JUCE ValueTree has too many nodes.");
        }

        var node = new JuceNode(ReadString(stream));
        int properties = ReadCompressedInt(stream);
        if (properties < 0 || properties > MaxNodes)
        {
            throw new InvalidDataException("The JUCE ValueTree property count is invalid.");
        }

        for (int i = 0; i < properties; i++)
        {
            node.Properties.Add(new JuceProperty(ReadString(stream), ReadVariant(stream)));
        }

        int children = ReadCompressedInt(stream);
        if (children < 0 || children > MaxNodes)
        {
            throw new InvalidDataException("The JUCE ValueTree child count is invalid.");
        }

        for (int i = 0; i < children; i++)
        {
            node.Children.Add(ReadNode(stream, depth + 1, ref nodes));
        }

        return node;
    }

    private static void WriteNode(Stream stream, JuceNode node)
    {
        WriteString(stream, node.Name);
        WriteCompressedInt(stream, node.Properties.Count);
        foreach (var property in node.Properties)
        {
            WriteString(stream, property.Name);
            WriteVariant(stream, property.Value);
        }

        WriteCompressedInt(stream, node.Children.Count);
        foreach (var child in node.Children)
        {
            WriteNode(stream, child);
        }
    }

    private static JuceValue? ReadVariant(Stream stream)
    {
        int length = ReadCompressedInt(stream);
        if (length == 0)
        {
            return null;
        }

        if (length < 0 || length > 256 * 1024 * 1024)
        {
            throw new InvalidDataException("The JUCE ValueTree value length is invalid.");
        }

        byte[] payload = ReadExactly(stream, length);
        byte type = payload[0];
        if (type == 1 && payload.Length < 5 || type == 4 && payload.Length < 9 ||
            type == 5 && payload.Length < 2 || type == 6 && payload.Length < 9)
        {
            throw new InvalidDataException("The JUCE ValueTree value is truncated.");
        }

        return type switch
        {
            1 => new JuceIntValue(BitConverter.ToInt32(payload, 1)),
            2 => new JuceBoolValue(true),
            3 => new JuceBoolValue(false),
            4 => new JuceDoubleValue(BitConverter.ToDouble(payload, 1)),
            5 => new JuceStringValue(Encoding.UTF8.GetString(payload, 1, payload.Length - 1).TrimEnd('\0')),
            6 => new JuceLongValue(BitConverter.ToInt64(payload, 1)),
            7 => ReadArray(payload),
            8 => new JuceBinaryValue(payload.AsSpan(1).ToArray()),
            9 => new JuceUndefinedValue(),
            _ => throw new InvalidDataException("The JUCE ValueTree value type is not supported.")
        };
    }

    private static JuceArrayValue ReadArray(byte[] payload)
    {
        using var stream = new MemoryStream(payload, 1, payload.Length - 1, writable: false);
        int count = ReadCompressedInt(stream);
        if (count < 0 || count > 1_000_000)
        {
            throw new InvalidDataException("The JUCE ValueTree array count is invalid.");
        }

        var array = new JuceArrayValue();
        for (int i = 0; i < count; i++)
        {
            array.Items.Add(ReadVariant(stream));
        }

        if (stream.Position != stream.Length)
        {
            throw new InvalidDataException("The JUCE ValueTree array has trailing bytes.");
        }

        return array;
    }

    private static void WriteVariant(Stream stream, JuceValue? value)
    {
        if (value is null)
        {
            WriteCompressedInt(stream, 0);
            return;
        }

        using var payload = new MemoryStream();
        switch (value)
        {
            case JuceIntValue integer:
                payload.WriteByte(1);
                payload.Write(BitConverter.GetBytes(integer.Value));
                break;
            case JuceBoolValue boolean:
                payload.WriteByte(boolean.Value ? (byte)2 : (byte)3);
                break;
            case JuceDoubleValue real:
                payload.WriteByte(4);
                payload.Write(BitConverter.GetBytes(real.Value));
                break;
            case JuceStringValue text:
                payload.WriteByte(5);
                payload.Write(Encoding.UTF8.GetBytes(text.Value));
                payload.WriteByte(0);
                break;
            case JuceLongValue integer:
                payload.WriteByte(6);
                payload.Write(BitConverter.GetBytes(integer.Value));
                break;
            case JuceArrayValue array:
                payload.WriteByte(7);
                WriteCompressedInt(payload, array.Items.Count);
                foreach (var item in array.Items)
                {
                    WriteVariant(payload, item);
                }

                break;
            case JuceBinaryValue binary:
                payload.WriteByte(8);
                payload.Write(binary.Data);
                break;
            case JuceUndefinedValue:
                payload.WriteByte(9);
                break;
            default:
                throw new InvalidDataException("The JUCE ValueTree value type is not supported.");
        }

        WriteCompressedInt(stream, (int)payload.Length);
        payload.Position = 0;
        payload.CopyTo(stream);
    }

    private static string ReadString(Stream stream)
    {
        using var buffer = new MemoryStream();
        while (true)
        {
            int value = stream.ReadByte();
            if (value < 0)
            {
                throw new InvalidDataException("The JUCE ValueTree string has no terminator.");
            }

            if (value == 0)
            {
                return Encoding.UTF8.GetString(buffer.ToArray());
            }

            buffer.WriteByte((byte)value);
            if (buffer.Length > 16 * 1024 * 1024)
            {
                throw new InvalidDataException("The JUCE ValueTree string is too long.");
            }
        }
    }

    private static void WriteString(Stream stream, string text)
    {
        stream.Write(Encoding.UTF8.GetBytes(text));
        stream.WriteByte(0);
    }

    private static int ReadCompressedInt(Stream stream)
    {
        int width = stream.ReadByte();
        if (width < 0)
        {
            throw new InvalidDataException("The JUCE ValueTree compressed integer is truncated.");
        }

        if (width > 4)
        {
            throw new InvalidDataException("The JUCE ValueTree compressed integer is too wide.");
        }

        byte[] bytes = ReadExactly(stream, width);
        uint value = 0;
        for (int i = 0; i < bytes.Length; i++)
        {
            value |= (uint)bytes[i] << (8 * i);
        }

        if (value > int.MaxValue)
        {
            throw new InvalidDataException("The JUCE ValueTree compressed integer is too large.");
        }

        return (int)value;
    }

    private static void WriteCompressedInt(Stream stream, int value)
    {
        if (value < 0)
        {
            throw new InvalidDataException("The JUCE ValueTree cannot store a negative count.");
        }

        if (value == 0)
        {
            stream.WriteByte(0);
            return;
        }

        int width = (int)Math.Ceiling(Math.Log2(value + 1) / 8);
        stream.WriteByte((byte)width);
        for (int i = 0; i < width; i++)
        {
            stream.WriteByte((byte)(value >> (8 * i)));
        }
    }

    private static byte[] ReadExactly(Stream stream, int length)
    {
        var bytes = new byte[length];
        int read = 0;
        while (read < length)
        {
            int count = stream.Read(bytes, read, length - read);
            if (count == 0)
            {
                throw new InvalidDataException("The JUCE ValueTree is truncated.");
            }

            read += count;
        }

        return bytes;
    }
}

internal sealed class JuceNode
{
    public JuceNode(string name)
    {
        Name = name;
    }

    public string Name { get; set; }
    public List<JuceProperty> Properties { get; } = new();
    public List<JuceNode> Children { get; } = new();

    public JuceProperty? Property(string name) =>
        Properties.FirstOrDefault(p => p.Name == name);

    public JuceValue? Value(string name) => Property(name)?.Value;

    public int? Int(string name) => Value(name) switch
    {
        JuceIntValue value => value.Value,
        JuceLongValue value when value.Value is >= int.MinValue and <= int.MaxValue => (int)value.Value,
        JuceDoubleValue value => (int)Math.Round(value.Value),
        _ => null
    };

    public double? Double(string name) => Value(name) switch
    {
        JuceDoubleValue value => value.Value,
        JuceIntValue value => value.Value,
        JuceLongValue value => value.Value,
        _ => null
    };

    public string? Text(string name) => Value(name) switch
    {
        JuceStringValue value => value.Value,
        _ => null
    };

    public JuceNode? Child(string name) =>
        Children.FirstOrDefault(c => c.Name == name);

    public IEnumerable<JuceNode> ChildrenNamed(string name) =>
        Children.Where(c => c.Name == name);

    public void Set(string name, JuceValue value)
    {
        var property = Property(name);
        if (property is null)
        {
            Properties.Add(new JuceProperty(name, value));
        }
        else
        {
            property.Value = value;
        }
    }
}

internal sealed class JuceProperty
{
    public JuceProperty(string name, JuceValue? value)
    {
        Name = name;
        Value = value;
    }

    public string Name { get; }
    public JuceValue? Value { get; set; }
}

internal abstract class JuceValue;

internal sealed class JuceIntValue(int value) : JuceValue
{
    public int Value { get; } = value;
}

internal sealed class JuceLongValue(long value) : JuceValue
{
    public long Value { get; } = value;
}

internal sealed class JuceDoubleValue(double value) : JuceValue
{
    public double Value { get; } = value;
}

internal sealed class JuceBoolValue(bool value) : JuceValue
{
    public bool Value { get; } = value;
}

internal sealed class JuceStringValue(string value) : JuceValue
{
    public string Value { get; } = value;
}

internal sealed class JuceBinaryValue(byte[] data) : JuceValue
{
    public byte[] Data { get; set; } = data;
}

internal sealed class JuceUndefinedValue : JuceValue;

internal sealed class JuceArrayValue : JuceValue
{
    public List<JuceValue?> Items { get; } = new();
}
