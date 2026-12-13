using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace VokalEdit.Core.Projects;

/// <summary>
/// The raw bytes of a VOCALOID project. Handles both the .vsqx ZIP container
/// (XML entry, usually named Project) and plain XML .vsq/.vsqx files.
/// Unknown ZIP entries and XML declarations are kept.
/// </summary>
internal sealed class VocaloidXmlFile
{
    private readonly List<Entry> _entries = new();
    private int _xmlEntryIndex = -1;
    private string _declaration = string.Empty;
    private string _trailingWhitespace = string.Empty;
    private bool _hasBom;

    private VocaloidXmlFile()
    {
    }

    public bool IsZip { get; private set; }

    public Encoding Encoding { get; private set; } = new UTF8Encoding(false);

    public XDocument Document { get; private set; } = new();

    public IReadOnlyList<(string Name, byte[] Data)> Entries => _entries.Select(e => (e.Name, e.Data)).ToList();

    public static VocaloidXmlFile Load(string path)
    {
        return FromBytes(File.ReadAllBytes(path));
    }

    public static VocaloidXmlFile FromBytes(byte[] bytes)
    {
        var file = new VocaloidXmlFile();

        if (LooksLikeZip(bytes))
        {
            file.IsZip = true;
            file.ReadZip(bytes);

            if (file._xmlEntryIndex < 0)
            {
                throw new InvalidDataException(
                    "The archive does not contain a VOCALOID project (vsq3 or vsq4 XML).");
            }
        }
        else
        {
            file.LoadXml(bytes);
        }

        return file;
    }

    public byte[] BuildBytes()
    {
        string text = Serialize();
        byte[] body = Encode(text);

        if (!IsZip)
        {
            return body;
        }

        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            for (int i = 0; i < _entries.Count; i++)
            {
                var entry = archive.CreateEntry(_entries[i].Name, CompressionLevel.Optimal);
                using var stream = entry.Open();
                if (i == _xmlEntryIndex)
                {
                    stream.Write(body, 0, body.Length);
                }
                else
                {
                    var data = _entries[i].Data;
                    stream.Write(data, 0, data.Length);
                }
            }
        }

        return output.ToArray();
    }

    public void Save(string path)
    {
        File.WriteAllBytes(path, BuildBytes());
    }

    private void ReadZip(byte[] bytes)
    {
        using var input = new MemoryStream(bytes, writable: false);
        using var archive = new ZipArchive(input, ZipArchiveMode.Read);

        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
            {
                continue;
            }

            using var stream = entry.Open();
            using var output = new MemoryStream();
            stream.CopyTo(output);
            _entries.Add(new Entry(entry.FullName, output.ToArray()));
        }

        int fallback = -1;
        for (int i = 0; i < _entries.Count; i++)
        {
            var root = TryReadRootName(_entries[i].Data);
            if (root is "vsq3" or "vsq4" or "vsq")
            {
                _xmlEntryIndex = i;
                LoadXml(_entries[i].Data);
                return;
            }

            if (fallback < 0 &&
                (_entries[i].Name.Equals("Project", StringComparison.OrdinalIgnoreCase) ||
                 _entries[i].Name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)))
            {
                fallback = i;
            }
        }

        if (fallback >= 0)
        {
            throw new InvalidDataException("The archive XML is not a VOCALOID vsq3/vsq4 project.");
        }
    }

    private void LoadXml(byte[] bytes)
    {
        Encoding = ProjectFileIO.ResolveEncoding(bytes, out _hasBom);
        int bomLength = _hasBom ? Encoding.GetPreamble().Length : 0;
        string text = Encoding.GetString(bytes, bomLength, bytes.Length - bomLength);

        try
        {
            Document = XDocument.Parse(text, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException ex)
        {
            throw new InvalidDataException("The VOCALOID project XML is not valid: " + ex.Message, ex);
        }

        if (Document.Root is null)
        {
            throw new InvalidDataException("The VOCALOID project XML has no root element.");
        }

        var rootName = Document.Root.Name.LocalName.ToLowerInvariant();
        if (rootName is not ("vsq3" or "vsq4" or "vsq"))
        {
            throw new InvalidDataException(
                $"Unexpected XML root '{Document.Root.Name.LocalName}'. Expected vsq3, vsq4 or vsq.");
        }

        var match = Regex.Match(text, @"^\s*(<\?xml[^>]*\?>)", RegexOptions.IgnoreCase);
        _declaration = match.Success ? match.Groups[1].Value : string.Empty;

        int last = text.Length;
        while (last > 0 && char.IsWhiteSpace(text[last - 1]))
        {
            last--;
        }

        _trailingWhitespace = text.Substring(last);
    }

    private string Serialize()
    {
        string body = Document.ToString(SaveOptions.DisableFormatting);
        if (body.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase))
        {
            int end = body.IndexOf("?>", StringComparison.Ordinal);
            body = end >= 0 ? body.Substring(end + 2) : body;
        }

        return _declaration + body + _trailingWhitespace;
    }

    private byte[] Encode(string text)
    {
        var preamble = Encoding.GetPreamble();
        var body = Encoding.GetBytes(text);
        if (!_hasBom || preamble.Length == 0)
        {
            return body;
        }

        var bytes = new byte[preamble.Length + body.Length];
        preamble.CopyTo(bytes, 0);
        body.CopyTo(bytes, preamble.Length);
        return bytes;
    }

    private static string? TryReadRootName(byte[] bytes)
    {
        try
        {
            using var input = new MemoryStream(bytes, writable: false);
            using var reader = XmlReader.Create(input, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreWhitespace = true,
                IgnoreComments = true
            });
            reader.MoveToContent();
            return reader.LocalName.ToLowerInvariant();
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static bool LooksLikeZip(byte[] bytes) =>
        bytes.Length >= 4 && bytes[0] == 0x50 && bytes[1] == 0x4B && (bytes[2] == 3 || bytes[2] == 5) && (bytes[3] == 4 || bytes[3] == 6);

    private sealed record Entry(string Name, byte[] Data);
}
