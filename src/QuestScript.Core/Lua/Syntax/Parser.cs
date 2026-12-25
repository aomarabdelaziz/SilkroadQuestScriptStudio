namespace QuestScript.Lua.Syntax;

/// <summary>
/// The Lua 5.1 grammar (lparser.c) into a <see cref="ChunkAst"/>, with the token lines the
/// compiler needs. Errors are <see cref="LuaSyntaxException"/> with Lua's wording.
/// </summary>
public sealed class Parser
{
    private readonly Lexer _lex;
    private Token _t;
    private Token? _ahead;
    private int _lastLine = 1;

    private Parser(string source)
    {
        _lex = new Lexer(source);
        Next();
    }

    public static ChunkAst Parse(string source)
    {
        var p = new Parser(source);
        Block body = p.Chunk();
        p.Check(TokenKind.Eos);
        return new ChunkAst { Body = body, LastLine = p._lastLine };
    }

    /// <summary>Parses one expression (the whole text must be the expression).</summary>
    public static Expr ParseExpression(string source)
    {
        var p = new Parser(source);
        Expr e = p.Expression();
        p.Check(TokenKind.Eos);
        return e;
    }

    // ------------------------------------------------------------ tokens

    private void Next()
    {
        _lastLine = _t.Line == 0 ? 1 : _t.Line;
        if (_ahead is Token a)
        {
            _t = a;
            _ahead = null;
        }
        else
        {
            _t = _lex.Next();
        }
    }

    private Token Lookahead()
    {
        _ahead ??= _lex.Next();
        return _ahead.Value;
    }

    private bool TestNext(TokenKind k)
    {
        if (_t.Kind != k)
            return false;
        Next();
        return true;
    }

    private void Check(TokenKind k)
    {
        if (_t.Kind != k)
            throw Error($"'{Spell(k)}' expected");
    }

    private void CheckNext(TokenKind k)
    {
        Check(k);
        Next();
    }

    private void CheckMatch(TokenKind what, TokenKind who, int where)
    {
        if (TestNext(what))
            return;
        if (where == _t.Line)
            throw Error($"'{Spell(what)}' expected");
        throw Error($"'{Spell(what)}' expected (to close '{Spell(who)}' at line {where})");
    }

    private string CheckName()
    {
        Check(TokenKind.Name);
        string name = _t.Text!;
        Next();
        return name;
    }

    private LuaSyntaxException Error(string message) => new($"{message} near {Near()}", _t.Line);

    private string Near() => _t.Kind switch
    {
        TokenKind.Eos => "<eof>",
        TokenKind.Name or TokenKind.String or TokenKind.Number => $"'{_t.Text}'",
        _ => $"'{Spell(_t.Kind)}'",
    };

    public static string Spell(TokenKind k) => k switch
    {
        <= TokenKind.While => k.ToString().ToLowerInvariant(),
        TokenKind.Concat => "..", TokenKind.Dots => "...", TokenKind.Eq => "==", TokenKind.Ge => ">=",
        TokenKind.Le => "<=", TokenKind.Ne => "~=", TokenKind.Number => "<number>", TokenKind.Name => "<name>",
        TokenKind.String => "<string>", TokenKind.Eos => "<eof>", TokenKind.Plus => "+", TokenKind.Minus => "-",
        TokenKind.Star => "*", TokenKind.Slash => "/", TokenKind.Percent => "%", TokenKind.Caret => "^",
        TokenKind.Hash => "#", TokenKind.Lt => "<", TokenKind.Gt => ">", TokenKind.Assign => "=",
        TokenKind.LParen => "(", TokenKind.RParen => ")", TokenKind.LBrace => "{", TokenKind.RBrace => "}",
        TokenKind.LBracket => "[", TokenKind.RBracket => "]", TokenKind.Semicolon => ";", TokenKind.Colon => ":",
        TokenKind.Comma => ",", TokenKind.Dot => ".", _ => k.ToString(),
    };

    // ------------------------------------------------------------ statements

    private bool BlockFollow() => _t.Kind is TokenKind.Else or TokenKind.ElseIf or TokenKind.End or TokenKind.Until or TokenKind.Eos;

    private Block Chunk()
    {
        var block = new Block();
        bool last = false;
        while (!last && !BlockFollow())
        {
            Stat s = Statement();
            last = s is ReturnStat or BreakStat;
            block.Statements.Add(s);
            TestNext(TokenKind.Semicolon);
        }
        return block;
    }

    private Stat Statement()
    {
        int line = _t.Line;
        Stat s;
        switch (_t.Kind)
        {
            case TokenKind.If:
                s = IfStatement(line);
                break;
            case TokenKind.While:
                {
                    Next();
                    Expr cond = Expression();
                    int doLine = _t.Line;
                    CheckNext(TokenKind.Do);
                    Block body = Chunk();
                    CheckMatch(TokenKind.End, TokenKind.While, line);
                    s = new WhileStat { Condition = cond, Body = body, DoLine = doLine };
                    break;
                }
            case TokenKind.Do:
                {
                    Next();
                    Block body = Chunk();
                    CheckMatch(TokenKind.End, TokenKind.Do, line);
                    s = new DoStat { Body = body };
                    break;
                }
            case TokenKind.For:
                s = ForStatement(line);
                break;
            case TokenKind.Repeat:
                {
                    Next();
                    Block body = Chunk();
                    int untilLine = _t.Line;
                    CheckMatch(TokenKind.Until, TokenKind.Repeat, line);
                    Expr cond = Expression();
                    s = new RepeatStat { Body = body, Condition = cond, UntilLine = untilLine };
                    break;
                }
            case TokenKind.Function:
                {
                    Next();
                    var fs = new FunctionStat { Function = null! };
                    fs.NamePath.Add(CheckName());
                    while (TestNext(TokenKind.Dot))
                        fs.NamePath.Add(CheckName());
                    if (TestNext(TokenKind.Colon))
                        fs.Method = CheckName();
                    fs.Function = Body(line);
                    s = fs;
                    break;
                }
            case TokenKind.Local:
                Next();
                if (TestNext(TokenKind.Function))
                {
                    string name = CheckName();
                    s = new LocalFunctionStat { Name = name, Function = Body(line) };
                }
                else
                {
                    var ls = new LocalStat();
                    do
                        ls.Names.Add(CheckName());
                    while (TestNext(TokenKind.Comma));
                    if (TestNext(TokenKind.Assign))
                        ls.Values = ExpressionList(ls.CommaLines);
                    s = ls;
                }
                break;
            case TokenKind.Return:
                {
                    Next();
                    var rs = new ReturnStat();
                    if (!BlockFollow() && _t.Kind != TokenKind.Semicolon)
                        rs.Values = ExpressionList(rs.CommaLines);
                    s = rs;
                    break;
                }
            case TokenKind.Break:
                Next();
                s = new BreakStat();
                break;
            default:
                s = ExpressionStatement();
                break;
        }
        s.Line = line;
        s.EndLine = _lastLine;
        return s;
    }

    private IfStat IfStatement(int line)
    {
        var stat = new IfStat();
        stat.Clauses.Add(ThenBlock());
        while (_t.Kind == TokenKind.ElseIf)
            stat.Clauses.Add(ThenBlock());
        if (_t.Kind == TokenKind.Else)
        {
            stat.ElseLine = _t.Line;
            Next();
            stat.Else = Chunk();
        }
        CheckMatch(TokenKind.End, TokenKind.If, line);
        return stat;
    }

    private IfClause ThenBlock()
    {
        int line = _t.Line;
        Next(); // if / elseif
        Expr cond = Expression();
        int thenLine = _t.Line;
        CheckNext(TokenKind.Then);
        return new IfClause { Condition = cond, Line = line, ThenLine = thenLine, Body = Chunk() };
    }

    private Stat ForStatement(int line)
    {
        Next();
        string first = CheckName();
        Stat s;
        if (_t.Kind == TokenKind.Assign)
        {
            Next();
            var nf = new NumericForStat { Variable = first, Start = null!, Limit = null! };
            nf.Start = Expression();
            nf.CommaLines.Add(_t.Line);
            CheckNext(TokenKind.Comma);
            nf.Limit = Expression();
            if (_t.Kind == TokenKind.Comma)
            {
                nf.CommaLines.Add(_t.Line);
                Next();
                nf.Step = Expression();
            }
            nf.DoLine = _t.Line;
            CheckNext(TokenKind.Do);
            nf.Body = Chunk();
            s = nf;
        }
        else if (_t.Kind is TokenKind.Comma or TokenKind.In)
        {
            var gf = new GenericForStat();
            gf.Names.Add(first);
            while (TestNext(TokenKind.Comma))
                gf.Names.Add(CheckName());
            CheckNext(TokenKind.In);
            gf.Values = ExpressionList(gf.CommaLines);
            gf.DoLine = _t.Line;
            CheckNext(TokenKind.Do);
            gf.Body = Chunk();
            s = gf;
        }
        else
        {
            throw Error("'=' or 'in' expected");
        }
        CheckMatch(TokenKind.End, TokenKind.For, line);
        return s;
    }

    private Stat ExpressionStatement()
    {
        Expr first = SuffixedExpression();
        if (_t.Kind is TokenKind.Assign or TokenKind.Comma)
        {
            var a = new AssignStat();
            a.Targets.Add(CheckTarget(first));
            while (_t.Kind == TokenKind.Comma)
            {
                a.CommaLines.Add(_t.Line);
                Next();
                a.Targets.Add(CheckTarget(SuffixedExpression()));
            }
            a.EqualsLine = _t.Line;
            CheckNext(TokenKind.Assign);
            a.Values = ExpressionList(a.ValueCommaLines);
            return a;
        }
        if (first is not CallExpr call)
            throw Error("syntax error");
        return new CallStat(call);
    }

    private Expr CheckTarget(Expr e) => e is NameExpr or IndexExpr ? e : throw Error("syntax error");

    private FunctionBody Body(int line)
    {
        var f = new FunctionBody { Line = line, ParenLine = _t.Line };
        CheckNext(TokenKind.LParen);
        if (_t.Kind != TokenKind.RParen)
        {
            do
            {
                if (_t.Kind == TokenKind.Name)
                {
                    f.Parameters.Add(CheckName());
                }
                else if (_t.Kind == TokenKind.Dots)
                {
                    Next();
                    f.IsVararg = true;
                }
                else
                {
                    throw Error("<name> or '...' expected");
                }
            }
            while (!f.IsVararg && TestNext(TokenKind.Comma));
        }
        CheckNext(TokenKind.RParen);
        f.Body = Chunk();
        f.EndLine = _t.Line;
        CheckMatch(TokenKind.End, TokenKind.Function, line);
        return f;
    }

    // ------------------------------------------------------------ expressions

    private List<Expr> ExpressionList(List<int> commaLines)
    {
        var list = new List<Expr> { Expression() };
        while (_t.Kind == TokenKind.Comma)
        {
            commaLines.Add(_t.Line);
            Next();
            list.Add(Expression());
        }
        return list;
    }

    private Expr Expression() => SubExpression(0);

    private static (int Left, int Right) Priority(BinaryOp op) => op switch
    {
        BinaryOp.Add or BinaryOp.Sub => (6, 6),
        BinaryOp.Mul or BinaryOp.Div or BinaryOp.Mod => (7, 7),
        BinaryOp.Pow => (10, 9),
        BinaryOp.Concat => (5, 4),
        BinaryOp.Ne or BinaryOp.Eq or BinaryOp.Lt or BinaryOp.Le or BinaryOp.Gt or BinaryOp.Ge => (3, 3),
        BinaryOp.And => (2, 2),
        _ => (1, 1),
    };

    public const int UnaryPriority = 8;

    private static BinaryOp? BinaryOf(TokenKind k) => k switch
    {
        TokenKind.Plus => BinaryOp.Add, TokenKind.Minus => BinaryOp.Sub, TokenKind.Star => BinaryOp.Mul,
        TokenKind.Slash => BinaryOp.Div, TokenKind.Percent => BinaryOp.Mod, TokenKind.Caret => BinaryOp.Pow,
        TokenKind.Concat => BinaryOp.Concat, TokenKind.Ne => BinaryOp.Ne, TokenKind.Eq => BinaryOp.Eq,
        TokenKind.Lt => BinaryOp.Lt, TokenKind.Le => BinaryOp.Le, TokenKind.Gt => BinaryOp.Gt,
        TokenKind.Ge => BinaryOp.Ge, TokenKind.And => BinaryOp.And, TokenKind.Or => BinaryOp.Or,
        _ => null,
    };

    private Expr SubExpression(int limit)
    {
        Expr left;
        UnaryOp? uop = _t.Kind switch
        {
            TokenKind.Not => UnaryOp.Not,
            TokenKind.Minus => UnaryOp.Minus,
            TokenKind.Hash => UnaryOp.Length,
            _ => null,
        };
        if (uop is UnaryOp u)
        {
            int line = _t.Line;
            Next();
            Expr operand = SubExpression(UnaryPriority);
            left = new UnaryExpr(u, operand) { Line = line, EndLine = operand.EndLine };
        }
        else
        {
            left = SimpleExpression();
        }
        BinaryOp? op = BinaryOf(_t.Kind);
        while (op is BinaryOp b && Priority(b).Left > limit)
        {
            int opLine = _t.Line;
            Next();
            Expr right = SubExpression(Priority(b).Right);
            left = new BinaryExpr(b, left, right) { Line = left.Line, OpLine = opLine, EndLine = right.EndLine };
            op = BinaryOf(_t.Kind);
        }
        return left;
    }

    private Expr SimpleExpression()
    {
        int line = _t.Line;
        Expr e;
        switch (_t.Kind)
        {
            case TokenKind.Number:
                e = new NumberExpr(_t.Number);
                break;
            case TokenKind.String:
                e = new StringExpr(_t.Text!);
                break;
            case TokenKind.Nil:
                e = new NilExpr();
                break;
            case TokenKind.True:
                e = new TrueExpr();
                break;
            case TokenKind.False:
                e = new FalseExpr();
                break;
            case TokenKind.Dots:
                e = new VarargExpr();
                break;
            case TokenKind.LBrace:
                return Constructor();
            case TokenKind.Function:
                {
                    Next();
                    FunctionBody body = Body(line);
                    return new FunctionExpr(body) { Line = line, EndLine = body.EndLine };
                }
            default:
                return SuffixedExpression();
        }
        Next();
        e.Line = line;
        e.EndLine = line;
        return e;
    }

    private Expr PrimaryExpression()
    {
        int line = _t.Line;
        switch (_t.Kind)
        {
            case TokenKind.Name:
                {
                    string name = CheckName();
                    return new NameExpr(name) { Line = line, EndLine = line };
                }
            case TokenKind.LParen:
                {
                    Next();
                    Expr inner = Expression();
                    int close = _t.Line;
                    CheckMatch(TokenKind.RParen, TokenKind.LParen, line);
                    return new ParenExpr(inner) { Line = line, EndLine = close };
                }
            default:
                throw Error("unexpected symbol");
        }
    }

    private Expr SuffixedExpression()
    {
        Expr e = PrimaryExpression();
        while (true)
        {
            switch (_t.Kind)
            {
                case TokenKind.Dot:
                    {
                        int open = _t.Line;
                        Next();
                        int keyLine = _t.Line;
                        string name = CheckName();
                        e = new IndexExpr(e, new StringExpr(name) { Line = keyLine, EndLine = keyLine }, true)
                        { Line = e.Line, OpenLine = open, EndLine = keyLine };
                        break;
                    }
                case TokenKind.LBracket:
                    {
                        int open = _t.Line;
                        Next();
                        Expr key = Expression();
                        int close = _t.Line;
                        CheckNext(TokenKind.RBracket);
                        e = new IndexExpr(e, key, false) { Line = e.Line, OpenLine = open, EndLine = close };
                        break;
                    }
                case TokenKind.Colon:
                    {
                        Next();
                        int methodLine = _t.Line;
                        string name = CheckName();
                        CallExpr call = CallArguments(e);
                        call.Method = name;
                        call.MethodLine = methodLine;
                        e = call;
                        break;
                    }
                case TokenKind.LParen:
                case TokenKind.String:
                case TokenKind.LBrace:
                    e = CallArguments(e);
                    break;
                default:
                    return e;
            }
        }
    }

    private CallExpr CallArguments(Expr function)
    {
        int line = _t.Line;
        var call = new CallExpr(function, []) { Line = function.Line, OpenLine = line };
        switch (_t.Kind)
        {
            case TokenKind.LParen:
                if (line != _lastLine)
                    throw Error("ambiguous syntax (function call x new statement)");
                Next();
                if (_t.Kind != TokenKind.RParen)
                    call.Args = ExpressionList(call.CommaLines);
                call.EndLine = _t.Line;
                CheckMatch(TokenKind.RParen, TokenKind.LParen, line);
                call.Style = CallStyle.Parens;
                break;
            case TokenKind.LBrace:
                {
                    Expr table = Constructor();
                    call.Args = [table];
                    call.EndLine = table.EndLine;
                    call.Style = CallStyle.Table;
                    break;
                }
            case TokenKind.String:
                call.Args = [new StringExpr(_t.Text!) { Line = line, EndLine = line }];
                Next();
                call.EndLine = line;
                call.Style = CallStyle.String;
                break;
            default:
                throw Error("function arguments expected");
        }
        return call;
    }

    private TableExpr Constructor()
    {
        int line = _t.Line;
        var t = new TableExpr { Line = line };
        CheckNext(TokenKind.LBrace);
        do
        {
            if (_t.Kind == TokenKind.RBrace)
                break;
            TableField field;
            if (_t.Kind == TokenKind.Name && Lookahead().Kind == TokenKind.Assign)
            {
                int keyLine = _t.Line;
                string name = CheckName();
                CheckNext(TokenKind.Assign);
                field = new TableField { Key = new StringExpr(name) { Line = keyLine, EndLine = keyLine }, KeyIsName = true, Value = Expression() };
            }
            else if (_t.Kind == TokenKind.LBracket)
            {
                Next();
                Expr key = Expression();
                CheckNext(TokenKind.RBracket);
                CheckNext(TokenKind.Assign);
                field = new TableField { Key = key, Value = Expression() };
            }
            else
            {
                field = new TableField { Value = Expression() };
            }
            field.SeparatorLine = _t.Kind is TokenKind.Comma or TokenKind.Semicolon ? _t.Line : field.Value.EndLine;
            t.Fields.Add(field);
        }
        while (TestNext(TokenKind.Comma) || TestNext(TokenKind.Semicolon));
        t.EndLine = _t.Line;
        CheckMatch(TokenKind.RBrace, TokenKind.LBrace, line);
        return t;
    }
}
