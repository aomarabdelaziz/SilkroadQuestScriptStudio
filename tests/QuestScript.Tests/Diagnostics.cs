using QuestScript.Lua.Bytecode;
using QuestScript.Lua.Decompiler;
using QuestScript.Lua.Syntax;

namespace QuestScript.Tests;

// --diag <file.sct>: decompiles every function of the file on its own and prints the source or the error.
internal static class Diagnostics
{
    public static void Run(string file)
    {
        Proto main = Chunk.Read(File.ReadAllBytes(file));
        Walk(main, "main");
    }

    private static void Walk(Proto p, string path)
    {
        try
        {
            FunctionBody body = LuaDecompiler.DecompileFunction(p);
            Console.WriteLine($"== {path}: ok");
        }
        catch (DecompileException e)
        {
            Console.WriteLine($"== {path}: {e.Message}");
            Console.WriteLine(Disassembler.List(p));
        }
        for (int i = 0; i < p.Functions.Count; i++)
            Walk(p.Functions[i], $"{path}.{i}");
    }

    // --raw <file.sct>: the calls of the quests that the model keeps as raw Lua.
    public static void RawCalls(string file)
    {
        foreach (Scripts.ScriptChunk c in Scripts.ScriptFile.Load(file).Chunks)
        {
            Quests.QuestDefinition? q = Quests.QuestDocument.Parse(c.Source).Quest;
            if (q == null)
                continue;
            foreach (Quests.RawStatement r in q.Statements.OfType<Quests.RawStatement>().Where(r => r.Statement is CallStat))
                Console.WriteLine($"{c.FileName}: {r.ToLua()}");
        }
    }
}
