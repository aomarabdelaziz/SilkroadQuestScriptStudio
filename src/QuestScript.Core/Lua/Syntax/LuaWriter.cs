using System.Globalization;
using System.Text;

namespace QuestScript.Lua.Syntax;

/// <summary>
/// Writes a syntax tree as Lua source. With <see cref="PreserveLines"/> the statements (and the
/// arguments of calls) go to the source lines recorded in the tree where that is possible, so the
/// compiled source keeps the line information of the original; otherwise one statement a line.
/// </summary>
public sealed class LuaWriter
{
    private readonly StringBuilder _sb = new();
    private int _line = 1;
    private int _indent;
    private bool _lineStart = true;

    public bool PreserveLines { get; init; }
    public string Indent { get; init; } = "\t";

    public static string Write(ChunkAst chunk, bool preserveLines = false)
    {
        var w = new LuaWriter { PreserveLines = preserveLines };
        w.Block(chunk.Body);
        w.NewLine();
        return w._sb.ToString();
    }

    public static string Write(Block block, bool preserveLines = false)
    {
        var w = new LuaWriter { PreserveLines = preserveLines };
        w.Block(block);
        w.NewLine();
        return w._sb.ToString();
    }

    public static string WriteExpression(Expr e)
    {
        var w = new LuaWriter();
        w.Expression(e, 0);
        return w._sb.ToString();
    }

    // ------------------------------------------------------------ layout

    private void NewLine()
    {
        if (_lineStart && _sb.Length == 0)
            return;
        _sb.Append('\n');
        _line++;
        _lineStart = true;
    }

    /// <summary>Starts a statement on the wanted line (or the next one).</summary>
    private void StartStatement(int wantedLine)
    {
        if (PreserveLines && wantedLine > _line)
        {
            while (_line < wantedLine)
            {
                _sb.Append('\n');
                _line++;
            }
            _lineStart = true;
        }
        else if (!_lineStart)
        {
            if (PreserveLines && wantedLine == _line)
            {
                _sb.Append(' ');
                return;
            }
            NewLine();
        }
        if (_lineStart)
        {
            for (int i = 0; i < _indent; i++)
                _sb.Append(Indent);
            _lineStart = false;
        }
    }

    /// <summary>Moves to the wanted line inside a statement (continuation lines are indented once more).</summary>
    private void MoveTo(int wantedLine)
    {
        if (!PreserveLines || wantedLine <= _line)
            return;
        while (_line < wantedLine)
        {
            _sb.Append('\n');
            _line++;
        }
        for (int i = 0; i <= _indent; i++)
            _sb.Append(Indent);
        _lineStart = false;
    }

    private void W(string s) => _sb.Append(s);

    // ------------------------------------------------------------ statements

    private void Block(Block b)
    {
        foreach (Stat s in b.Statements)
            Statement(s);
    }

    private void Body(Block b)
    {
        _indent++;
        Block(b);
        _indent--;
    }

    private void EndKeyword(string keyword, int line)
    {
        StartStatement(line);
        W(keyword);
    }

    private void Statement(Stat s)
    {
        StartStatement(s.Line);
        switch (s)
        {
            case LocalStat l:
                W("local ");
                W(string.Join(", ", l.Names));
                if (l.Values.Count > 0)
                {
                    W(" = ");
                    ExpressionList(l.Values);
                }
                break;
            case AssignStat a:
                for (int i = 0; i < a.Targets.Count; i++)
                {
                    if (i > 0)
                        W(", ");
                    Expression(a.Targets[i], 0);
                }
                W(" = ");
                ExpressionList(a.Values);
                break;
            case CallStat c:
                Expression(c.Call, 0);
                break;
            case DoStat d:
                W("do");
                Body(d.Body);
                EndKeyword("end", d.EndLine);
                break;
            case WhileStat w:
                W("while ");
                Expression(w.Condition, 0);
                W(" do");
                Body(w.Body);
                EndKeyword("end", w.EndLine);
                break;
            case RepeatStat r:
                W("repeat");
                Body(r.Body);
                EndKeyword("until ", r.UntilLine);
                Expression(r.Condition, 0);
                break;
            case IfStat i:
                for (int k = 0; k < i.Clauses.Count; k++)
                {
                    IfClause clause = i.Clauses[k];
                    if (k > 0)
                        StartStatement(clause.Line);
                    W(k == 0 ? "if " : "elseif ");
                    Expression(clause.Condition, 0);
                    W(" then");
                    Body(clause.Body);
                }
                if (i.Else != null)
                {
                    EndKeyword("else", 0);
                    Body(i.Else);
                }
                EndKeyword("end", i.EndLine > i.Line ? i.EndLine : 0);
                break;
            case NumericForStat nf:
                W($"for {nf.Variable} = ");
                Expression(nf.Start, 0);
                W(", ");
                Expression(nf.Limit, 0);
                if (nf.Step != null)
                {
                    W(", ");
                    Expression(nf.Step, 0);
                }
                W(" do");
                Body(nf.Body);
                EndKeyword("end", nf.EndLine);
                break;
            case GenericForStat gf:
                W($"for {string.Join(", ", gf.Names)} in ");
                ExpressionList(gf.Values);
                W(" do");
                Body(gf.Body);
                EndKeyword("end", gf.EndLine);
                break;
            case FunctionStat f:
                W("function ");
                W(string.Join(".", f.NamePath));
                if (f.Method != null)
                    W(":" + f.Method);
                FunctionBody(f.Function);
                break;
            case LocalFunctionStat lf:
                W("local function " + lf.Name);
                FunctionBody(lf.Function);
                break;
            case ReturnStat r:
                W("return");
                if (r.Values.Count > 0)
                {
                    W(" ");
                    ExpressionList(r.Values);
                }
                break;
            case BreakStat:
                W("break");
                break;
            default:
                throw new ArgumentException("unknown statement " + s.GetType().Name);
        }
    }

    private void FunctionBody(FunctionBody f)
    {
        W("(");
        var ps = new List<string>(f.Parameters);
        if (f.IsVararg)
            ps.Add("...");
        W(string.Join(", ", ps));
        W(")");
        Body(f.Body);
        EndKeyword("end", f.EndLine);
    }

    // ------------------------------------------------------------ expressions

    private void ExpressionList(List<Expr> list)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (i > 0)
                W(", ");
            MoveTo(list[i].Line);
            Expression(list[i], 0);
        }
    }

    private static int LeftPriority(BinaryOp op) => op switch
    {
        BinaryOp.Or => 1,
        BinaryOp.And => 2,
        BinaryOp.Eq or BinaryOp.Ne or BinaryOp.Lt or BinaryOp.Le or BinaryOp.Gt or BinaryOp.Ge => 3,
        BinaryOp.Concat => 5,
        BinaryOp.Add or BinaryOp.Sub => 6,
        BinaryOp.Mul or BinaryOp.Div or BinaryOp.Mod => 7,
        _ => 10, // Pow
    };

    private static int RightPriority(BinaryOp op) => op switch
    {
        BinaryOp.Concat => 4,
        BinaryOp.Pow => 9,
        _ => LeftPriority(op),
    };

    private static string Spell(BinaryOp op) => op switch
    {
        BinaryOp.Add => "+", BinaryOp.Sub => "-", BinaryOp.Mul => "*", BinaryOp.Div => "/", BinaryOp.Mod => "%",
        BinaryOp.Pow => "^", BinaryOp.Concat => "..", BinaryOp.Eq => "==", BinaryOp.Ne => "~=", BinaryOp.Lt => "<",
        BinaryOp.Le => "<=", BinaryOp.Gt => ">", BinaryOp.Ge => ">=", BinaryOp.And => "and", _ => "or",
    };

    private void Expression(Expr e, int limit)
    {
        switch (e)
        {
            case BinaryExpr b:
                Operand(b.Left, b.Op, isLeft: true);
                W(" " + Spell(b.Op) + " ");
                Operand(b.Right, b.Op, isLeft: false);
                break;
            case UnaryExpr u:
                W(u.Op switch { UnaryOp.Minus => "-", UnaryOp.Not => "not ", _ => "#" });
                // "- -x" must not become "--x" (a comment)
                if (u.Op == UnaryOp.Minus && u.Operand is UnaryExpr { Op: UnaryOp.Minus })
                    W(" ");
                if (u.Operand is BinaryExpr)
                {
                    W("(");
                    Expression(u.Operand, 0);
                    W(")");
                }
                else
                {
                    Expression(u.Operand, Parser.UnaryPriority);
                }
                break;
            default:
                Simple(e);
                break;
        }
    }

    // As subexpr reads them: a left operand "x op2 y" stays one operand of op when op2's right
    // priority is not below op's left one (else y would take op); a right operand, read by
    // subexpr(right(op)), when its operator's left priority is above op's right one. A unary
    // operator reads its operand at priority 8: only '^' binds tighter.
    private void Operand(Expr operand, BinaryOp op, bool isLeft)
    {
        bool parens = operand switch
        {
            BinaryExpr ob => isLeft ? RightPriority(ob.Op) < LeftPriority(op) : LeftPriority(ob.Op) <= RightPriority(op),
            UnaryExpr => isLeft && LeftPriority(op) > Parser.UnaryPriority,
            _ => false,
        };
        if (parens)
        {
            W("(");
            Expression(operand, 0);
            W(")");
        }
        else
        {
            Expression(operand, 0);
        }
    }

    private void Simple(Expr e)
    {
        switch (e)
        {
            case NilExpr:
                W("nil");
                break;
            case TrueExpr:
                W("true");
                break;
            case FalseExpr:
                W("false");
                break;
            case VarargExpr:
                W("...");
                break;
            case NumberExpr n:
                W(Number(n.Value));
                break;
            case StringExpr s:
                W(Quote(s.Value));
                break;
            case NameExpr n:
                W(n.Name);
                break;
            case IndexExpr ix:
                Prefix(ix.Object);
                if (ix.IsDot && ix.Key is StringExpr k)
                {
                    W("." + k.Value);
                }
                else
                {
                    W("[");
                    Expression(ix.Key, 0);
                    W("]");
                }
                break;
            case CallExpr c:
                Prefix(c.Function);
                if (c.Method != null)
                    W(":" + c.Method);
                W("(");
                ExpressionList(c.Args);
                W(")");
                break;
            case ParenExpr p:
                W("(");
                Expression(p.Inner, 0);
                W(")");
                break;
            case FunctionExpr f:
                W("function");
                FunctionBody(f.Body);
                break;
            case TableExpr t:
                W("{");
                for (int i = 0; i < t.Fields.Count; i++)
                {
                    if (i > 0)
                        W(", ");
                    TableField field = t.Fields[i];
                    if (field.Key != null)
                    {
                        if (field.KeyIsName && field.Key is StringExpr ks)
                        {
                            W(ks.Value + " = ");
                        }
                        else
                        {
                            W("[");
                            Expression(field.Key, 0);
                            W("] = ");
                        }
                    }
                    Expression(field.Value, 0);
                }
                W("}");
                break;
            default:
                throw new ArgumentException("unknown expression " + e.GetType().Name);
        }
    }

    // The object of an index or call must be a prefix expression (a name, an index, a call or (e)).
    private void Prefix(Expr e)
    {
        if (e is NameExpr or IndexExpr or CallExpr or ParenExpr)
        {
            Simple(e);
            return;
        }
        W("(");
        Expression(e, 0);
        W(")");
    }

    public static string Number(double d)
    {
        if (double.IsPositiveInfinity(d))
            return "1e309";
        if (double.IsNegativeInfinity(d))
            return "-1e309";
        if (d == Math.Floor(d) && Math.Abs(d) < 1e15)
            return d.ToString("0", CultureInfo.InvariantCulture);
        return d.ToString("R", CultureInfo.InvariantCulture);
    }

    public static string Quote(string s)
    {
        var sb = new StringBuilder(s.Length + 2);
        sb.Append('"');
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '\a': sb.Append("\\a"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case '\v': sb.Append("\\v"); break;
                default:
                    if (c < 32 || c == 127)
                    {
                        // \ddd; three digits when a digit follows, so it is not read as part of it
                        bool digitNext = i + 1 < s.Length && char.IsAsciiDigit(s[i + 1]);
                        sb.Append('\\').Append(digitNext ? ((int)c).ToString("000", CultureInfo.InvariantCulture) : ((int)c).ToString(CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        sb.Append(c);
                    }
                    break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }
}
