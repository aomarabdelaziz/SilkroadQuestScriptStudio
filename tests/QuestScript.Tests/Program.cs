using System.Diagnostics;
using QuestScript.Tests;

// The self-tests: dotnet run --project tests/QuestScript.Tests [script folder]
// The script folder defaults to the game server's Script\VIETNAM next to the JmxVsro port (read only).
if (args.Length >= 2 && args[0] == "--diag")
{
    Diagnostics.Run(args[1]);
    return 0;
}
if (args.Length >= 3 && args[0] == "--dump")
{
    foreach (QuestScript.Scripts.ScriptChunk c in QuestScript.Scripts.ScriptFile.Load(args[1]).Chunks.Where(c => c.FileName.Contains(args[2], StringComparison.OrdinalIgnoreCase)))
        Console.WriteLine($"== {c.FileName}\n{c.Source}");
    return 0;
}
if (args.Length >= 2 && args[0] == "--raw")
{
    Diagnostics.RawCalls(args[1]);
    return 0;
}
string scripts = args.Length > 0 ? args[0] : TestData.FindScriptFolder() ?? "";
var clock = Stopwatch.StartNew();
int failed = 0;
foreach ((string name, Action test) in new (string, Action)[]
{
    ("lexer and parser", LuaTests.ParserBasics),
    ("compiler: small chunks", LuaTests.CompilerBasics),
    ("printer: precedence round trip", LuaTests.PrinterPrecedence),
    ("chunks: read / write is byte exact", () => LuaTests.ChunkRoundTrip(scripts)),
    ("decompile + recompile every script function", () => LuaTests.DecompileRoundTrip(scripts)),
    ("quest model: parse / regenerate every quest", () => QuestTests.ModelRoundTrip(scripts)),
    ("quest model: new quest from the form", QuestTests.NewQuest),
    ("script pack: save keeps untouched quests", () => QuestTests.PackSave(scripts)),
    ("quest list and define.sct", () => ListTests.QuestListAndDefines(scripts)),
})
{
    try
    {
        Console.WriteLine($"- {name}");
        test();
        Console.WriteLine("  ok");
    }
    catch (Exception e)
    {
        failed++;
        Console.WriteLine($"  FAILED: {e.Message}");
        Console.WriteLine(e.StackTrace);
    }
}
Console.WriteLine(failed == 0 ? $"all passed ({clock.Elapsed.TotalSeconds:F1} s)" : $"{failed} failed");
return failed == 0 ? 0 : 1;
