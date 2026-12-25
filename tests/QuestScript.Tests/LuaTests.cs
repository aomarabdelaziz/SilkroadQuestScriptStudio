using QuestScript.Lua.Bytecode;
using QuestScript.Lua.Compiler;
using QuestScript.Lua.Decompiler;
using QuestScript.Lua.Syntax;

namespace QuestScript.Tests;

internal static class TestData
{
    /// <summary>The game server's quest scripts: Final\Script\VIETNAM of the JmxVsro port, then the live server's (read only).</summary>
    public static string? FindScriptFolder()
    {
        string[] candidates =
        [
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "JmxVsro", "Final", "Script", "VIETNAM"),
            @"E:\Work\C# Programs\Advanced SRO Tools\JmxVsro\Final\Script\VIETNAM",
            @"D:\Silkroad\VSRO_TestIn\Script\VIETNAM",
        ];
        return candidates.Select(Path.GetFullPath).FirstOrDefault(Directory.Exists);
    }

    public static string[] Scripts(string folder)
    {
        if (!Directory.Exists(folder))
            throw new Exception($"script folder not found: '{folder}' (pass it as the first argument)");
        string[] files = Directory.GetFiles(folder, "*.sct");
        Array.Sort(files, StringComparer.OrdinalIgnoreCase);
        return files;
    }

    public static void Check(bool condition, string what)
    {
        if (!condition)
            throw new Exception(what);
    }
}

internal static class LuaTests
{
    private static void Check(bool c, string what) => TestData.Check(c, what);

    public static void ParserBasics()
    {
        ChunkAst chunk = Parser.Parse("""
            -- comment
            QUESTID = LuaGetQuestID("QNO_X")
            local a, b = 1, 'two\n'
            if a == 1 and not b or x < -2.5 then f(a) elseif y then g() else h[1] = {1, k = 2} end
            --[[ long
            comment ]] s = [[long
            string]]
            """);
        Check(chunk.Body.Statements.Count == 4, "four statements: " + chunk.Body.Statements.Count);
        Check(chunk.Body.Statements[0] is AssignStat { Line: 2 }, "assignment on line 2");
        var ifs = (IfStat)chunk.Body.Statements[2];
        Check(ifs.Clauses.Count == 2 && ifs.Else != null, "if / elseif / else");
        Check(ifs.Clauses[0].Condition is BinaryExpr { Op: BinaryOp.Or, Left: BinaryExpr { Op: BinaryOp.And } }, "and binds tighter than or");
        Check(((AssignStat)chunk.Body.Statements[3]).Values[0] is StringExpr { Value: "long\nstring" }, "long string");
        try
        {
            Parser.Parse("f(");
            Check(false, "syntax error expected");
        }
        catch (LuaSyntaxException e)
        {
            Check(e.Line == 1, "error line");
        }
    }

    public static void CompilerBasics()
    {
        // a = 1 + 2 folds to a constant; the call statement has C = 1
        Proto p = LuaCompiler.Compile("a = 1 + 2\nf(a, 'x')\n", "@t.lua");
        Check(p.Constants[0].Equals(LuaConstant.Of("a")) && p.Constants[1].Equals(LuaConstant.Of(3.0)), "constants a, 3: " + string.Join(",", p.Constants));
        Check(Instruction.Op(p.Code[0]) == OpCode.LoadK && Instruction.Op(p.Code[1]) == OpCode.SetGlobal, "LOADK, SETGLOBAL");
        uint call = p.Code.First(i => Instruction.Op(i) == OpCode.Call);
        Check(Instruction.B(call) == 3 && Instruction.C(call) == 1, "CALL 0 3 1");
        Check(p.LineInfo.SequenceEqual([1, 1, 2, 2, 2, 2, 2]), "line info " + string.Join(",", p.LineInfo));
        // if / elseif / else with comparisons
        Proto q = LuaCompiler.Compile("function F(a)\n if a == 1 then g() elseif a < 2 or a > 5 then h() else k() end\nend\n", "@t.lua");
        Check(q.Functions.Count == 1 && q.Functions[0].ParameterCount == 1, "one function, one parameter");
        Check(Instruction.Op(q.Functions[0].Code[0]) == OpCode.Eq && Instruction.A(q.Functions[0].Code[0]) == 0, "EQ 0 (inverted for the if)");
        // the chunk survives a dump and an undump
        byte[] bytes = Chunk.Write(q);
        Check(ProtoComparer.Difference(q, Chunk.Read(bytes), debugInfo: true) == null, "write / read");
    }

    public static void PrinterPrecedence()
    {
        string[] sources =
        [
            "x = a - (b - c)", "x = (a .. b) .. c", "x = a .. b .. c", "x = (a ^ b) ^ c", "x = a ^ b ^ c", "x = -a ^ b",
            "x = (-a) ^ b", "x = not (a == b)", "x = (a or b) and c", "x = a or b and c", "x = - -a", "x = #t + 1",
            "x = (f())", "x = a.b.c[d]:e(f)", "x = 'q\"\\\\\\n\\0001'", "x = -0", "x = 1e300 * 2.5", "x = (a + b) * c",
        ];
        foreach (string src in sources)
        {
            Proto a = LuaCompiler.Compile(src, "@t");
            string printed = LuaWriter.Write(Parser.Parse(src));
            Proto b = LuaCompiler.Compile(printed, "@t");
            string? diff = ProtoComparer.Difference(a, b);
            Check(diff == null, $"'{src}' printed as '{printed.Trim()}': {diff}");
        }
    }

    public static void ChunkRoundTrip(string folder)
    {
        foreach (string file in TestData.Scripts(folder))
        {
            byte[] data = File.ReadAllBytes(file);
            Proto p = Chunk.Read(data);
            byte[] again = Chunk.Write(p, Chunk.SizeTOf(data));
            Check(data.AsSpan().SequenceEqual(again), $"{Path.GetFileName(file)}: rewritten bytes differ");
        }
    }

    public static void DecompileRoundTrip(string folder)
    {
        int functions = 0, exactLines = 0;
        var failures = new List<string>();
        foreach (string file in TestData.Scripts(folder))
        {
            Proto main = Chunk.Read(File.ReadAllBytes(file));
            // a luac-combined file ("=(luac)") holds one chunk per source file; else the file is one chunk
            IEnumerable<Proto> chunks = main.Source == "=(luac)" ? main.Functions : [main];
            foreach (Proto chunk in chunks)
            {
                functions++;
                string name = chunk.Source ?? Path.GetFileName(file);
                string source;
                try
                {
                    source = LuaWriter.Write(LuaDecompiler.DecompileChunk(chunk), preserveLines: true);
                }
                catch (DecompileException e)
                {
                    failures.Add($"{name}: decompile: {e.Message}");
                    continue;
                }
                Proto again;
                try
                {
                    again = LuaCompiler.Compile(source, chunk.Source ?? "=?");
                }
                catch (Exception e) when (e is LuaSyntaxException or LuaCompileException)
                {
                    failures.Add($"{name}: recompile: {e.Message}");
                    continue;
                }
                string? diff = ProtoComparer.Difference(chunk, again);
                if (diff != null)
                {
                    failures.Add($"{name}: {diff}");
                    continue;
                }
                string? lineDiff = ProtoComparer.Difference(chunk, again, debugInfo: true);
                if (lineDiff == null)
                    exactLines++;
                else if (Environment.GetEnvironmentVariable("QS_LINES") != null)
                    Console.WriteLine($"    lines: {name}: {lineDiff}");
            }
        }
        Console.WriteLine($"    {functions} chunks, {functions - failures.Count} rebuilt to the same code, {exactLines} with the same line info too");
        foreach (string f in failures.Take(15))
            Console.WriteLine("    " + f);
        Check(failures.Count == 0, $"{failures.Count} chunks did not round-trip");
    }
}
