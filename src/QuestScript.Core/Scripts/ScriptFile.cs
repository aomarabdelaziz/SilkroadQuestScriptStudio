using QuestScript.Lua.Bytecode;
using QuestScript.Lua.Compiler;
using QuestScript.Lua.Decompiler;
using QuestScript.Lua.Syntax;

namespace QuestScript.Scripts;

/// <summary>
/// One source file of a script: a chunk of a .sct (luac keeps one per .lua file it compiled) or a
/// .lua file. A chunk read from bytecode keeps that bytecode until its source is changed, so
/// saving writes untouched chunks byte for byte as they were.
/// </summary>
public sealed class ScriptChunk
{
    private string? _source;

    /// <summary>The chunk name: "@SN_QNO_AM_FERRY1_1.lua".</summary>
    public string ChunkName { get; set; }
    /// <summary>The compiled function as read from the .sct (null for a chunk made from source).</summary>
    public Proto? Original { get; private set; }
    /// <summary>The source was changed since the chunk was read: it is compiled again on save.</summary>
    public bool Modified { get; private set; }
    /// <summary>Why the bytecode could not be shown as Lua (the chunk is then read-only).</summary>
    public string? DecompileError { get; private set; }
    /// <summary>The decompiled source compiles back to the same code (checked when it is decompiled).</summary>
    public bool Verified { get; private set; }

    public ScriptChunk(string chunkName, Proto original)
    {
        ChunkName = chunkName;
        Original = original;
    }

    public ScriptChunk(string chunkName, string source)
    {
        ChunkName = chunkName;
        _source = source;
        Modified = true;
    }

    /// <summary>The file name of the chunk ("SN_QNO_AM_FERRY1_1.lua").</summary>
    public string FileName => ChunkName.TrimStart('@', '=');

    /// <summary>The functions the chunk assigns to globals, read from the bytecode or the source without decompiling.</summary>
    public IReadOnlyList<string> FunctionNames => _names ??= ReadFunctionNames();
    private IReadOnlyList<string>? _names;

    public bool CanEdit => DecompileError == null;

    /// <summary>The Lua source (decompiled on first use for a chunk read from bytecode).</summary>
    public string Source
    {
        get
        {
            if (_source == null)
                Decompile();
            return _source!;
        }
    }

    /// <summary>Replaces the source: the chunk is compiled from it when the file is saved.</summary>
    public void SetSource(string source)
    {
        if (!CanEdit)
            throw new InvalidOperationException("this chunk is kept as bytecode: " + DecompileError);
        if (source == _source)
            return;
        _source = source;
        Modified = true;
        _names = null;
    }

    private void Decompile()
    {
        try
        {
            string source = LuaWriter.Write(LuaDecompiler.DecompileChunk(Original!), preserveLines: true);
            Proto again = LuaCompiler.Compile(source, ChunkName);
            string? diff = ProtoComparer.Difference(Original!, again);
            Verified = diff == null;
            if (!Verified)
                throw new DecompileException("the decompiled source does not compile to the same code: " + diff);
            _source = source;
        }
        catch (Exception e) when (e is DecompileException or LuaSyntaxException or LuaCompileException)
        {
            DecompileError = e.Message;
            _source = "-- This chunk could not be shown as Lua; it is kept as bytecode.\n-- " + e.Message + "\n\n--[[\n" + Disassembler.List(Original!) + "]]\n";
        }
    }

    /// <summary>The compiled chunk: the original bytecode when the source was not changed.</summary>
    public Proto Compile()
    {
        if (!Modified && Original != null)
            return Original;
        return LuaCompiler.Compile(Source, ChunkName);
    }

    /// <summary>After a save the compiled source is the chunk's bytecode.</summary>
    internal void MarkSaved(Proto compiled)
    {
        Original = compiled;
        Modified = false;
        Verified = true;
    }

    private List<string> ReadFunctionNames()
    {
        var names = new List<string>();
        if (_source != null)
        {
            try
            {
                foreach (Stat s in Parser.Parse(_source).Body.Statements)
                {
                    if (s is FunctionStat f)
                        names.Add(string.Join(".", f.NamePath));
                }
            }
            catch (LuaSyntaxException)
            {
            }
            return names;
        }
        // CLOSURE then SETGLOBAL name: a global function
        List<uint> code = Original!.Code;
        for (int pc = 0; pc + 1 < code.Count; pc++)
        {
            if (Instruction.Op(code[pc]) != OpCode.Closure)
                continue;
            int at = pc + 1 + Original.Functions[Instruction.Bx(code[pc])].UpvalueCount;
            if (at < code.Count && Instruction.Op(code[at]) == OpCode.SetGlobal)
                names.Add(Original.Constants[Instruction.Bx(code[at])].String ?? "?");
        }
        return names;
    }
}

public enum ScriptFormat { Bytecode, Source }

/// <summary>
/// A quest script file of the game server: a .sct (bytecode; a luac-combined file holds one chunk
/// per source file, as Quest.sct does) or a .lua source file. The server loads NAME.LUA when it
/// exists and NAME.sct otherwise (ScriptState_ResolveFileName).
/// </summary>
public sealed class ScriptFile
{
    public const string CombinedName = "=(luac)";

    public string Path { get; set; }
    public ScriptFormat Format { get; set; }
    /// <summary>luac combined several source files: one chunk each.</summary>
    public bool Combined { get; set; }
    /// <summary>The size of size_t in the chunk header (4: the game's 32-bit luac).</summary>
    public int SizeT { get; set; } = 4;
    public List<ScriptChunk> Chunks { get; } = [];
    private bool _structureChanged;

    private ScriptFile(string path) => Path = path;

    public string Name => System.IO.Path.GetFileName(Path);

    public bool Modified => _structureChanged || Chunks.Any(c => c.Modified && c.Original != null) || Chunks.Any(c => c.Original == null);

    public static ScriptFile Load(string path)
    {
        byte[] data = File.ReadAllBytes(path);
        var file = new ScriptFile(path);
        if (Chunk.IsBinary(data))
        {
            file.Format = ScriptFormat.Bytecode;
            file.SizeT = Chunk.SizeTOf(data);
            Proto main = Chunk.Read(data);
            if (IsCombined(main))
            {
                file.Combined = true;
                foreach (Proto f in main.Functions)
                    file.Chunks.Add(new ScriptChunk(f.Source ?? "=?", f));
            }
            else
            {
                file.Chunks.Add(new ScriptChunk(main.Source ?? "@" + System.IO.Path.GetFileName(path), main));
            }
        }
        else
        {
            file.Format = ScriptFormat.Source;
            var chunk = new ScriptChunk("@" + System.IO.Path.GetFileName(path), Chunk.Latin1.GetString(data));
            file.Chunks.Add(chunk);
            file._structureChanged = false;
        }
        return file;
    }

    /// <summary>The .lua files of a folder as one combined script (as luac *.lua makes it).</summary>
    public static ScriptFile FromSourceFolder(string folder, string targetPath)
    {
        var file = new ScriptFile(targetPath) { Format = ScriptFormat.Bytecode, Combined = true, _structureChanged = true };
        foreach (string lua in Directory.GetFiles(folder, "*.lua").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            file.Chunks.Add(new ScriptChunk("@" + System.IO.Path.GetFileName(lua), Chunk.Latin1.GetString(File.ReadAllBytes(lua))));
        return file;
    }

    // luac's combine(): CLOSURE i / CALL 0 1 1 for each file, then RETURN.
    private static bool IsCombined(Proto main)
    {
        if (main.Source != CombinedName || main.Code.Count != main.Functions.Count * 2 + 1)
            return false;
        for (int i = 0; i < main.Functions.Count; i++)
        {
            if (main.Code[2 * i] != Instruction.ABx(OpCode.Closure, 0, i) || main.Code[2 * i + 1] != Instruction.ABC(OpCode.Call, 0, 1, 1))
                return false;
        }
        return true;
    }

    public ScriptChunk AddChunk(string fileName, string source)
    {
        var chunk = new ScriptChunk("@" + fileName, source);
        Chunks.Add(chunk);
        _structureChanged = true;
        return chunk;
    }

    public void RemoveChunk(ScriptChunk chunk)
    {
        Chunks.Remove(chunk);
        _structureChanged = true;
    }

    /// <summary>The whole file compiled (the chunks' errors are <see cref="ScriptCompileException"/>).</summary>
    public byte[] Build(out List<(ScriptChunk Chunk, Proto Proto)> compiled)
    {
        compiled = [];
        foreach (ScriptChunk c in Chunks)
        {
            try
            {
                compiled.Add((c, c.Compile()));
            }
            catch (Exception e) when (e is LuaSyntaxException or LuaCompileException)
            {
                throw new ScriptCompileException(c, e.Message);
            }
        }
        Proto main;
        if (Combined || Chunks.Count != 1)
        {
            // luac combine(): "=(luac)", one closure and call per file, maxstacksize 1
            main = new Proto { Source = CombinedName, MaxStackSize = 1 };
            for (int i = 0; i < compiled.Count; i++)
            {
                main.Functions.Add(compiled[i].Proto);
                main.Code.Add(Instruction.ABx(OpCode.Closure, 0, i));
                main.Code.Add(Instruction.ABC(OpCode.Call, 0, 1, 1));
            }
            main.Code.Add(Instruction.ABC(OpCode.Return, 0, 1, 0));
        }
        else
        {
            main = compiled[0].Proto;
        }
        return Chunk.Write(main, SizeT);
    }

    /// <summary>Writes the file: bytecode (.sct) or, for a source file, its Lua.</summary>
    public void Save(string? path = null)
    {
        path ??= Path;
        if (Format == ScriptFormat.Source && Chunks.Count == 1)
        {
            WriteAtomically(path, Chunk.Latin1.GetBytes(Chunks[0].Source));
        }
        else
        {
            byte[] bytes = Build(out List<(ScriptChunk Chunk, Proto Proto)> compiled);
            WriteAtomically(path, bytes);
            foreach ((ScriptChunk c, Proto p) in compiled)
                c.MarkSaved(p);
        }
        Path = path;
        _structureChanged = false;
    }

    /// <summary>Each chunk as its .lua file in the folder (the sources luac would combine again).</summary>
    public void ExportSources(string folder)
    {
        Directory.CreateDirectory(folder);
        foreach (ScriptChunk c in Chunks)
        {
            string name = c.FileName;
            if (name.Length == 0 || name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0)
                name = $"chunk_{Chunks.IndexOf(c) + 1}.lua";
            File.WriteAllBytes(System.IO.Path.Combine(folder, name), Chunk.Latin1.GetBytes(c.Source));
        }
    }

    // A crash while writing must not leave half a Quest.sct: write next to it, then replace.
    private static void WriteAtomically(string path, byte[] bytes)
    {
        string temp = path + ".tmp";
        File.WriteAllBytes(temp, bytes);
        if (File.Exists(path))
            File.Replace(temp, path, path + ".bak", ignoreMetadataErrors: true);
        else
            File.Move(temp, path);
    }
}

public sealed class ScriptCompileException(ScriptChunk chunk, string message) : Exception($"{chunk.FileName}: {message}")
{
    public ScriptChunk Chunk { get; } = chunk;
}
