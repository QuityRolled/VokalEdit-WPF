using System.Text;

namespace VokalEdit.Core.Svp;

public enum SvpStorage
{
    PlainText,
    ZipArchive,
    GzipText
}

/// <summary>
/// The raw bytes of a .svp file. Real files are plain JSON text, sometimes with
/// UTF-16 encoding or several NUL separated JSON chunks (auto-save history).
/// Some builds wrap the same JSON in a ZIP container. This class detects the
/// real format and keeps every byte that the editor does not touch.
/// </summary>
public sealed class SvpFile
{
    private readonly List<ZipEntryPayload> _zipEntries = new();
    private int _jsonEntryIndex = -1;
    private byte[] _originalBytes = Array.Empty<byte>();

    private SvpFile()
    {
    }

    public SvpStorage Storage { get; private set; } = SvpStorage.PlainText;

    public string Text { get; private set; } = string.Empty;

    public Encoding Encoding { get; private set; } = new UTF8Encoding(false);

    public bool HasBom { get; private set; }

    public sealed record ZipEntryPayload(string Name, byte[] Data);

    public IReadOnlyList<ZipEntryPayload> ZipEntries => _zipEntries;

    public static SvpFile Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("File path is empty.", nameof(path));
        }

        return FromBytes(File.ReadAllBytes(path));
    }

    public static SvpFile FromText(string text)
    {
        var file = new SvpFile
        {
            Storage = SvpStorage.PlainText,
            Text = text,
            Encoding = new UTF8Encoding(false),
            HasBom = false
        };
        file._originalBytes = file.Encoding.GetBytes(text);
        return file;
    }

    public static SvpFile FromBytes(byte[] bytes)
    {
        var file = new SvpFile { _originalBytes = bytes };

        if (IsZip(bytes))
        {
            file.ReadZip(bytes);
            return file;
        }

        if (IsGzip(bytes))
        {
            using var input = new MemoryStream(bytes);
            using var gzip = new System.IO.Compression.GZipStream(input, System.IO.Compression.CompressionMode.Decompress);
            using var output = new MemoryStream();
            gzip.CopyTo(output);
            file.Storage = SvpStorage.GzipText;
            file.DecodeText(output.ToArray());
            return file;
        }

        file.DecodeText(bytes);
        return file;
    }

    public byte[] ToBytes(string newText)
    {
        switch (Storage)
        {
            case SvpStorage.ZipArchive:
            {
                using var output = new MemoryStream();
                using (var archive = new System.IO.Compression.ZipArchive(output, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
                {
                    for (int i = 0; i < _zipEntries.Count; i++)
                    {
                        var entry = archive.CreateEntry(_zipEntries[i].Name, System.IO.Compression.CompressionLevel.Optimal);
                        using var stream = entry.Open();
                        if (i == _jsonEntryIndex)
                        {
                            var data = EncodeText(newText);
                            stream.Write(data, 0, data.Length);
                        }
                        else
                        {
                            stream.Write(_zipEntries[i].Data, 0, _zipEntries[i].Data.Length);
                        }
                    }
                }

                return output.ToArray();
            }
            case SvpStorage.GzipText:
            {
                using var output = new MemoryStream();
                using (var gzip = new System.IO.Compression.GZipStream(output, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
                {
                    var data = EncodeText(newText);
                    gzip.Write(data, 0, data.Length);
                }

                return output.ToArray();
            }
            default:
                return EncodeText(newText);
        }
    }

    /// <summary>Creates a copy with a new text body, but the same wrapper format.</summary>
    public SvpFile WithText(string text)
    {
        var clone = new SvpFile
        {
            Storage = Storage,
            Text = text,
            Encoding = Encoding,
            HasBom = HasBom,
            _originalBytes = _originalBytes,
            _jsonEntryIndex = _jsonEntryIndex
        };
        clone._zipEntries.AddRange(_zipEntries);
        return clone;
    }

    private void ReadZip(byte[] bytes)
    {
        using var input = new MemoryStream(bytes, writable: false);
        using var archive = new System.IO.Compression.ZipArchive(input, System.IO.Compression.ZipArchiveMode.Read);

        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
            {
                continue; // directory
            }

            using var entryStream = entry.Open();
            using var entryOutput = new MemoryStream();
            entryStream.CopyTo(entryOutput);
            _zipEntries.Add(new ZipEntryPayload(entry.FullName, entryOutput.ToArray()));
        }

        _jsonEntryIndex = FindJsonEntry(_zipEntries);
        if (_jsonEntryIndex < 0)
        {
            throw new InvalidDataException("The .svp archive does not contain a JSON project.");
        }

        Storage = SvpStorage.ZipArchive;
        DecodeText(_zipEntries[_jsonEntryIndex].Data);
    }

    private static int FindJsonEntry(List<ZipEntryPayload> entries)
    {
        for (int i = 0; i < entries.Count; i++)
        {
            if (entries[i].Name.EndsWith("project.json", StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        for (int i = 0; i < entries.Count; i++)
        {
            if (entries[i].Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        for (int i = 0; i < entries.Count; i++)
        {
            var data = entries[i].Data;
            int offset = data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF ? 3 : 0;
            if (data.Length > offset && (data[offset] == (byte)'{' || data[offset] == (byte)'\0'))
            {
                return i;
            }
        }

        return -1;
    }

    private void DecodeText(byte[] bytes)
    {
        HasBom = false;
        int offset = 0;

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            Encoding = new UTF8Encoding(true);
            HasBom = true;
            offset = 3;
        }
        else if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            Encoding = new UnicodeEncoding(false, true);
            HasBom = true;
            offset = 2;
        }
        else if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            Encoding = new UnicodeEncoding(true, true);
            HasBom = true;
            offset = 2;
        }
        else if (bytes.Length >= 2 && bytes[0] == (byte)'{' && bytes[1] == 0)
        {
            Encoding = new UnicodeEncoding(false, false);
        }
        else if (bytes.Length >= 2 && bytes[0] == 0 && bytes[1] == (byte)'{')
        {
            Encoding = new UnicodeEncoding(true, false);
        }
        else
        {
            Encoding = new UTF8Encoding(false);
        }

        Text = Encoding.GetString(bytes, offset, bytes.Length - offset);
    }

    private byte[] EncodeText(string text)
    {
        if (HasBom)
        {
            var preamble = Encoding.GetPreamble();
            var body = Encoding.GetBytes(text);
            var result = new byte[preamble.Length + body.Length];
            preamble.CopyTo(result, 0);
            body.CopyTo(result, preamble.Length);
            return result;
        }

        return Encoding.GetBytes(text);
    }

    internal static bool IsZip(byte[] bytes) =>
        bytes.Length >= 4 && bytes[0] == 0x50 && bytes[1] == 0x4B && (bytes[2] == 3 || bytes[2] == 5) && (bytes[3] == 4 || bytes[3] == 6);

    internal static bool IsGzip(byte[] bytes) => bytes.Length >= 2 && bytes[0] == 0x1F && bytes[1] == 0x8B;
}
