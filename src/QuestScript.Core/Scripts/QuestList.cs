using QuestScript.Lua.Syntax;

namespace QuestScript.Scripts;

/// <summary>One LuaInsertQuest(TYPE_ID, "SN_QNO_X.lua", "QNO_X") of QuestList.sct / EventList.sct.</summary>
public sealed record QuestListEntry(string FileName, string FunctionName);

/// <summary>
/// The quest list: the server registers each quest from it (file name, set-up function name).
/// A quest added to Quest.sct is only loaded once it is listed here too.
/// </summary>
public sealed class QuestListDocument
{
    private readonly ChunkAst _ast;
    private readonly Block _body;      // the block holding the LuaInsertQuest calls
    private readonly Expr _typeArg;    // the first argument the existing calls use (TYPE_ID)

    public string Source { get; private set; }
    public List<QuestListEntry> Entries { get; } = [];

    private QuestListDocument(string source)
    {
        Source = source;
        _ast = Parser.Parse(source);
        _body = _ast.Body;
        _typeArg = new NameExpr("TYPE_ID");
        foreach (Block b in Blocks(_ast.Body))
        {
            var calls = b.Statements.Select(AsInsert).Where(c => c != null).ToList();
            if (calls.Count == 0)
                continue;
            _body = b;
            _typeArg = calls[0]!.Args[0];
            break;
        }
        foreach (Stat s in _body.Statements)
        {
            if (AsInsert(s) is CallExpr c && c.Args[1] is StringExpr file && c.Args[2] is StringExpr fn)
                Entries.Add(new QuestListEntry(file.Value, fn.Value));
        }
    }

    public static QuestListDocument Parse(string source) => new(source);

    public bool Contains(string functionName) => Entries.Any(e => e.FunctionName == functionName);

    /// <summary>The source with the entries written again (the other statements are kept).</summary>
    public string Regenerate()
    {
        int first = _body.Statements.FindIndex(s => AsInsert(s) != null);
        var statements = _body.Statements.Where(s => AsInsert(s) == null).ToList();
        if (first < 0)
            first = statements.Count;
        else
            first = Math.Min(first, statements.Count);
        statements.InsertRange(first, Entries.Select(e => (Stat)new CallStat(
            new CallExpr(new NameExpr("LuaInsertQuest"), [_typeArg, new StringExpr(e.FileName), new StringExpr(e.FunctionName)]))));
        _body.Statements.Clear();
        _body.Statements.AddRange(statements);
        Source = LuaWriter.Write(_ast);
        return Source;
    }

    private static CallExpr? AsInsert(Stat s) =>
        s is CallStat { Call: { Function: NameExpr { Name: "LuaInsertQuest" }, Args.Count: 3 } c } ? c : null;

    private static IEnumerable<Block> Blocks(Block b)
    {
        yield return b;
        foreach (Stat s in b.Statements)
        {
            if (s is FunctionStat f)
            {
                foreach (Block inner in Blocks(f.Function.Body))
                    yield return inner;
            }
        }
    }
}

/// <summary>The constants of define.sct (QSC_*, COUNTRY_*, MISSION_TYPE_* ...) for the dropdowns.</summary>
public sealed class ScriptDefinitions
{
    public static ScriptDefinitions Empty { get; } = new();

    /// <summary>Name → value, in the order define.sct assigns them.</summary>
    public Dictionary<string, double> Constants { get; } = new(StringComparer.Ordinal);

    public static ScriptDefinitions FromSource(string source)
    {
        var d = new ScriptDefinitions();
        Collect(Parser.Parse(source).Body, d);
        return d;
    }

    public static ScriptDefinitions Load(string path)
    {
        ScriptFile file = ScriptFile.Load(path);
        var d = new ScriptDefinitions();
        foreach (ScriptChunk c in file.Chunks)
        {
            if (c.CanEdit)
                Collect(Parser.Parse(c.Source).Body, d);
        }
        return d;
    }

    /// <summary>The constants starting with the prefix ("QSC_"), sorted by value.</summary>
    public IReadOnlyList<string> WithPrefix(string prefix) =>
        Constants.Where(p => p.Key.StartsWith(prefix, StringComparison.Ordinal)).OrderBy(p => p.Value).Select(p => p.Key).ToList();

    private static void Collect(Block b, ScriptDefinitions d)
    {
        foreach (Stat s in b.Statements)
        {
            switch (s)
            {
                case AssignStat a:
                    for (int i = 0; i < a.Targets.Count && i < a.Values.Count; i++)
                    {
                        if (a.Targets[i] is NameExpr n && Value(a.Values[i]) is double v)
                            d.Constants[n.Name] = v;
                    }
                    break;
                case LocalStat l:
                    for (int i = 0; i < l.Names.Count && i < l.Values.Count; i++)
                    {
                        if (Value(l.Values[i]) is double v)
                            d.Constants[l.Names[i]] = v;
                    }
                    break;
                case FunctionStat f:
                    Collect(f.Function.Body, d);
                    break;
                case DoStat x:
                    Collect(x.Body, d);
                    break;
            }
        }
    }

    private static double? Value(Expr e) => e switch
    {
        NumberExpr n => n.Value,
        UnaryExpr { Op: UnaryOp.Minus, Operand: NumberExpr n } => -n.Value,
        _ => null,
    };
}
