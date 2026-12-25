using QuestScript.Lua.Bytecode;
using QuestScript.Lua.Syntax;
using static QuestScript.Lua.Bytecode.Instruction;

namespace QuestScript.Lua.Compiler;

/// <summary>
/// Compiles a syntax tree to a Lua 5.1 function the way luac does (lparser.c walking the tree in
/// the order it reads the tokens, with the token lines kept in the tree for the line info).
/// </summary>
public sealed class LuaCompiler
{
    private const int VarargHasArg = 1, VarargIsVararg = 2, VarargNeedsArg = 4;

    private FuncState _fs = null!;
    private int _lastLine = 1;

    private LuaCompiler() { }

    /// <summary>Compiles Lua source; <paramref name="chunkName"/> is the chunk's source ("@file.lua").</summary>
    public static Proto Compile(string source, string chunkName) => Compile(Parser.Parse(source), chunkName);

    public static Proto Compile(ChunkAst chunk, string chunkName)
    {
        var c = new LuaCompiler();
        return c.MainFunction(chunk, chunkName);
    }

    private int LastLine() => _lastLine;

    /// <summary>The parser consumed a token of this line.</summary>
    private void Tok(int line)
    {
        if (line > 0)
            _lastLine = line;
    }

    private Proto MainFunction(ChunkAst chunk, string chunkName)
    {
        OpenFunction();
        _fs.F.Source = chunkName;
        _fs.F.VarargFlags = VarargIsVararg;
        Chunk(chunk.Body);
        Tok(chunk.LastLine);
        return CloseFunction();
    }

    private void OpenFunction() => _fs = new FuncState(_fs, LastLine);

    private Proto CloseFunction()
    {
        FuncState fs = _fs;
        fs.RemoveVars(0);
        fs.Ret(0, 0);
        _fs = fs.Prev!;
        return fs.F;
    }

    // ------------------------------------------------------------ statements

    private void Chunk(Block block)
    {
        foreach (Stat s in block.Statements)
        {
            Statement(s);
            _fs.FreeReg = _fs.ActiveVars;
        }
    }

    private void BlockScope(Block block)
    {
        var bl = new BlockCnt();
        _fs.EnterBlock(bl, false);
        Chunk(block);
        _fs.LeaveBlock();
    }

    private void Statement(Stat s)
    {
        switch (s)
        {
            case IfStat i:
                IfStatement(i);
                break;
            case WhileStat w:
                WhileStatement(w);
                break;
            case DoStat d:
                Tok(d.Line);
                BlockScope(d.Body);
                Tok(d.EndLine);
                break;
            case NumericForStat nf:
                ForStatement(nf, nf.Line, nf.EndLine);
                break;
            case GenericForStat gf:
                ForStatement(gf, gf.Line, gf.EndLine);
                break;
            case RepeatStat r:
                RepeatStatement(r);
                break;
            case FunctionStat f:
                FunctionStatement(f);
                break;
            case LocalFunctionStat lf:
                LocalFunction(lf);
                break;
            case LocalStat l:
                LocalStatement(l);
                break;
            case ReturnStat r:
                ReturnStatement(r);
                break;
            case BreakStat b:
                Tok(b.Line);
                BreakStatement();
                break;
            case CallStat c:
                {
                    var v = new ExpDesc();
                    Expression(c.Call, v);
                    _fs.SetCode(v, SetC(_fs.GetCode(v), 1)); // a call statement uses no results
                    break;
                }
            case AssignStat a:
                AssignStatement(a);
                break;
            default:
                throw new LuaCompileException("unsupported statement", s.Line);
        }
    }

    private int Condition(Expr e)
    {
        var v = new ExpDesc();
        Expression(e, v);
        if (v.K == ExpKind.Nil)
            v.K = ExpKind.False;
        _fs.GoIfTrue(v);
        return v.F;
    }

    private int TestThenBlock(IfClause clause)
    {
        Tok(clause.Line);
        int condExit = Condition(clause.Condition);
        Tok(clause.ThenLine);
        BlockScope(clause.Body);
        return condExit;
    }

    private void IfStatement(IfStat s)
    {
        int escapeList = NoJump;
        int fList = TestThenBlock(s.Clauses[0]);
        for (int i = 1; i < s.Clauses.Count; i++)
        {
            _fs.Concat(ref escapeList, _fs.Jump());
            _fs.PatchToHere(fList);
            fList = TestThenBlock(s.Clauses[i]);
        }
        if (s.Else != null)
        {
            _fs.Concat(ref escapeList, _fs.Jump());
            _fs.PatchToHere(fList);
            Tok(s.ElseLine);
            BlockScope(s.Else);
        }
        else
        {
            _fs.Concat(ref escapeList, fList);
        }
        _fs.PatchToHere(escapeList);
        Tok(s.EndLine);
    }

    private void WhileStatement(WhileStat s)
    {
        Tok(s.Line);
        int whileInit = _fs.GetLabel();
        int condExit = Condition(s.Condition);
        var bl = new BlockCnt();
        _fs.EnterBlock(bl, true);
        Tok(s.DoLine);
        BlockScope(s.Body);
        _fs.PatchList(_fs.Jump(), whileInit);
        Tok(s.EndLine);
        _fs.LeaveBlock();
        _fs.PatchToHere(condExit);
    }

    private void RepeatStatement(RepeatStat s)
    {
        int repeatInit = _fs.GetLabel();
        var bl1 = new BlockCnt();
        var bl2 = new BlockCnt();
        _fs.EnterBlock(bl1, true);
        _fs.EnterBlock(bl2, false);
        Tok(s.Line);
        Chunk(s.Body);
        Tok(s.UntilLine);
        int condExit = Condition(s.Condition);
        if (!bl2.Upval)
        {
            _fs.LeaveBlock();
            _fs.PatchList(condExit, repeatInit);
        }
        else
        {
            BreakStatement();
            _fs.PatchToHere(condExit);
            _fs.LeaveBlock();
            _fs.PatchList(_fs.Jump(), repeatInit);
        }
        _fs.LeaveBlock();
    }

    private void BreakStatement()
    {
        BlockCnt? bl = _fs.Bl;
        bool upval = false;
        while (bl != null && !bl.IsBreakable)
        {
            upval |= bl.Upval;
            bl = bl.Previous;
        }
        if (bl == null)
            throw _fs.Error("no loop to break");
        if (upval)
            _fs.CodeABC(OpCode.Close, bl.ActiveVars, 0, 0);
        _fs.Concat(ref bl.BreakList, _fs.Jump());
    }

    private void Exp1(Expr e)
    {
        var v = new ExpDesc();
        Expression(e, v);
        _fs.Exp2NextReg(v);
    }

    private void ForBody(int b, int line, int nvars, bool isNum, Block body, int doLine)
    {
        _fs.AdjustLocalVars(3);
        Tok(doLine);
        int prep = isNum ? _fs.CodeAsBx(OpCode.ForPrep, b, NoJump) : _fs.Jump();
        var bl = new BlockCnt();
        _fs.EnterBlock(bl, false);
        _fs.AdjustLocalVars(nvars);
        _fs.ReserveRegs(nvars);
        BlockScope(body);
        _fs.LeaveBlock();
        _fs.PatchToHere(prep);
        int endFor = isNum ? _fs.CodeAsBx(OpCode.ForLoop, b, NoJump) : _fs.CodeABC(OpCode.TForLoop, b, 0, nvars);
        _fs.FixLine(line);
        _fs.PatchList(isNum ? endFor : _fs.Jump(), prep + 1);
    }

    private void ForStatement(Stat s, int line, int endLine)
    {
        var bl = new BlockCnt();
        _fs.EnterBlock(bl, true);
        Tok(line);
        if (s is NumericForStat nf)
        {
            Tok(line); // the variable name
            int b = _fs.FreeReg;
            _fs.NewLocalVar("(for index)", 0);
            _fs.NewLocalVar("(for limit)", 1);
            _fs.NewLocalVar("(for step)", 2);
            _fs.NewLocalVar(nf.Variable, 3);
            Exp1(nf.Start);
            Tok(nf.CommaLines.Count > 0 ? nf.CommaLines[0] : nf.Start.EndLine);
            Exp1(nf.Limit);
            if (nf.Step != null)
            {
                Tok(nf.CommaLines.Count > 1 ? nf.CommaLines[1] : nf.Limit.EndLine);
                Exp1(nf.Step);
            }
            else
            {
                _fs.CodeABx(OpCode.LoadK, _fs.FreeReg, _fs.NumberK(1));
                _fs.ReserveRegs(1);
            }
            ForBody(b, line, 1, true, nf.Body, nf.DoLine);
        }
        else
        {
            var gf = (GenericForStat)s;
            int b = _fs.FreeReg;
            int nvars = 0;
            _fs.NewLocalVar("(for generator)", nvars++);
            _fs.NewLocalVar("(for state)", nvars++);
            _fs.NewLocalVar("(for control)", nvars++);
            foreach (string name in gf.Names)
                _fs.NewLocalVar(name, nvars++);
            int forLine = gf.Values[0].Line;
            var e = new ExpDesc();
            int nexps = ExpressionList(gf.Values, gf.CommaLines, e);
            AdjustAssign(3, nexps, e);
            _fs.CheckStack(3);
            ForBody(b, forLine, nvars - 3, false, gf.Body, gf.DoLine);
        }
        Tok(endLine);
        _fs.LeaveBlock();
    }

    private void FunctionStatement(FunctionStat s)
    {
        Tok(s.Line);
        var v = new ExpDesc();
        SingleVar(s.NamePath[0], s.Line, v);
        for (int i = 1; i < s.NamePath.Count; i++)
            Field(v, s.NamePath[i], s.Line);
        bool needSelf = s.Method != null;
        if (needSelf)
            Field(v, s.Method!, s.Line);
        var b = new ExpDesc();
        Body(s.Function, b, needSelf, s.Line);
        _fs.StoreVar(v, b);
        _fs.FixLine(s.Line);
    }

    private void LocalFunction(LocalFunctionStat s)
    {
        Tok(s.Line);
        _fs.NewLocalVar(s.Name, 0);
        var v = new ExpDesc(ExpKind.Local, _fs.FreeReg);
        _fs.ReserveRegs(1);
        _fs.AdjustLocalVars(1);
        var b = new ExpDesc();
        Body(s.Function, b, false, s.Function.ParenLine);
        _fs.StoreVar(v, b);
        _fs.SetLocalStartPc(_fs.ActiveVars - 1, _fs.Pc);
    }

    private void LocalStatement(LocalStat s)
    {
        Tok(s.Line);
        int nvars = 0;
        foreach (string name in s.Names)
            _fs.NewLocalVar(name, nvars++);
        var e = new ExpDesc();
        int nexps;
        if (s.Values.Count > 0)
        {
            nexps = ExpressionList(s.Values, s.CommaLines, e);
        }
        else
        {
            e.K = ExpKind.Void;
            nexps = 0;
        }
        AdjustAssign(nvars, nexps, e);
        _fs.AdjustLocalVars(nvars);
    }

    private void AdjustAssign(int nvars, int nexps, ExpDesc e)
    {
        int extra = nvars - nexps;
        if (e.HasMultRet)
        {
            extra++;
            if (extra < 0)
                extra = 0;
            _fs.SetReturns(e, extra);
            if (extra > 1)
                _fs.ReserveRegs(extra - 1);
        }
        else
        {
            if (e.K != ExpKind.Void)
                _fs.Exp2NextReg(e);
            if (extra > 0)
            {
                int reg = _fs.FreeReg;
                _fs.ReserveRegs(extra);
                _fs.Nil(reg, extra);
            }
        }
    }

    private void ReturnStatement(ReturnStat s)
    {
        Tok(s.Line);
        int first, nret;
        if (s.Values.Count == 0)
        {
            first = nret = 0;
        }
        else
        {
            var e = new ExpDesc();
            nret = ExpressionList(s.Values, s.CommaLines, e);
            if (e.HasMultRet)
            {
                _fs.SetMultRet(e);
                if (e.K == ExpKind.Call && nret == 1)
                {
                    uint i = _fs.GetCode(e);
                    _fs.SetCode(e, (i & ~0x3Fu) | (uint)OpCode.TailCall);
                }
                first = _fs.ActiveVars;
                nret = FuncState.MultRet;
            }
            else if (nret == 1)
            {
                first = _fs.Exp2AnyReg(e);
            }
            else
            {
                _fs.Exp2NextReg(e);
                first = _fs.ActiveVars;
            }
        }
        _fs.Ret(first, nret);
    }

    private sealed class Lhs
    {
        public Lhs? Prev;
        public readonly ExpDesc V = new();
    }

    private void AssignStatement(AssignStat s)
    {
        var lh = new Lhs();
        PrimaryExpression(s.Targets[0], lh.V);
        Assignment(s, lh, 1);
    }

    private void CheckConflict(Lhs? lh, ExpDesc v)
    {
        int extra = _fs.FreeReg;
        bool conflict = false;
        for (; lh != null; lh = lh.Prev)
        {
            if (lh.V.K == ExpKind.Indexed)
            {
                if (lh.V.Info == v.Info)
                {
                    conflict = true;
                    lh.V.Info = extra;
                }
                if (lh.V.Aux == v.Info)
                {
                    conflict = true;
                    lh.V.Aux = extra;
                }
            }
        }
        if (conflict)
        {
            _fs.CodeABC(OpCode.Move, _fs.FreeReg, v.Info, 0);
            _fs.ReserveRegs(1);
        }
    }

    private void Assignment(AssignStat s, Lhs lh, int nvars)
    {
        if (lh.V.K is not (ExpKind.Local or ExpKind.Upval or ExpKind.Global or ExpKind.Indexed))
            throw _fs.Error("syntax error");
        var e = new ExpDesc();
        if (nvars < s.Targets.Count)
        {
            Tok(nvars - 1 < s.CommaLines.Count ? s.CommaLines[nvars - 1] : s.Targets[nvars - 1].EndLine);
            var nv = new Lhs { Prev = lh };
            PrimaryExpression(s.Targets[nvars], nv.V);
            if (nv.V.K == ExpKind.Local)
                CheckConflict(lh, nv.V);
            Assignment(s, nv, nvars + 1);
        }
        else
        {
            Tok(s.EqualsLine);
            int nexps = ExpressionList(s.Values, s.ValueCommaLines, e);
            if (nexps != nvars)
            {
                AdjustAssign(nvars, nexps, e);
                if (nexps > nvars)
                    _fs.FreeReg -= nexps - nvars;
            }
            else
            {
                _fs.SetOneRet(e);
                _fs.StoreVar(lh.V, e);
                return;
            }
        }
        e.Init(ExpKind.NonReloc, _fs.FreeReg - 1);
        _fs.StoreVar(lh.V, e);
    }

    // ------------------------------------------------------------ functions

    private void Body(FunctionBody body, ExpDesc e, bool needSelf, int line)
    {
        OpenFunction();
        FuncState fs = _fs;
        fs.F.LineDefined = line;
        Tok(body.ParenLine);
        if (needSelf)
        {
            fs.NewLocalVar("self", 0);
            fs.AdjustLocalVars(1);
        }
        // parlist
        int nparams = 0;
        fs.F.VarargFlags = 0;
        foreach (string p in body.Parameters)
            fs.NewLocalVar(p, nparams++);
        if (body.IsVararg)
        {
            fs.NewLocalVar("arg", nparams++); // LUA_COMPAT_VARARG
            fs.F.VarargFlags = VarargHasArg | VarargNeedsArg | VarargIsVararg;
        }
        fs.AdjustLocalVars(nparams);
        fs.F.ParameterCount = fs.ActiveVars - (fs.F.VarargFlags & VarargHasArg);
        fs.ReserveRegs(fs.ActiveVars);
        Chunk(body.Body);
        fs.F.LastLineDefined = body.EndLine;
        Tok(body.EndLine);
        Proto child = CloseFunction();
        child.Source = null; // the parent's
        PushClosure(fs, child, e);
    }

    private void PushClosure(FuncState func, Proto child, ExpDesc v)
    {
        _fs.F.Functions.Add(child);
        v.Init(ExpKind.Relocable, _fs.CodeABx(OpCode.Closure, 0, _fs.F.Functions.Count - 1));
        foreach ((ExpKind k, int info) in func.Upvalues)
            _fs.CodeABC(k == ExpKind.Local ? OpCode.Move : OpCode.GetUpval, 0, info, 0);
    }

    // ------------------------------------------------------------ expressions

    private int ExpressionList(List<Expr> list, List<int> commaLines, ExpDesc v)
    {
        Expression(list[0], v);
        for (int i = 1; i < list.Count; i++)
        {
            Tok(i - 1 < commaLines.Count ? commaLines[i - 1] : list[i - 1].EndLine);
            _fs.Exp2NextReg(v);
            v.Init(ExpKind.Void, 0);
            Expression(list[i], v);
        }
        return list.Count;
    }

    private void SingleVar(string name, int line, ExpDesc var)
    {
        Tok(line);
        if (FuncState.SingleVarAux(_fs, name, var, true) == ExpKind.Global)
            var.Info = _fs.StringK(name);
    }

    private void Field(ExpDesc v, string name, int line)
    {
        _fs.Exp2AnyReg(v);
        Tok(line); // '.' or ':'
        var key = new ExpDesc(ExpKind.K, _fs.StringK(name));
        Tok(line); // the name
        _fs.Indexed(v, key);
    }

    /// <summary>prefixexp and its suffixes (primaryexp of lparser.c).</summary>
    private void PrimaryExpression(Expr e, ExpDesc v)
    {
        switch (e)
        {
            case NameExpr n:
                SingleVar(n.Name, n.Line, v);
                break;
            case ParenExpr p:
                Tok(p.Line);
                Expression(p.Inner, v);
                Tok(p.EndLine);
                _fs.DischargeVars(v);
                break;
            case IndexExpr ix:
                PrimaryExpression(ix.Object, v);
                if (ix.IsDot)
                {
                    _fs.Exp2AnyReg(v);
                    Tok(ix.OpenLine);
                    var key = new ExpDesc(ExpKind.K, _fs.StringK(((StringExpr)ix.Key).Value));
                    Tok(ix.Key.Line);
                    _fs.Indexed(v, key);
                }
                else
                {
                    _fs.Exp2AnyReg(v);
                    Tok(ix.OpenLine);
                    var key = new ExpDesc();
                    Expression(ix.Key, key);
                    _fs.Exp2Val(key);
                    Tok(ix.EndLine);
                    _fs.Indexed(v, key);
                }
                break;
            case CallExpr call:
                PrimaryExpression(call.Function, v);
                if (call.Method != null)
                {
                    Tok(call.MethodLine); // ':'
                    var key = new ExpDesc(ExpKind.K, _fs.StringK(call.Method));
                    Tok(call.MethodLine);
                    _fs.Self(v, key);
                }
                else
                {
                    _fs.Exp2NextReg(v);
                }
                CallArguments(call, v);
                break;
            default:
                throw new LuaCompileException("syntax error (an assignment target or call expected)", e.Line);
        }
    }

    private void CallArguments(CallExpr call, ExpDesc f)
    {
        var args = new ExpDesc();
        int line = call.OpenLine;
        switch (call.Style)
        {
            case CallStyle.Parens:
                Tok(line);
                if (call.Args.Count == 0)
                {
                    args.K = ExpKind.Void;
                }
                else
                {
                    ExpressionList(call.Args, call.CommaLines, args);
                    _fs.SetMultRet(args);
                }
                Tok(call.EndLine);
                break;
            case CallStyle.Table:
                Constructor((TableExpr)call.Args[0], args);
                break;
            case CallStyle.String:
                args.Init(ExpKind.K, _fs.StringK(((StringExpr)call.Args[0]).Value));
                Tok(line);
                break;
        }
        int b = f.Info;
        int nparams;
        if (args.HasMultRet)
        {
            nparams = FuncState.MultRet;
        }
        else
        {
            if (args.K != ExpKind.Void)
                _fs.Exp2NextReg(args);
            nparams = _fs.FreeReg - (b + 1);
        }
        f.Init(ExpKind.Call, _fs.CodeABC(OpCode.Call, b, nparams + 1, 2));
        _fs.FixLine(line);
        _fs.FreeReg = b + 1;
    }

    private void Expression(Expr e, ExpDesc v)
    {
        switch (e)
        {
            case BinaryExpr bin:
                {
                    Expression(bin.Left, v);
                    Tok(bin.OpLine);
                    _fs.Infix(bin.Op, v);
                    var v2 = new ExpDesc();
                    Expression(bin.Right, v2);
                    _fs.Posfix(bin.Op, v, v2);
                    break;
                }
            case UnaryExpr un:
                Tok(un.Line);
                Expression(un.Operand, v);
                _fs.Prefix(un.Op, v);
                break;
            default:
                SimpleExpression(e, v);
                break;
        }
    }

    private void SimpleExpression(Expr e, ExpDesc v)
    {
        switch (e)
        {
            case NumberExpr n:
                v.Init(ExpKind.KNum, 0);
                v.NVal = n.Value;
                break;
            case StringExpr s:
                v.Init(ExpKind.K, _fs.StringK(s.Value));
                break;
            case NilExpr:
                v.Init(ExpKind.Nil, 0);
                break;
            case TrueExpr:
                v.Init(ExpKind.True, 0);
                break;
            case FalseExpr:
                v.Init(ExpKind.False, 0);
                break;
            case VarargExpr:
                if (!_fs.F.IsVararg)
                    throw new LuaCompileException("cannot use '...' outside a vararg function", e.Line);
                _fs.F.VarargFlags &= ~VarargNeedsArg;
                v.Init(ExpKind.Vararg, _fs.CodeABC(OpCode.VarArg, 0, 1, 0));
                break;
            case TableExpr t:
                Constructor(t, v);
                return;
            case FunctionExpr f:
                Tok(f.Line);
                Body(f.Body, v, false, f.Body.ParenLine);
                return;
            default:
                PrimaryExpression(e, v);
                return;
        }
        Tok(e.Line);
    }

    private sealed class ConsControl
    {
        public readonly ExpDesc V = new();
        public required ExpDesc T;
        public int Nh, Na, ToStore;
    }

    private void Constructor(TableExpr table, ExpDesc t)
    {
        int pc = _fs.CodeABC(OpCode.NewTable, 0, 0, 0);
        var cc = new ConsControl { T = t };
        t.Init(ExpKind.Relocable, pc);
        cc.V.Init(ExpKind.Void, 0);
        _fs.Exp2NextReg(t);
        Tok(table.Line);
        foreach (TableField field in table.Fields)
        {
            CloseListField(cc);
            if (field.Key != null)
                RecField(field, cc);
            else
                ListField(field, cc);
            Tok(field.SeparatorLine);
        }
        Tok(table.EndLine);
        LastListField(cc);
        _fs.F.Code[pc] = SetC(SetB(_fs.F.Code[pc], FuncState.Int2Fb(cc.Na)), FuncState.Int2Fb(cc.Nh));
    }

    private void RecField(TableField field, ConsControl cc)
    {
        int reg = _fs.FreeReg;
        var key = new ExpDesc();
        if (field.KeyIsName)
        {
            key.Init(ExpKind.K, _fs.StringK(((StringExpr)field.Key!).Value));
            Tok(field.Key!.Line);
        }
        else
        {
            Tok(field.Key!.Line); // '['
            Expression(field.Key!, key);
            _fs.Exp2Val(key);
            Tok(field.Key!.EndLine); // ']'
        }
        cc.Nh++;
        Tok(field.Key!.EndLine); // '='
        int rkKey = _fs.Exp2RK(key);
        var val = new ExpDesc();
        Expression(field.Value, val);
        _fs.CodeABC(OpCode.SetTable, cc.T.Info, rkKey, _fs.Exp2RK(val));
        _fs.FreeReg = reg;
    }

    private void CloseListField(ConsControl cc)
    {
        if (cc.V.K == ExpKind.Void)
            return;
        _fs.Exp2NextReg(cc.V);
        cc.V.K = ExpKind.Void;
        if (cc.ToStore == FieldsPerFlush)
        {
            _fs.SetList(cc.T.Info, cc.Na, cc.ToStore);
            cc.ToStore = 0;
        }
    }

    private void LastListField(ConsControl cc)
    {
        if (cc.ToStore == 0)
            return;
        if (cc.V.HasMultRet)
        {
            _fs.SetMultRet(cc.V);
            _fs.SetList(cc.T.Info, cc.Na, FuncState.MultRet);
            cc.Na--;
        }
        else
        {
            if (cc.V.K != ExpKind.Void)
                _fs.Exp2NextReg(cc.V);
            _fs.SetList(cc.T.Info, cc.Na, cc.ToStore);
        }
    }

    private void ListField(TableField field, ConsControl cc)
    {
        Expression(field.Value, cc.V);
        cc.Na++;
        cc.ToStore++;
    }
}
