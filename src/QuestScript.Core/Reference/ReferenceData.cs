using System.Text;

namespace QuestScript.Reference;

/// <summary>A code name of the reference data with its English name.</summary>
public sealed record RefEntry(string CodeName, string Name)
{
    public override string ToString() => Name.Length > 0 ? $"{CodeName}  ·  {Name}" : CodeName;
}

/// <summary>
/// The game's reference text files (server_dep\silkroad\textdata, or the SR_GameRefData folder of
/// the service manager): character data (NPCs and monsters), item data and the text strings, for
/// the suggestions and name previews of the quest form. Read only.
/// </summary>
public sealed class ReferenceData
{
    public string Folder { get; }
    public List<RefEntry> Npcs { get; } = [];
    public List<RefEntry> Monsters { get; } = [];
    public List<RefEntry> Items { get; } = [];
    /// <summary>Text key (SN_...) → English text.</summary>
    public Dictionary<string, string> Texts { get; } = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);

    private ReferenceData(string folder) => Folder = folder;

    /// <summary>True when the folder holds the files this reads.</summary>
    public static bool LooksLikeReferenceFolder(string folder) =>
        Directory.Exists(folder) && (File.Exists(Path.Combine(folder, "CharacterData.txt")) || File.Exists(Path.Combine(folder, "characterdata.txt")));

    public static ReferenceData Load(string folder)
    {
        var data = new ReferenceData(folder);
        foreach (string file in Directory.GetFiles(folder, "Text*.txt"))
        {
            foreach (string[] c in Rows(file))
            {
                // service, key, korean, 5 × 0, english, vietnamese ...
                if (c.Length > 8 && c[0] == "1" && c[1].Length > 0)
                    data.Texts[c[1]] = c[8].Length > 0 && c[8] != "0" ? c[8] : data.Texts.GetValueOrDefault(c[1], "");
            }
        }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in DataFiles(folder, "CharacterData").Concat(DataFiles(folder, "ItemData")))
        {
            foreach (string[] c in Rows(file))
            {
                // service, id, CodeName128, ObjName128, OrgObjCodeName128, NameStrID128 ...
                if (c.Length < 6 || c[0] != "1" || !seen.Add(c[2]))
                    continue;
                string name = data.Texts.GetValueOrDefault(c[5], "");
                data._names[c[2]] = name;
                var entry = new RefEntry(c[2], name);
                if (c[2].StartsWith("NPC_", StringComparison.OrdinalIgnoreCase))
                    data.Npcs.Add(entry);
                else if (c[2].StartsWith("MOB_", StringComparison.OrdinalIgnoreCase))
                    data.Monsters.Add(entry);
                else if (c[2].StartsWith("ITEM_", StringComparison.OrdinalIgnoreCase))
                    data.Items.Add(entry);
            }
        }
        foreach (List<RefEntry> list in new[] { data.Npcs, data.Monsters, data.Items })
            list.Sort((a, b) => string.Compare(a.CodeName, b.CodeName, StringComparison.OrdinalIgnoreCase));
        return data;
    }

    /// <summary>The English name of a code name or the text of a text key ("" when unknown).</summary>
    public string Describe(string codeOrKey) =>
        _names.TryGetValue(codeOrKey, out string? n) ? n : Texts.GetValueOrDefault(codeOrKey, "");

    // CharacterData.txt lists the part files (CharacterData_5000.txt ...); older folders have the data in it.
    private static IEnumerable<string> DataFiles(string folder, string name)
    {
        string index = Path.Combine(folder, name + ".txt");
        if (!File.Exists(index))
            yield break;
        string[] lines = ReadLines(index).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("//")).ToArray();
        if (lines.Length > 0 && lines.All(l => l.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)))
        {
            foreach (string part in lines)
            {
                string path = Path.Combine(folder, part);
                if (File.Exists(path))
                    yield return path;
            }
        }
        else
            yield return index;
    }

    private static IEnumerable<string[]> Rows(string file)
    {
        foreach (string line in ReadLines(file))
        {
            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal))
                continue;
            yield return line.TrimEnd('\r').Split('\t');
        }
    }

    // The game's text files are UTF-16 with a byte order mark; some edited copies are UTF-8.
    private static IEnumerable<string> ReadLines(string file)
    {
        using var reader = new StreamReader(file, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        while (reader.ReadLine() is string line)
            yield return line;
    }
}
