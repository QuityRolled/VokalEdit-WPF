using System.Xml.Linq;

namespace VokalEdit.Core.Model;

/// <summary>Where a note is stored in a CeVIO CCS/CCST XML document.</summary>
internal sealed class CevioNoteBinding
{
    public required XElement Note { get; init; }
    public required CevioTrackBinding Track { get; init; }
    public string? Phoneme { get; init; }
    public string? OriginalLyric { get; init; }
    public bool HadLyric { get; init; }
}

/// <summary>The Unit, Song and Score that hold a CeVIO track.</summary>
internal sealed class CevioTrackBinding
{
    public required string GroupId { get; init; }
    public required XElement Unit { get; init; }
    public required XElement Song { get; init; }
    public XElement? Score { get; set; }
    public XElement? Group { get; init; }
}
