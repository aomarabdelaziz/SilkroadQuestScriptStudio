using QuestScript.Lua.Syntax;

namespace QuestScript.Quests;

/// <summary>
/// The source of one script chunk (one quest file such as SN_QNO_AM_FERRY1_1.lua) and the quest
/// it defines. Edits of the quest go back into the source in place of the set-up function: the
/// other functions, comments and layout of the file stay as they were.
/// </summary>
public sealed class QuestDocument
{
    public string Source { get; private set; }
    public ChunkAst Ast { get; private set; }
    public QuestDefinition? Quest { get; private set; }
    /// <summary>The statement of the chunk that is the quest's set-up function.</summary>
    public FunctionStat? QuestFunction { get; private set; }

    private QuestDocument(string source, ChunkAst ast)
    {
        Source = source;
        Ast = ast;
        foreach (Stat s in ast.Body.Statements)
        {
            if (s is FunctionStat f && QuestDefinition.FromFunction(f) is QuestDefinition q)
            {
                Quest = q;
                QuestFunction = f;
                break;
            }
        }
    }

    /// <summary>Parses the source (a syntax error is a <see cref="LuaSyntaxException"/>).</summary>
    public static QuestDocument Parse(string source) => new(source, Parser.Parse(source));

    /// <summary>The names of the functions the chunk defines (the quest's handlers among them).</summary>
    public IEnumerable<string> FunctionNames =>
        Ast.Body.Statements.OfType<FunctionStat>().Select(f => string.Join(".", f.NamePath) + (f.Method != null ? ":" + f.Method : ""));

    /// <summary>The source with the quest's set-up function written again from <see cref="Quest"/>.</summary>
    public string Regenerate()
    {
        if (Quest == null || QuestFunction == null)
            return Source;
        string function = LuaWriter.Write(new Block([Quest.ToFunction()])).TrimEnd('\n');
        string[] lines = Source.Replace("\r\n", "\n").Split('\n');
        List<Stat> all = Ast.Body.Statements;
        int index = all.IndexOf(QuestFunction);
        bool sharesLine = (index > 0 && all[index - 1].EndLine >= QuestFunction.Line)
            || (index + 1 < all.Count && all[index + 1].Line <= QuestFunction.EndLine);
        string result;
        if (sharesLine || QuestFunction.Line < 1 || QuestFunction.EndLine > lines.Length)
        {
            var copy = new List<Stat>(all) { [index] = Quest.ToFunction() };
            result = LuaWriter.Write(new Block(copy));
        }
        else
        {
            var output = new List<string>(lines.Length);
            output.AddRange(lines.Take(QuestFunction.Line - 1));
            output.Add(function);
            output.AddRange(lines.Skip(QuestFunction.EndLine));
            result = string.Join("\n", output);
        }
        Reload(result);
        return result;
    }

    // The regenerated source becomes the document (the statement lines changed). The quest object
    // stays: an editor holds on to its statements.
    private void Reload(string source)
    {
        var again = new QuestDocument(source, Parser.Parse(source));
        Source = again.Source;
        Ast = again.Ast;
        QuestFunction = again.QuestFunction;
        Quest ??= again.Quest;
    }
}

/// <summary>What a new quest starts with.</summary>
public sealed record NewQuestOptions(string CodeName, string Npc, string Monster = "MOB_", int MinLevel = 1, int UpperLevel = 10)
{
    public double Exp { get; init; } = 100;
    public double Gold { get; init; } = 100;
    public int KillCount { get; init; } = 10;
}

public static class QuestTemplate
{
    /// <summary>The file name a quest's chunk has in Quest.sct: SN_ + code name + .lua.</summary>
    public static string FileNameOf(string codeName) => "SN_" + codeName + ".lua";

    /// <summary>A quest as the original ones are made: one NPC that gives and completes it, a kill mission, the menu texts, a reward.</summary>
    public static QuestDefinition Create(NewQuestOptions o)
    {
        var q = new QuestDefinition(o.CodeName);
        q.Statements.Add(new QuestIdStatement(o.CodeName));

        CallCommand start = q.Add(CommandCatalog.Find("LuaSetStartCodition")!);
        start.Groups["flags"] = [[new NameExpr("QSC_QUEST")], [new NameExpr("QSC_LEVEL")]];
        start.Values["upperLevel"] = new NumberExpr(o.UpperLevel);
        start.Values["minLevel"] = new NumberExpr(o.MinLevel);

        q.Add(CommandCatalog.Find("LuaSetStartMethod")!).Groups["npcs"] = [[new StringExpr(o.Npc)]];
        q.Add(CommandCatalog.Find("LuaInsertMissionOrCompleteNpc")!).Values["npc"] = new StringExpr(o.Npc);
        q.Add(CommandCatalog.Find("LuaQuestInsertNpc")!).Groups["npcs"] = [[new StringExpr(o.Npc)]];
        q.Add(CommandCatalog.Find("LuaSetAchievementLimit")!).Values["limit"] = new NumberExpr(1);

        CallCommand kill = q.Add(CommandCatalog.Find("LuaSetMissionData_EX")!);
        kill.Values["contents"] = new StringExpr($"SN_CON_{o.CodeName}_01");
        kill.Groups["monsters"] = [[new StringExpr(o.Monster)]];
        kill.Values["count"] = new NumberExpr(o.KillCount);

        CallCommand menu = q.Add(CommandCatalog.Find("InsertQuestMenuStringList")!);
        menu.Values["npc"] = new StringExpr(o.Npc);
        string talk = "SN_TALK_" + o.CodeName + "_";
        menu.Groups["texts"] =
        [
            [new StringExpr("BASIC_MENUSTRING_GREETING"), new StringExpr($"SN_{o.Npc}_QS")],
            [new StringExpr("BASIC_MENUSTRING_REQUEST_ACCEPT_QUEST"), new StringExpr(talk + "01")],
            [new StringExpr("BASIC_MENUSTRING_AT_ACCEPT"), new StringExpr(talk + "02")],
            [new StringExpr("BASIC_MENUSTRING_AT_DENY"), new StringExpr(talk + "03")],
            [new StringExpr("BASIC_MENUSTRING_NOT_ACHIEVED"), new StringExpr(talk + "04")],
            [new StringExpr("BASIC_MENUSTRING_ACHIEVED"), new StringExpr(talk + "05")],
            [new StringExpr("BASIC_MENUSTRING_ACHIEVED_NOW"), new StringExpr(talk + "06")],
        ];

        q.Add(CommandCatalog.Find("LuaSetMissionCompleteNum")!);
        CallCommand reward = q.Add(CommandCatalog.Find("LuaSetAchievedItem")!);
        reward.Groups["items"] = [];
        reward.Values["exp"] = new NumberExpr(o.Exp);
        reward.Values["gold"] = new NumberExpr(o.Gold);
        reward.Extra.AddRange([new NumberExpr(0), new NumberExpr(0)]);
        q.Add(CommandCatalog.Find("LuaSetAchievedSkillPont")!);
        return q;
    }

    /// <summary>The source of a new quest file.</summary>
    public static string Source(QuestDefinition q) => LuaWriter.Write(new Block([q.ToFunction()]));
}
