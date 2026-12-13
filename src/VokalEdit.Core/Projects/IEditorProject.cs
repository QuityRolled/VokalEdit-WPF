using System.IO.Compression;
using System.Text;
using System.Xml;
using VokalEdit.Core.Midi;
using VokalEdit.Core.Model;
using VokalEdit.Core.MusicXml;
using VokalEdit.Core.Svp;

namespace VokalEdit.Core.Projects;

public enum ProjectFormat
{
    Unknown,
    SynthesizerV,
    VocaloidVsq3,
    VocaloidVsq4,
    VocaloidVsq,
    Ust,
    Ustx,
    Midi,
    VocaloidVsqBinary,
    MusicXml,
    UfData,
    VocaloidVpr,
    CeVioCcs,
    CeVioCcst,
    VoiSona,
    AceStudio,
    VoiSonaTssprj,
    VoiSonaTssln,
    VoiSonaTsmsln,
    AceAcep,
    AceAcet,
    PiaproPpsf,
    PiaproPpsfLegacy,
    DeepVocalDv,
    TuneLabTlp,
    TuneLabTlpx,
    CadenciiXvsq,
    VocaloidVxf,
    DiffSingerDs,
    NiaoNiaoNn,
    AiSingersAisp
}

/// <summary>An open project of any supported format.</summary>
public interface IEditorProject
{
    Song Song { get; }
    string? FilePath { get; }
    string FileName { get; }
    string FileExtension { get; }
    void Save(string? path = null);
}

/// <summary>
/// Opens project files and detects the real format from the file content,
/// not only from the file extension.
/// </summary>
public static class ProjectFileIO
{
    public static IEditorProject CreateEmpty() => SvpProjectFile.CreateEmpty();

    public static ProjectFormat DetectFormat(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("File path is empty.", nameof(path));
        }

        byte[] bytes = File.ReadAllBytes(path);
        var format = DetectFormat(bytes);
        string extension = Path.GetExtension(path).ToLowerInvariant();
        return format switch
        {
            ProjectFormat.VoiSona => extension switch
            {
                ".tssprj" => ProjectFormat.VoiSonaTssprj,
                ".tssln" => ProjectFormat.VoiSonaTssln,
                ".tsmsln" => ProjectFormat.VoiSonaTsmsln,
                _ => format
            },
            ProjectFormat.AceStudio => extension switch
            {
                ".acep" => ProjectFormat.AceAcep,
                ".acet" => ProjectFormat.AceAcet,
                _ => format
            },
            ProjectFormat.PiaproPpsf when extension == ".ppsf" => ProjectFormat.PiaproPpsf,
            ProjectFormat.DeepVocalDv when extension == ".dv" => ProjectFormat.DeepVocalDv,
            ProjectFormat.DiffSingerDs when extension == ".ds" => ProjectFormat.DiffSingerDs,
            ProjectFormat.NiaoNiaoNn when extension == ".nn" => ProjectFormat.NiaoNiaoNn,
            ProjectFormat.AiSingersAisp when extension == ".aisp" => ProjectFormat.AiSingersAisp,
            ProjectFormat.Unknown when extension == ".ppsf" => ProjectFormat.PiaproPpsfLegacy,
            ProjectFormat.Unknown when extension == ".dv" => ProjectFormat.DeepVocalDv,
            _ => format
        };
    }

    public static ProjectFormat DetectFormat(byte[] bytes)
    {
        if (bytes.Length == 0)
        {
            return ProjectFormat.Unknown;
        }

        if (SvpFile.IsZip(bytes))
        {
            try
            {
                using var input = new MemoryStream(bytes, writable: false);
                using var archive = new ZipArchive(input, ZipArchiveMode.Read);
                var entries = new List<(string Name, byte[] Data)>();
                foreach (var entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name))
                    {
                        continue;
                    }

                    using var stream = entry.Open();
                    using var output = new MemoryStream();
                    stream.CopyTo(output);
                    entries.Add((entry.FullName, output.ToArray()));
                }

                // A VOCALOID archive holds vsq3/vsq4 XML under an entry often named "Project".
                foreach (var entry in entries)
                {
                    var format = DetectXml(entry.Data);
                    if (format != ProjectFormat.Unknown)
                    {
                        return format;
                    }
                }

                foreach (var entry in entries)
                {
                    if (MusicXmlFile.LooksLikeMusicXml(entry.Data))
                    {
                        return ProjectFormat.MusicXml;
                    }
                }

                foreach (var entry in entries)
                {
                    if (VprProjectFile.LooksLikeVpr(entry.Data))
                    {
                        return ProjectFormat.VocaloidVpr;
                    }
                }

                var cevio = CevioProjectFile.DetectZip(entries.Select(e => e.Data));
                if (cevio != ProjectFormat.Unknown)
                {
                    return cevio;
                }

                var voisona = VoiSonaProjectFile.DetectZip(entries.Select(e => e.Data));
                if (voisona != ProjectFormat.Unknown)
                {
                    return voisona;
                }

                var ace = AceProjectFile.DetectZip(entries.Select(e => e.Data));
                if (ace != ProjectFormat.Unknown)
                {
                    return ace;
                }

                var ppsf = PpsfProjectFile.DetectZip(entries.Select(e => e.Data));
                if (ppsf != ProjectFormat.Unknown)
                {
                    return ppsf;
                }

                foreach (var entry in entries)
                {
                    if (entry.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
                        LooksLikeJson(entry.Data))
                    {
                        return ProjectFormat.SynthesizerV;
                    }
                }
            }
            catch (InvalidDataException)
            {
                return ProjectFormat.Unknown;
            }

            return ProjectFormat.Unknown;
        }

        if (SvpFile.IsGzip(bytes))
        {
            return ProjectFormat.SynthesizerV;
        }

        if (bytes.Length >= 4 && bytes[0] == 'M' && bytes[1] == 'T' && bytes[2] == 'h' && bytes[3] == 'd')
        {
            try
            {
                var midi = MidiFile.Parse(bytes);
                bool vsq = VsqFormat.Read(midi).Count > 0 || VsqFormat.HasVsqChunk(midi);
                return vsq ? ProjectFormat.VocaloidVsqBinary : ProjectFormat.Midi;
            }
            catch (InvalidDataException)
            {
                return ProjectFormat.Midi;
            }
        }

        var deepVocal = DeepVocalProjectFile.Detect(bytes);
        if (deepVocal != ProjectFormat.Unknown)
        {
            return deepVocal;
        }

        if (VoiSonaValueTreeProjectFile.Detect(bytes))
        {
            return ProjectFormat.VoiSona;
        }

        if (AceProjectFile.IsAcep2(bytes))
        {
            return ProjectFormat.AceStudio;
        }

        var vxf = VxfProjectFile.Detect(bytes);
        if (vxf != ProjectFormat.Unknown)
        {
            return vxf;
        }

        var xvsq = XvsqProjectFile.Detect(bytes);
        if (xvsq != ProjectFormat.Unknown)
        {
            return xvsq;
        }

        var diffSinger = DiffSingerProjectFile.Detect(bytes);
        if (diffSinger)
        {
            return ProjectFormat.DiffSingerDs;
        }

        if (NiaoNiaoProjectFile.Detect(bytes))
        {
            return ProjectFormat.NiaoNiaoNn;
        }

        if (AiSingersProjectFile.Detect(bytes))
        {
            return ProjectFormat.AiSingersAisp;
        }

        var xmlFormat = DetectXml(bytes);
        if (xmlFormat != ProjectFormat.Unknown)
        {
            return xmlFormat;
        }

        var cevioXml = CevioProjectFile.DetectXml(bytes);
        if (cevioXml != ProjectFormat.Unknown)
        {
            return cevioXml;
        }

        try
        {
            var text = TextEncodings.Decode(bytes, out _, out _, out _);
            if (TextEncodings.LooksLikeUst(text))
            {
                return ProjectFormat.Ust;
            }

            if (TextEncodings.LooksLikeUstx(text))
            {
                return ProjectFormat.Ustx;
            }
        }
        catch (DecoderFallbackException)
        {
            // Not a text project; fall through to the other checks.
        }

        if (LooksLikeUfData(bytes))
        {
            return ProjectFormat.UfData;
        }

        var voisonaJson = VoiSonaProjectFile.Detect(bytes);
        if (voisonaJson != ProjectFormat.Unknown)
        {
            return voisonaJson;
        }

        var aceJson = AceProjectFile.Detect(bytes);
        if (aceJson != ProjectFormat.Unknown)
        {
            return aceJson;
        }

        var ppsfJson = PpsfProjectFile.Detect(bytes);
        if (ppsfJson != ProjectFormat.Unknown)
        {
            return ppsfJson;
        }

        var tuneLab = TuneLabProjectFile.Detect(bytes);
        if (tuneLab != ProjectFormat.Unknown)
        {
            return tuneLab;
        }

        if (LooksLikeJson(bytes))
        {
            return ProjectFormat.SynthesizerV;
        }

        return ProjectFormat.Unknown;
    }

    public static IEditorProject Load(string path)
    {
        var format = DetectFormat(path);
        return format switch
        {
            ProjectFormat.SynthesizerV => SvpProjectFile.Load(path),
            ProjectFormat.VocaloidVsq3 or ProjectFormat.VocaloidVsq4 or ProjectFormat.VocaloidVsq
                => VocaloidProjectFile.Load(path),
            ProjectFormat.Ust => UstProjectFile.Load(path),
            ProjectFormat.Ustx => UstxProjectFile.Load(path),
            ProjectFormat.Midi or ProjectFormat.VocaloidVsqBinary => MidiProjectFile.Load(path),
            ProjectFormat.MusicXml => MusicXmlProjectFile.Load(path),
            ProjectFormat.UfData => UfDataProjectFile.Load(path),
            ProjectFormat.VocaloidVpr => VprProjectFile.Load(path),
            ProjectFormat.CeVioCcs or ProjectFormat.CeVioCcst => CevioProjectFile.Load(path),
            ProjectFormat.VoiSona or ProjectFormat.VoiSonaTssprj or ProjectFormat.VoiSonaTssln or
                ProjectFormat.VoiSonaTsmsln => VoiSonaValueTreeProjectFile.IsBinaryFile(path)
                    ? VoiSonaValueTreeProjectFile.Load(path)
                    : VoiSonaProjectFile.Load(path),
            ProjectFormat.AceStudio or ProjectFormat.AceAcep or ProjectFormat.AceAcet => AceProjectFile.Load(path),
            ProjectFormat.PiaproPpsf => PpsfProjectFile.Load(path),
            ProjectFormat.DeepVocalDv => DeepVocalProjectFile.Load(path),
            ProjectFormat.TuneLabTlp or ProjectFormat.TuneLabTlpx => TuneLabProjectFile.Load(path),
            ProjectFormat.CadenciiXvsq => XvsqProjectFile.Load(path),
            ProjectFormat.VocaloidVxf => VxfProjectFile.Load(path),
            ProjectFormat.DiffSingerDs => DiffSingerProjectFile.Load(path),
            ProjectFormat.NiaoNiaoNn => NiaoNiaoProjectFile.Load(path),
            ProjectFormat.AiSingersAisp => AiSingersProjectFile.Load(path),
            ProjectFormat.PiaproPpsfLegacy => throw new InvalidDataException(
                "Old binary Piapro Studio .ppsf files are not supported. The file was not changed."),
            _ => throw new InvalidDataException(
                "This file is not a supported project.")
        };
    }

    private static ProjectFormat DetectXml(byte[] bytes)
    {
        try
        {
            using var input = new MemoryStream(bytes, writable: false);
            using var reader = XmlReader.Create(input, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Ignore,
                XmlResolver = null,
                IgnoreWhitespace = true,
                IgnoreComments = true
            });
            reader.MoveToContent();
            return reader.LocalName.ToLowerInvariant() switch
            {
                "vsq3" => ProjectFormat.VocaloidVsq3,
                "vsq4" => ProjectFormat.VocaloidVsq4,
                "vsq" => ProjectFormat.VocaloidVsq,
                "score-partwise" or "score-timewise" => ProjectFormat.MusicXml,
                _ => ProjectFormat.Unknown
            };
        }
        catch (XmlException)
        {
            return ProjectFormat.Unknown;
        }
    }

    private static bool LooksLikeUfData(byte[] bytes)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(bytes);
            var root = document.RootElement;
            return root.ValueKind == System.Text.Json.JsonValueKind.Object &&
                   root.TryGetProperty("formatVersion", out _) &&
                   (root.TryGetProperty("project", out _) || root.TryGetProperty("projects", out _));
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }

    private static bool LooksLikeJson(byte[] bytes)
    {
        int offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        for (int i = offset; i < bytes.Length && i < offset + 512; i++)
        {
            if (char.IsWhiteSpace((char)bytes[i]))
            {
                continue;
            }

            return bytes[i] == (byte)'{';
        }

        return false;
    }

    /// <summary>Reads the XML declaration encoding, when the declaration names one.</summary>
    internal static Encoding ResolveEncoding(byte[] bytes, out bool hasBom)
    {
        hasBom = false;
        Encoding encoding = new UTF8Encoding(false);

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            hasBom = true;
            return new UTF8Encoding(true);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            hasBom = true;
            return new UnicodeEncoding(false, true);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            hasBom = true;
            return new UnicodeEncoding(true, true);
        }

        string head = Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 256));
        int declaration = head.IndexOf("<?xml", StringComparison.OrdinalIgnoreCase);
        if (declaration >= 0)
        {
            int end = head.IndexOf("?>", declaration, StringComparison.Ordinal);
            if (end > declaration)
            {
                string text = head.Substring(declaration, end - declaration);
                int encodingIndex = text.IndexOf("encoding", StringComparison.OrdinalIgnoreCase);
                if (encodingIndex >= 0)
                {
                    int quote = text.IndexOfAny(new[] { '"', '\'' }, encodingIndex);
                    if (quote >= 0)
                    {
                        int quoteEnd = text.IndexOf(text[quote], quote + 1);
                        if (quoteEnd > quote)
                        {
                            string name = text.Substring(quote + 1, quoteEnd - quote - 1).Trim();
                            try
                            {
                                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                                encoding = Encoding.GetEncoding(name);
                            }
                            catch (ArgumentException)
                            {
                                encoding = new UTF8Encoding(false);
                            }
                        }
                    }
                }
            }
        }

        return encoding;
    }
}
