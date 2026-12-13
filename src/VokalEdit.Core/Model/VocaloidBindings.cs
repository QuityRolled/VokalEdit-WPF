using System.Xml.Linq;

namespace VokalEdit.Core.Model;

/// <summary>A note inside a VOCALOID XML part. Positions are stored in ticks.</summary>
internal sealed class VocaloidNoteBinding
{
    public required XElement Note { get; set; }
    public required XElement Part { get; init; }
    public long PartStartTicks { get; set; }
}

/// <summary>The VOCALOID track element and the part that receives new notes.</summary>
internal sealed class VocaloidTrackBinding
{
    public required XElement Track { get; init; }
    public XElement? PrimaryPart { get; set; }
    public long PrimaryPartStartTicks { get; set; }
}
