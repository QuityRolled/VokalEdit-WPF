using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using VokalEdit.Core.Model;

namespace VokalEdit.Core.Svp;

/// <summary>
/// An open .svp project. The editor changes only the notes it knows about.
/// Every other part of the original file (unknown tracks, render settings,
/// extra JSON chunks, ZIP entries) is written back unchanged.
/// </summary>
public sealed class SvpProjectFile : VokalEdit.Core.Projects.IEditorProject
{
    private readonly List<Chunk> _chunks = new();
    private int _chunkIndex = -1;
    private string _chunkText = string.Empty;

    private SvpProjectFile()
    {
    }

    public SvpFile Container { get; private set; } = null!;
    public JsonObject Project { get; private set; } = null!;
    public Song Song { get; private set; } = null!;
    public int Version { get; private set; }
    public string? FilePath { get; private set; }

    public string FileName => string.IsNullOrEmpty(FilePath) ? "Untitled.svp" : Path.GetFileName(FilePath);

    public string FileExtension => ".svp";

    public static SvpProjectFile Load(string path)
    {
        var container = SvpFile.Load(path);
        var project = ParseContainer(container);
        project.FilePath = path;
        return project;
    }

    public static SvpProjectFile CreateEmpty()
    {
        string json = BuildEmptyProjectJson();
        var container = SvpFile.FromText(json);
        var project = ParseContainer(container);
        project.Version = 2;
        return project;
    }

    /// <summary>Writes the current song back, keeping all unknown JSON data.</summary>
    public void Save(string? path = null)
    {
        string target = path ?? FilePath ?? throw new InvalidOperationException("No file path to save to.");

        ApplySongToProject();

        var options = new JsonSerializerOptions
        {
            WriteIndented = _chunkText.Contains('\n'),
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        string json = Project.ToJsonString(options);
        string newText = ReplaceChunk(Container.Text, _chunks[_chunkIndex], json);
        byte[] bytes = Container.ToBytes(newText);

        File.WriteAllBytes(target, bytes);

        FilePath = target;
        Container = Container.WithText(newText);
        IndexChunks(newText);
    }

    public string ToJsonText()
    {
        ApplySongToProject();
        return Project.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
    }

    private static SvpProjectFile ParseContainer(SvpFile container)
    {
        var (chunks, root, index, version) = FindProjectChunk(container.Text);
        var song = SvpProjectReader.Read(root);

        var project = new SvpProjectFile
        {
            Container = container,
            Project = root,
            Song = song,
            Version = version
        };
        project._chunks.AddRange(chunks);
        project._chunkIndex = index;
        project._chunkText = container.Text.Substring(chunks[index].Start, chunks[index].Length);
        return project;
    }

    private static (List<Chunk> Chunks, JsonObject Root, int Index, int Version) FindProjectChunk(string text)
    {
        var chunks = SplitChunks(text);
        if (chunks.Count == 0)
        {
            throw new InvalidDataException("The file is empty or is not a Synthesizer V project.");
        }

        JsonObject? best = null;
        int bestIndex = -1;
        int bestVersion = int.MinValue;

        for (int i = 0; i < chunks.Count; i++)
        {
            var part = text.Substring(chunks[i].Start, chunks[i].Length);
            JsonObject? root = null;
            try
            {
                root = JsonNode.Parse(part) as JsonObject;
            }
            catch (JsonException)
            {
                continue;
            }

            if (root is null)
            {
                continue;
            }

            bool looksLikeProject = root["tracks"] is JsonArray || root["version"] is not null;
            if (!looksLikeProject)
            {
                continue;
            }

            int version = SvpProjectReader.ReadVersion(root);
            if (version >= bestVersion)
            {
                best = root;
                bestIndex = i;
                bestVersion = version;
            }
        }

        if (best is null || bestIndex < 0)
        {
            throw new InvalidDataException("No Synthesizer V JSON project was found in this file.");
        }

        return (chunks, best, bestIndex, Math.Max(1, bestVersion));
    }

    private void IndexChunks(string text)
    {
        _chunks.Clear();
        _chunks.AddRange(SplitChunks(text));

        JsonObject? best = null;
        int bestIndex = -1;
        int bestVersion = int.MinValue;
        for (int i = 0; i < _chunks.Count; i++)
        {
            try
            {
                var root = JsonNode.Parse(text.Substring(_chunks[i].Start, _chunks[i].Length)) as JsonObject;
                if (root is null || (root["tracks"] is null && root["version"] is null))
                {
                    continue;
                }

                int version = SvpProjectReader.ReadVersion(root);
                if (version >= bestVersion)
                {
                    best = root;
                    bestIndex = i;
                    bestVersion = version;
                }
            }
            catch (JsonException)
            {
                // Leave broken chunks untouched.
            }
        }

        if (bestIndex < 0)
        {
            throw new InvalidDataException("The saved project could not be read back.");
        }

        _chunkIndex = bestIndex;
        _chunkText = text.Substring(_chunks[bestIndex].Start, _chunks[bestIndex].Length);
    }

    private static List<Chunk> SplitChunks(string text)
    {
        var chunks = new List<Chunk>();
        int i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && (text[i] == '\0' || char.IsWhiteSpace(text[i])))
            {
                i++;
            }

            if (i >= text.Length)
            {
                break;
            }

            int start = i;
            while (i < text.Length && text[i] != '\0')
            {
                i++;
            }

            int end = i;
            while (end > start && char.IsWhiteSpace(text[end - 1]))
            {
                end--;
            }

            if (end > start)
            {
                chunks.Add(new Chunk(start, end - start));
            }
        }

        return chunks;
    }

    private static string ReplaceChunk(string text, Chunk chunk, string replacement)
    {
        var builder = new StringBuilder(text.Length - chunk.Length + replacement.Length);
        builder.Append(text, 0, chunk.Start);
        builder.Append(replacement);
        builder.Append(text, chunk.Start + chunk.Length, text.Length - chunk.Start - chunk.Length);
        return builder.ToString();
    }

    private void ApplySongToProject()
    {
        var groups = new Dictionary<JsonObject, JsonArray>();

        foreach (var track in Song.Tracks)
        {
            foreach (var note in track.Notes.OrderBy(n => n.Start))
            {
                var binding = note.Binding ?? track.PrimaryBinding;
                if (binding is null)
                {
                    continue;
                }

                note.Binding = binding;

                JsonObject noteNode;
                if (note.Source is not null)
                {
                    noteNode = (JsonObject)note.Source.DeepClone();
                }
                else
                {
                    noteNode = new JsonObject
                    {
                        ["musicalType"] = "singing",
                        ["phonemes"] = "",
                        ["attributes"] = new JsonObject
                        {
                            ["tF0Left"] = note.GlideInSeconds,
                            ["tF0Right"] = note.GlideOutSeconds
                        }
                    };
                }

                noteNode["onset"] = Math.Max(0, note.Start - binding.StartBlicks);
                noteNode["duration"] = Math.Max(1, note.Duration);
                noteNode["pitch"] = note.Pitch - binding.PitchOffset;
                noteNode["lyrics"] = note.Lyric;
                note.Source = noteNode;

                if (!groups.TryGetValue(binding.Group, out var notesArray))
                {
                    notesArray = new JsonArray();
                    groups[binding.Group] = notesArray;
                }

                notesArray.Add(noteNode);
            }
        }

        foreach (var (group, notesArray) in groups)
        {
            group["notes"] = notesArray;
        }
    }

    private static string BuildEmptyProjectJson()
    {
        long quarter = (long)TempoMap.BlicksPerQuarter;
        var notes = new JsonArray();
        string[] lyrics = { "vo", "kal", "e", "dit" };
        int[] pitches = { 60, 62, 64, 67 };
        for (int i = 0; i < lyrics.Length; i++)
        {
            notes.Add(new JsonObject
            {
                ["onset"] = i * quarter,
                ["duration"] = quarter,
                ["pitch"] = pitches[i],
                ["lyrics"] = lyrics[i],
                ["musicalType"] = "singing",
                ["phonemes"] = "",
                ["attributes"] = new JsonObject
                {
                    ["tF0Left"] = 0.04,
                    ["tF0Right"] = 0.04
                }
            });
        }

        var root = new JsonObject
        {
            ["version"] = 2,
            ["timeAxis"] = new JsonObject
            {
                ["tempo"] = new JsonArray
                {
                    new JsonObject { ["position"] = 0, ["beatPerMinute"] = 120 }
                },
                ["measure"] = new JsonArray
                {
                    new JsonObject { ["index"] = 0, ["numerator"] = 4, ["denominator"] = 4 }
                }
            },
            ["library"] = new JsonArray
            {
                new JsonObject
                {
                    ["name"] = "Track 1",
                    ["uuid"] = "vokaledit-track-1",
                    ["notes"] = notes,
                    ["parameters"] = new JsonObject
                    {
                        ["pitchDelta"] = new JsonObject
                        {
                            ["mode"] = "linear",
                            ["points"] = new JsonArray()
                        }
                    }
                }
            },
            ["tracks"] = new JsonArray
            {
                new JsonObject
                {
                    ["name"] = "Track 1",
                    ["dispColor"] = "#4CC2FF",
                    ["dispOrder"] = 0,
                    ["renderEnabled"] = true,
                    ["mixer"] = new JsonObject
                    {
                        ["gain"] = 0,
                        ["pan"] = 0,
                        ["mute"] = false,
                        ["solo"] = false
                    },
                    ["mainRef"] = new JsonObject
                    {
                        ["groupID"] = "vokaledit-track-1",
                        ["blickOffset"] = 0,
                        ["pitchOffset"] = 0
                    },
                    ["groups"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["groupID"] = "vokaledit-track-1",
                            ["blickOffset"] = 0,
                            ["pitchOffset"] = 0
                        }
                    }
                }
            },
            ["renderConfig"] = new JsonObject(),
            ["settings"] = new JsonObject()
        };

        return root.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
    }

    private readonly record struct Chunk(int Start, int Length);
}
