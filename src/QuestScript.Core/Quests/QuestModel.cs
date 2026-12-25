using QuestScript.Lua.Syntax;

namespace QuestScript.Quests;

/// <summary>A statement of a quest's set-up function.</summary>
public abstract class QuestStatement
{
    public abstract Stat ToStat();

    /// <summary>Where the statement goes among the others (the catalog order).</summary>
    public abstract int Order { get; }

    public abstract CommandCategory Category { get; }

    /// <summary>The statement as one line of Lua.</summary>
    public string ToLua() => LuaWriter.Write(new Block([ToStat()])).Trim();
}

/// <summary><c>QUESTID = LuaGetQuestID("CODE_NAME")</c>.</summary>
public sealed class QuestIdStatement(string codeName) : QuestStatement
{
    public string CodeName { get; set; } = codeName;
    public override int Order => CommandCatalog.IdentityOrder;
    public override CommandCategory Category => CommandCategory.Identity;

    public override Stat ToStat() => new AssignStat
    {
        Targets = [new NameExpr("QUESTID")],
        Values = [new CallExpr(new NameExpr("LuaGetQuestID"), [new StringExpr(CodeName)])],
    };

    public static QuestIdStatement? TryParse(Stat s) =>
        s is AssignStat { Targets: [NameExpr { Name: "QUESTID" }], Values: [CallExpr { Function: NameExpr { Name: "LuaGetQuestID" }, Method: null, Args: [StringExpr name] }] }
            ? new QuestIdStatement(name.Value)
            : null;
}

/// <summary>Any other statement, kept as it is (shown as Lua).</summary>
public sealed class RawStatement(Stat statement, int order) : QuestStatement
{
    public Stat Statement { get; set; } = statement;
    private readonly int _order = order;
    public override int Order => _order;
    public override CommandCategory Category => CommandCategory.Other;
    public override Stat ToStat() => Statement;

    /// <summary>Parses one statement of Lua (a syntax error is a <see cref="LuaSyntaxException"/>).</summary>
    public static Stat ParseStatement(string lua)
    {
        ChunkAst chunk = Parser.Parse(lua);
        if (chunk.Body.Statements.Count != 1)
            throw new LuaSyntaxException("one statement expected", 1);
        return chunk.Body.Statements[0];
    }
}

/// <summary>A call of a catalog function with its arguments as named values and rows.</summary>
public sealed class CallCommand : QuestStatement
{
    public CommandSpec Spec { get; }
    /// <summary>The scalar arguments by parameter key.</summary>
    public Dictionary<string, Expr> Values { get; } = new(StringComparer.Ordinal);
    /// <summary>The rows of the group parameters by key.</summary>
    public Dictionary<string, List<Expr[]>> Groups { get; } = new(StringComparer.Ordinal);
    /// <summary>Arguments past the parameters the server reads (kept as they were).</summary>
    public List<Expr> Extra { get; } = [];

    public CallCommand(CommandSpec spec) => Spec = spec;

    public override int Order => Spec.Order;
    public override CommandCategory Category => Spec.Category;

    /// <summary>A new call with the parameters' default values (one row in each group).</summary>
    public static CallCommand CreateDefault(CommandSpec spec)
    {
        var c = new CallCommand(spec);
        foreach (ParamSpec p in spec.Params)
        {
            switch (p.Kind)
            {
                case ParamKind.Count:
                    break;
                case ParamKind.Group:
                    c.Groups[p.Key] = [p.Columns.Select(col => Parser.ParseExpression(col.Default)).ToArray()];
                    break;
                default:
                    c.Values[p.Key] = Parser.ParseExpression(p.Default);
                    break;
            }
        }
        return c;
    }

    /// <summary>The call statement as this command, or null when its arguments do not fit the spec.</summary>
    public static CallCommand? TryParse(Stat s)
    {
        if (s is not CallStat { Call: { Function: NameExpr fn, Method: null, Style: CallStyle.Parens } call })
            return null;
        CommandSpec? spec = CommandCatalog.Find(fn.Name);
        if (spec == null)
            return null;
        var c = new CallCommand(spec);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        int at = 0;
        List<Expr> args = call.Args;
        foreach (ParamSpec p in spec.Params)
        {
            switch (p.Kind)
            {
                case ParamKind.Count:
                    if (at >= args.Count || !IsCount(args[at], out int n))
                        return null;
                    counts[p.CountOf!] = n;
                    at++;
                    break;
                case ParamKind.Group:
                    {
                        if (!counts.TryGetValue(p.Key, out int rows))
                            return null;
                        var list = new List<Expr[]>();
                        for (int r = 0; r < rows; r++)
                        {
                            var row = new Expr[p.Columns.Length];
                            for (int k = 0; k < row.Length; k++)
                            {
                                if (at >= args.Count || !Fits(p.Columns[k], args[at]))
                                    return null;
                                row[k] = args[at++];
                            }
                            list.Add(row);
                        }
                        c.Groups[p.Key] = list;
                        break;
                    }
                default:
                    if (at >= args.Count || !Fits(p, args[at]))
                        return null;
                    c.Values[p.Key] = args[at++];
                    break;
            }
        }
        for (; at < args.Count; at++)
            c.Extra.Add(args[at]);
        return c;
    }

    private static bool IsCount(Expr e, out int n)
    {
        n = 0;
        if (e is not NumberExpr { Value: var d } || d < 0 || d > 10000 || d != Math.Floor(d))
            return false;
        n = (int)d;
        return true;
    }

    /// <summary>The argument is of the kind the parameter takes (else the call stays raw Lua).</summary>
    public static bool Fits(ParamSpec p, Expr e) => p.Kind switch
    {
        ParamKind.Text => e is StringExpr,
        ParamKind.QuestId => e is NameExpr,
        ParamKind.Number or ParamKind.Constant => IsNumberOrName(e),
        _ => false,
    };

    public static bool IsNumberOrName(Expr e) =>
        e is NumberExpr or NameExpr || e is UnaryExpr { Op: UnaryOp.Minus, Operand: NumberExpr };

    public override Stat ToStat()
    {
        var args = new List<Expr>();
        foreach (ParamSpec p in Spec.Params)
        {
            switch (p.Kind)
            {
                case ParamKind.Count:
                    args.Add(new NumberExpr(Groups.TryGetValue(p.CountOf!, out List<Expr[]>? rows) ? rows.Count : 0));
                    break;
                case ParamKind.Group:
                    if (Groups.TryGetValue(p.Key, out List<Expr[]>? list))
                    {
                        foreach (Expr[] row in list)
                            args.AddRange(row);
                    }
                    break;
                default:
                    args.Add(Values.TryGetValue(p.Key, out Expr? v) ? v : Parser.ParseExpression(p.Default));
                    break;
            }
        }
        args.AddRange(Extra);
        return new CallStat(new CallExpr(new NameExpr(Spec.Function), args));
    }

    public List<Expr[]> Rows(string key)
    {
        if (!Groups.TryGetValue(key, out List<Expr[]>? rows))
            Groups[key] = rows = [];
        return rows;
    }

    /// <summary>The text of a value for the editor: a string without quotes, else Lua.</summary>
    public static string Show(Expr e) => e is StringExpr s ? s.Value : LuaWriter.WriteExpression(e);

    /// <summary>The value the editor's text stands for in a parameter of this kind.</summary>
    public static Expr Read(ParamSpec p, string text)
    {
        if (p.Kind == ParamKind.Text)
            return new StringExpr(text);
        string t = text.Trim();
        if (t.Length == 0)
            t = "0";
        Expr e;
        try
        {
            e = Parser.ParseExpression(t);
        }
        catch (LuaSyntaxException)
        {
            throw new FormatException($"'{text}' is no number or name");
        }
        if (!IsNumberOrName(e))
            throw new FormatException($"'{text}' is no number or name");
        return e;
    }
}

/// <summary>
/// A quest: its set-up function (the one that sets QUESTID with LuaGetQuestID) as statements the
/// form edits. Calls that fit the catalog are commands, the rest stays Lua.
/// </summary>
public sealed class QuestDefinition
{
    public string CodeName { get; set; }
    public List<QuestStatement> Statements { get; } = [];

    public QuestDefinition(string codeName) => CodeName = codeName;

    public static QuestDefinition? FromFunction(FunctionStat f)
    {
        if (f.NamePath.Count != 1 || f.Method != null || f.Function.Parameters.Count != 0)
            return null;
        if (!f.Function.Body.Statements.Any(s => QuestIdStatement.TryParse(s) != null))
            return null;
        var q = new QuestDefinition(f.NamePath[0]);
        int lastOrder = 0;
        foreach (Stat s in f.Function.Body.Statements)
        {
            QuestStatement qs = (QuestStatement?)QuestIdStatement.TryParse(s) ?? (QuestStatement?)CallCommand.TryParse(s) ?? new RawStatement(s, lastOrder);
            lastOrder = qs.Order;
            q.Statements.Add(qs);
        }
        return q;
    }

    public FunctionStat ToFunction() => new()
    {
        NamePath = [CodeName],
        Function = new FunctionBody { Body = new Block(Statements.Select(s => s.ToStat())) },
    };

    public QuestIdStatement? Id => Statements.OfType<QuestIdStatement>().FirstOrDefault();

    public IEnumerable<CallCommand> Commands(string function) =>
        Statements.OfType<CallCommand>().Where(c => c.Spec.Function == function);

    public CallCommand? First(string function) => Commands(function).FirstOrDefault();

    public IEnumerable<CallCommand> Missions =>
        Statements.OfType<CallCommand>().Where(c => c.Spec.Category == CommandCategory.Missions && c.Spec.Function != "LuaSetMissionDataSize");

    /// <summary>Renames the quest: the function and its LuaGetQuestID.</summary>
    public void Rename(string codeName)
    {
        CodeName = codeName;
        if (Id is QuestIdStatement id)
            id.CodeName = codeName;
    }

    /// <summary>Adds a statement after the last one of its order or before (the original quests' order).</summary>
    public void Insert(QuestStatement s)
    {
        int at = Statements.Count;
        for (int i = Statements.Count - 1; i >= 0; i--)
        {
            if (Statements[i].Order <= s.Order)
            {
                at = i + 1;
                break;
            }
            at = i;
        }
        Statements.Insert(at, s);
    }

    /// <summary>A new command of the spec with its default values, in its place.</summary>
    public CallCommand Add(CommandSpec spec)
    {
        CallCommand c = CallCommand.CreateDefault(spec);
        if (spec.Category == CommandCategory.Missions && spec.Function != "LuaSetMissionDataSize")
            c.Values["mission"] = new NumberExpr(Missions.Count());
        if (spec.Function == "LuaSetStartMethod" && !Statements.OfType<RawStatement>().Any(r => AssignsGlobal(r, "QM_CONVERSATION")))
            Insert(new RawStatement(Assign("QM_CONVERSATION", 1), spec.Order));
        if (spec.Function == "LuaSetAchievedItem" && !Statements.OfType<RawStatement>().Any(r => AssignsGlobal(r, "PAY_ITEM_METHOD_EXACT")))
            Insert(new RawStatement(Assign("PAY_ITEM_METHOD_EXACT", 1), spec.Order));
        Insert(c);
        SyncMissions();
        return c;
    }

    public void Remove(QuestStatement s)
    {
        Statements.Remove(s);
        SyncMissions();
    }

    /// <summary>Numbers the missions 0, 1 ... and keeps LuaSetMissionDataSize at their count.</summary>
    public void SyncMissions()
    {
        int index = 0;
        foreach (CallCommand m in Missions)
            m.Values["mission"] = new NumberExpr(index++);
        CallCommand? size = First("LuaSetMissionDataSize");
        if (size != null)
            size.Values["count"] = new NumberExpr(index);
        else if (index > 0)
        {
            CallCommand s = CallCommand.CreateDefault(CommandCatalog.Find("LuaSetMissionDataSize")!);
            s.Values["count"] = new NumberExpr(index);
            Insert(s);
        }
    }

    private static bool AssignsGlobal(RawStatement r, string name) =>
        r.Statement is AssignStat { Targets: [NameExpr n] } && n.Name == name;

    internal static AssignStat Assign(string name, double value) =>
        new() { Targets = [new NameExpr(name)], Values = [new NumberExpr(value)] };
}
