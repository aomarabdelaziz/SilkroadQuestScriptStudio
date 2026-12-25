using QuestScript.Lua.Bytecode;
using QuestScript.Lua.Compiler;
using QuestScript.Lua.Syntax;
using QuestScript.Quests;
using QuestScript.Scripts;

namespace QuestScript.Tests;

internal static class QuestTests
{
    private static void Check(bool c, string what) => TestData.Check(c, what);

    private static string QuestPack(string folder)
    {
        string path = Path.Combine(folder, "Quest.sct");
        Check(File.Exists(path), "Quest.sct not found in " + folder);
        return path;
    }

    /// <summary>Every quest of Quest.sct and Event.sct read into the model and written again compiles to the same code.</summary>
    public static void ModelRoundTrip(string folder)
    {
        int quests = 0, typed = 0, raw = 0, noQuest = 0;
        var rawFunctions = new Dictionary<string, int>();
        foreach (string name in new[] { "Quest.sct", "Event.sct" })
        {
            string path = Path.Combine(folder, name);
            if (!File.Exists(path))
                continue;
            ScriptFile file = ScriptFile.Load(path);
            foreach (ScriptChunk chunk in file.Chunks)
            {
                Check(chunk.CanEdit, $"{chunk.FileName}: {chunk.DecompileError}");
                QuestDocument doc = QuestDocument.Parse(chunk.Source);
                if (doc.Quest == null)
                {
                    noQuest++;
                    continue;
                }
                quests++;
                foreach (QuestStatement s in doc.Quest.Statements)
                {
                    if (s is RawStatement r)
                    {
                        raw++;
                        string key = r.Statement is CallStat { Call.Function: NameExpr n } ? n.Name + "()" : r.ToLua().Split('=')[0].Trim();
                        rawFunctions[key] = rawFunctions.GetValueOrDefault(key) + 1;
                    }
                    else
                        typed++;
                }
                string regenerated = doc.Regenerate();
                Proto again = LuaCompiler.Compile(regenerated, chunk.ChunkName);
                string? diff = ProtoComparer.Difference(chunk.Original!, again, debugInfo: false);
                Check(diff == null, $"{name} {chunk.FileName}: the regenerated quest compiles differently: {diff}");
                Check(doc.Quest != null, $"{chunk.FileName}: the regenerated source lost its quest");
            }
        }
        Check(quests > 0, "no quests found");
        Console.WriteLine($"  {quests} quests ({noQuest} chunks without one), {typed} typed statements, {raw} raw");
        foreach ((string k, int n) in rawFunctions.OrderByDescending(p => p.Value).Take(8))
            Console.WriteLine($"    raw: {k} x{n}");
    }

    /// <summary>A quest made from the template compiles, reads back with every call typed, and keeps the mission count.</summary>
    public static void NewQuest()
    {
        QuestDefinition q = QuestTemplate.Create(new NewQuestOptions("QNO_TEST_1", "NPC_CH_SMITH", "MOB_CH_MANGNYANG") { KillCount = 7 });
        q.Add(CommandCatalog.Find("LuaSetCollectionItemMissionData")!);
        string source = QuestTemplate.Source(q);
        LuaCompiler.Compile(source, "@" + QuestTemplate.FileNameOf(q.CodeName));
        QuestDocument doc = QuestDocument.Parse(source);
        Check(doc.Quest != null, "the new quest is not found again");
        QuestDefinition back = doc.Quest!;
        Check(back.CodeName == "QNO_TEST_1" && back.Id?.CodeName == "QNO_TEST_1", "code name");
        Check(back.Statements.OfType<RawStatement>().All(r => r.Statement is AssignStat), "a call was not read as a command:\n" + source);
        Check(back.Missions.Count() == 2, "two missions");
        Check(back.First("LuaSetMissionDataSize")?.Values["count"] is NumberExpr { Value: 2 }, "mission count kept at 2:\n" + source);
        Check(back.Missions.Select(m => ((NumberExpr)m.Values["mission"]).Value).SequenceEqual([0d, 1d]), "missions numbered 0, 1");
        Check(source.Contains("QM_CONVERSATION = 1") && source.Contains("PAY_ITEM_METHOD_EXACT = 1"), "the constants the calls need");
        Check(back.First("LuaSetMissionData_EX")!.Values["count"] is NumberExpr { Value: 7 }, "kill count");

        back.Remove(back.Missions.First());
        Check(back.First("LuaSetMissionDataSize")?.Values["count"] is NumberExpr { Value: 1 }, "mission count after a removal");
    }

    /// <summary>
    /// Saving Quest.sct without changes writes the same bytes; changing one quest changes only that
    /// chunk; a quest added as source appears in the saved pack.
    /// </summary>
    public static void PackSave(string folder)
    {
        string path = QuestPack(folder);
        byte[] original = File.ReadAllBytes(path);
        ScriptFile file = ScriptFile.Load(path);
        Check(file.Combined && file.Chunks.Count > 1, "Quest.sct is a combined chunk");
        Check(file.Build(out _).AsSpan().SequenceEqual(original), "an unchanged pack is written byte for byte");

        ScriptChunk target = file.Chunks.First(c => QuestDocument.Parse(c.Source).Quest?.First("LuaSetAchievementLimit") != null);
        QuestDocument doc = QuestDocument.Parse(target.Source);
        doc.Quest!.First("LuaSetAchievementLimit")!.Values["limit"] = new NumberExpr(9);
        target.SetSource(doc.Regenerate());
        QuestDefinition added = QuestTemplate.Create(new NewQuestOptions("QNO_TEST_NEW", "NPC_CH_SMITH"));
        file.AddChunk(QuestTemplate.FileNameOf(added.CodeName), QuestTemplate.Source(added));

        string temp = Path.Combine(Path.GetTempPath(), "QuestScriptTests");
        Directory.CreateDirectory(temp);
        string saved = Path.Combine(temp, "Quest.sct");
        File.WriteAllBytes(saved, file.Build(out _));

        ScriptFile back = ScriptFile.Load(saved);
        ScriptFile before = ScriptFile.Load(path);
        Check(back.Chunks.Count == before.Chunks.Count + 1, "one chunk added");
        for (int i = 0; i < before.Chunks.Count; i++)
        {
            string? diff = ProtoComparer.Difference(before.Chunks[i].Original!, back.Chunks[i].Original!, debugInfo: true);
            if (before.Chunks[i].ChunkName == target.ChunkName)
                Check(diff != null, "the changed quest changed");
            else
                Check(diff == null, $"{before.Chunks[i].FileName} changed: {diff}");
        }
        QuestDocument changed = QuestDocument.Parse(back.Chunks.First(c => c.ChunkName == target.ChunkName).Source);
        Check(changed.Quest!.First("LuaSetAchievementLimit")!.Values["limit"] is NumberExpr { Value: 9 }, "the change is in the saved pack");
        Check(QuestDocument.Parse(back.Chunks[^1].Source).Quest?.CodeName == "QNO_TEST_NEW", "the new quest is in the saved pack");
        Directory.Delete(temp, true);
    }
}

internal static class ListTests
{
    private static void Check(bool c, string what) => TestData.Check(c, what);

    /// <summary>QuestList.sct lists every quest of Quest.sct; an entry added survives a regenerate and compiles; define.sct gives the constants.</summary>
    public static void QuestListAndDefines(string folder)
    {
        ScriptFile list = ScriptFile.Load(Path.Combine(folder, "QuestList.sct"));
        QuestListDocument doc = QuestListDocument.Parse(list.Chunks[0].Source);
        ScriptFile quests = ScriptFile.Load(Path.Combine(folder, "Quest.sct"));
        var functions = quests.Chunks.SelectMany(c => c.FunctionNames).ToHashSet();
        Check(doc.Entries.Count > 100, "entries read: " + doc.Entries.Count);
        int missing = doc.Entries.Count(e => !functions.Contains(e.FunctionName));
        Console.WriteLine($"    {doc.Entries.Count} listed, {missing} not in Quest.sct");

        int before = doc.Entries.Count;
        doc.Entries.Add(new QuestListEntry("SN_QNO_TEST_NEW.lua", "QNO_TEST_NEW"));
        string source = doc.Regenerate();
        LuaCompiler.Compile(source, list.Chunks[0].ChunkName);
        QuestListDocument back = QuestListDocument.Parse(source);
        Check(back.Entries.Count == before + 1 && back.Contains("QNO_TEST_NEW"), "the added entry");

        ScriptDefinitions defs = ScriptDefinitions.Load(Path.Combine(folder, "define.sct"));
        Check(defs.WithPrefix("QSC_").Contains("QSC_LEVEL") && defs.WithPrefix("MISSION_TYPE_").Count > 3, "define.sct constants");
        Console.WriteLine($"    define.sct: {defs.Constants.Count} constants");
    }
}
