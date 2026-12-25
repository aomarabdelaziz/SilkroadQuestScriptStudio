using QuestScript.Lua.Compiler;
using QuestScript.Lua.Syntax;
using QuestScript.Quests;
using QuestScript.Reference;
using QuestScript.Scripts;

namespace QuestScriptStudio.Shell;

/// <summary>
/// The opened script and what belongs to it: the quest list that registers its quests
/// (QuestList.sct for Quest.sct, EventList.sct for Event.sct), the constants of define.sct
/// and the reference data for the suggestions.
/// </summary>
internal sealed class Workspace
{
    private readonly Dictionary<ScriptChunk, ChunkSession> _sessions = [];

    public ScriptFile? File { get; private set; }
    /// <summary>The file was made from a folder of .lua files and has no place yet: Save asks for one.</summary>
    public bool NeedsPath { get; private set; }
    public ScriptDefinitions Defs { get; private set; } = ScriptDefinitions.Empty;
    public ReferenceData? Ref { get; set; }
    public ScriptFile? ListFile { get; private set; }
    public QuestListDocument? List { get; private set; }
    public bool ListChanged { get; set; }
    /// <summary>Why the server would not read the opened file (a NAME.LUA next to NAME.sct).</summary>
    public string? Warning { get; private set; }

    public bool Modified => (File?.Modified ?? false) || ListChanged || NeedsPath;

    public void Open(string path)
    {
        _sessions.Clear();
        Warning = null;
        NeedsPath = false;
        if (Directory.Exists(path))
        {
            string folder = Path.GetFullPath(path);
            File = ScriptFile.FromSourceFolder(folder, Path.Combine(Path.GetDirectoryName(folder) ?? folder, Path.GetFileName(folder) + ".sct"));
            NeedsPath = true;
            if (File.Chunks.Count == 0)
                throw new IOException("the folder holds no .lua files");
        }
        else
            File = ScriptFile.Load(path);

        string dir = Path.GetDirectoryName(Path.GetFullPath(File.Path)) ?? "";
        string stem = Path.GetFileNameWithoutExtension(File.Path);
        Defs = LoadDefinitions(dir);
        ListFile = null;
        List = null;
        ListChanged = false;
        string? listStem = stem.ToUpperInvariant() switch { "QUEST" => "QuestList", "EVENT" => "EventList", _ => null };
        if (listStem != null && FindScript(dir, listStem) is string listPath)
        {
            try
            {
                ListFile = ScriptFile.Load(listPath);
                List = QuestListDocument.Parse(ListFile.Chunks[0].Source);
            }
            catch (Exception e) when (e is LuaSyntaxException or IOException or QuestScript.Lua.Bytecode.ChunkFormatException)
            {
                ListFile = null;
                List = null;
            }
        }
        if (File.Format == ScriptFormat.Bytecode && System.IO.File.Exists(Path.Combine(dir, stem + ".LUA")) && !NeedsPath)
            Warning = $"{stem}.LUA is next to {Path.GetFileName(File.Path)}: the game server loads the .LUA file instead of the .sct.";
    }

    // NAME.LUA first, as the server (ScriptState_ResolveFileName), then NAME.sct.
    private static string? FindScript(string dir, string stem)
    {
        foreach (string ext in new[] { ".LUA", ".sct" })
        {
            string p = Path.Combine(dir, stem + ext);
            if (System.IO.File.Exists(p))
                return p;
        }
        return null;
    }

    private static ScriptDefinitions LoadDefinitions(string dir)
    {
        if (FindScript(dir, "define") is not string path)
            return ScriptDefinitions.Empty;
        try
        {
            return ScriptDefinitions.Load(path);
        }
        catch (Exception e) when (e is LuaSyntaxException or IOException or QuestScript.Lua.Bytecode.ChunkFormatException)
        {
            return ScriptDefinitions.Empty;
        }
    }

    public ChunkSession Session(ScriptChunk chunk)
    {
        if (!_sessions.TryGetValue(chunk, out ChunkSession? s))
            _sessions[chunk] = s = new ChunkSession(chunk);
        return s;
    }

    /// <summary>The quest name a chunk stands for: SN_QNO_X.lua → QNO_X (no decompiling).</summary>
    public static string DisplayName(ScriptChunk c)
    {
        string name = Path.GetFileNameWithoutExtension(c.FileName);
        if (name.StartsWith("SN_", StringComparison.OrdinalIgnoreCase))
            name = name[3..];
        return name.Length > 0 ? name : c.ChunkName;
    }

    /// <summary>The chunk is registered in the quest list (null when there is no list).</summary>
    public bool? IsListed(ScriptChunk c)
    {
        if (List == null)
            return null;
        return List.Entries.Any(e => string.Equals(e.FileName, c.FileName, StringComparison.OrdinalIgnoreCase) || c.FunctionNames.Contains(e.FunctionName));
    }

    public void AddToList(ScriptChunk c, string function)
    {
        if (List == null || List.Contains(function))
            return;
        List.Entries.Add(new QuestListEntry(c.FileName, function));
        ListChanged = true;
    }

    public void RemoveFromList(ScriptChunk c)
    {
        if (List == null)
            return;
        if (List.Entries.RemoveAll(e => string.Equals(e.FileName, c.FileName, StringComparison.OrdinalIgnoreCase)) > 0)
            ListChanged = true;
    }

    public void RenameInList(string oldFile, string newFile, string oldFunction, string newFunction)
    {
        if (List == null)
            return;
        for (int i = 0; i < List.Entries.Count; i++)
        {
            QuestListEntry e = List.Entries[i];
            if (string.Equals(e.FileName, oldFile, StringComparison.OrdinalIgnoreCase) || e.FunctionName == oldFunction)
            {
                List.Entries[i] = new QuestListEntry(newFile, newFunction);
                ListChanged = true;
            }
        }
    }

    public void Forget(ScriptChunk c) => _sessions.Remove(c);

    /// <summary>Writes the file (and the quest list when it changed). Compile errors are <see cref="ScriptCompileException"/>.</summary>
    public string Save(string? path = null)
    {
        ScriptFile file = File ?? throw new InvalidOperationException("no file is open");
        if (path != null)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".lua")
            {
                if (file.Chunks.Count != 1)
                    throw new IOException("a file of several chunks is saved as .sct (or exported as one .lua file per chunk)");
                file.Format = ScriptFormat.Source;
            }
            else
                file.Format = ScriptFormat.Bytecode;
        }
        int modified = file.Chunks.Count(c => c.Modified);
        file.Save(path);
        NeedsPath = false;
        string result = $"Saved {Path.GetFileName(file.Path)}: {file.Chunks.Count} chunk(s), {modified} compiled from source";
        if (ListChanged && ListFile != null && List != null)
        {
            string source = List.Regenerate();
            LuaCompiler.Compile(source, ListFile.Chunks[0].ChunkName);
            ListFile.Chunks[0].SetSource(source);
            ListFile.Save();
            ListChanged = false;
            result += $"; {Path.GetFileName(ListFile.Path)} updated ({List.Entries.Count} quests)";
        }
        return result;
    }
}

/// <summary>The editing state of one chunk: its source and the quest read from it.</summary>
internal sealed class ChunkSession(ScriptChunk chunk)
{
    public ScriptChunk Chunk { get; } = chunk;
    private QuestDocument? _doc;
    private string? _parsedSource;
    public string? ParseError { get; private set; }

    /// <summary>The document of the chunk's current source (null when it does not parse).</summary>
    public QuestDocument? Doc
    {
        get
        {
            string source = Chunk.Source;
            if (_parsedSource != source)
            {
                _parsedSource = source;
                try
                {
                    _doc = QuestDocument.Parse(source);
                    ParseError = null;
                }
                catch (LuaSyntaxException e)
                {
                    _doc = null;
                    ParseError = e.Message;
                }
            }
            return _doc;
        }
    }

    /// <summary>A form edit: the quest function is written again into the source.</summary>
    public void FormChanged()
    {
        if (_doc == null || !Chunk.CanEdit)
            return;
        string source = _doc.Regenerate();
        _parsedSource = source;
        Chunk.SetSource(source);
    }

    /// <summary>Source typed in the Lua tab: it must parse and compile.</summary>
    public string? ApplySource(string source, out int line)
    {
        line = 0;
        try
        {
            QuestDocument doc = QuestDocument.Parse(source);
            LuaCompiler.Compile(source, Chunk.ChunkName);
            Chunk.SetSource(source);
            _doc = doc;
            _parsedSource = source;
            ParseError = null;
            return null;
        }
        catch (LuaSyntaxException e)
        {
            line = e.Line;
            return e.Message;
        }
        catch (LuaCompileException e)
        {
            return e.Message;
        }
    }
}
