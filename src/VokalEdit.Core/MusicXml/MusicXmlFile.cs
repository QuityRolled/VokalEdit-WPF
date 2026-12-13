using System.IO.Compression;
using System.Xml.Linq;

namespace VokalEdit.Core.MusicXml;

internal sealed class MusicXmlZipEntry
{
    public required string Name { get; init; }
    public required byte[] Data { get; set; }
}

/// <summary>Holds a plain or compressed (.mxl) MusicXML document.</summary>
internal sealed class MusicXmlFile
{
    private MusicXmlFile()
    {
    }

    public required XDocument Document { get; init; }
    public bool Compressed { get; init; }
    public string RootPath { get; init; } = string.Empty;
    public List<MusicXmlZipEntry> Entries { get; init; } = new();

    public static bool IsZip(byte[] bytes) =>
        bytes.Length >= 4 && bytes[0] == (byte)'P' && bytes[1] == (byte)'K' &&
        (bytes[2] == 3 || bytes[2] == 5 || bytes[2] == 7);

    public static bool LooksLikeMusicXml(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var reader = System.Xml.XmlReader.Create(stream, new System.Xml.XmlReaderSettings
            {
                DtdProcessing = System.Xml.DtdProcessing.Ignore,
                XmlResolver = null,
                IgnoreWhitespace = true,
                IgnoreComments = true
            });
            reader.MoveToContent();
            return IsMusicXmlRoot(reader.LocalName);
        }
        catch (System.Xml.XmlException)
        {
            return false;
        }
    }

    public static bool IsMusicXmlRoot(string localName) =>
        localName is "score-partwise" or "score-timewise";

    public static MusicXmlFile Load(byte[] bytes)
    {
        if (IsZip(bytes))
        {
            return LoadCompressed(bytes);
        }

        var document = ParseXml(bytes);
        return new MusicXmlFile { Document = document, Compressed = false };
    }

    public byte[] Save()
    {
        byte[] xml = Serialize(Document);
        if (!Compressed)
        {
            return xml;
        }

        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in Entries)
            {
                var zipEntry = archive.CreateEntry(entry.Name, CompressionLevel.Optimal);
                using var stream = zipEntry.Open();
                if (string.Equals(entry.Name, RootPath, StringComparison.OrdinalIgnoreCase))
                {
                    stream.Write(xml);
                }
                else
                {
                    stream.Write(entry.Data);
                }
            }
        }

        return output.ToArray();
    }

    private static MusicXmlFile LoadCompressed(byte[] bytes)
    {
        var entries = new List<MusicXmlZipEntry>();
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
            entries.Add(new MusicXmlZipEntry { Name = entry.FullName, Data = output.ToArray() });
        }

        string? rootPath = null;
        var container = entries.FirstOrDefault(e =>
            e.Name.Equals("META-INF/container.xml", StringComparison.OrdinalIgnoreCase));
        if (container is not null)
        {
            try
            {
                var containerDocument = ParseXml(container.Data);
                rootPath = containerDocument.Descendants()
                    .FirstOrDefault(e => e.Name.LocalName == "rootfile")
                    ?.Attribute("full-path")?.Value;
            }
            catch (InvalidDataException)
            {
                // Fall back to an XML entry below.
            }
        }

        if (rootPath is null || !entries.Any(e => string.Equals(e.Name, rootPath, StringComparison.OrdinalIgnoreCase)))
        {
            rootPath = entries.FirstOrDefault(e =>
                e.Name.EndsWith(".musicxml", StringComparison.OrdinalIgnoreCase) ||
                e.Name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))?.Name;
        }

        if (rootPath is null)
        {
            throw new InvalidDataException("The compressed MusicXML file has no root score.");
        }

        var root = entries.First(e => string.Equals(e.Name, rootPath, StringComparison.OrdinalIgnoreCase));
        var document = ParseXml(root.Data);
        if (!IsMusicXmlRoot(document.Root?.Name.LocalName ?? string.Empty))
        {
            throw new InvalidDataException("The compressed file does not contain a MusicXML score.");
        }

        return new MusicXmlFile
        {
            Document = document,
            Compressed = true,
            RootPath = root.Name,
            Entries = entries
        };
    }

    private static XDocument ParseXml(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            return XDocument.Load(stream, LoadOptions.PreserveWhitespace);
        }
        catch (System.Xml.XmlException ex)
        {
            throw new InvalidDataException("The MusicXML document is not valid XML: " + ex.Message, ex);
        }
    }

    private static byte[] Serialize(XDocument document)
    {
        using var output = new MemoryStream();
        document.Save(output, SaveOptions.None);
        return output.ToArray();
    }
}
