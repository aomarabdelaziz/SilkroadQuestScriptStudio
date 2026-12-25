using QuestScript.Lua.Bytecode;
using QuestScript.Lua.Syntax;
using static QuestScript.Lua.Bytecode.Instruction;

namespace QuestScript.Lua.Decompiler;

public sealed class DecompileException(string message, int pc = -1) : Exception(pc >= 0 ? $"pc {pc + 1}: {message}" : message)
{
    public int Pc { get; } = pc;
}

/// <summary>
/// Turns luac 5.1 functions back into syntax trees: statements from the register traffic, if /
/// elseif / else with and / or conditions from the jump patterns luac makes, locals from the debug
/// information. Loops and value-producing conditions are not rebuilt (a
/// <see cref="DecompileException"/>): callers keep such functions as bytecode. Every statement
/// carries the source line of its instructions, so the printed source keeps the original layout.
/// </summary>
public sealed class LuaDecompiler
{
    private readonly Proto _p;
    private readonly string[]?[] _activeNames; // per pc: the names of the active locals by register
    private readonly int[] _activeCount;
    private readonly HashSet<int> _declared = []; // indexes into _p.Locals already declared
    private readonly int _paramLocals;

    private LuaDecompiler(Proto p)
    {
        _p = p;
        int n = p.Code.Count + 1;
        _activeNames = new string[n][];
        _activeCount = new int[n];
        _paramLocals = p.ParameterCount + ((p.VarargFlags & 1) != 0 ? 1 : 0);
        for (int pc = 0; pc < n; pc++)
        {
            var names = new List<string>();
            foreach (LocalVar l in p.Locals)
            {
                if (l.StartPc <= pc && pc < l.EndPc)
                    names.Add(l.Name);
            }
            if (p.Locals.Count == 0)
            {
                for (int i = 0; i < _paramLocals; i++)
                    names.Add(ParamName(i));
            }
            _activeNames[pc] = [.. names];
            _activeCount[pc] = names.Count;
        }
        for (int i = 0; i < Math.Min(_paramLocals, p.Locals.Count); i++)
            _declared.Add(i);
    }

    /// <summary>The main function of a chunk as a syntax tree (its body).</summary>
    public static ChunkAst DecompileChunk(Proto main)
    {
        var d = new LuaDecompiler(main);
        Block body = d.Range(0, d.BodyEnd(), d.BodyEnd(), out _);
        return new ChunkAst { Body = body, LastLine = main.LineInfo.Count > 0 ? main.LineInfo[^1] : 0 };
    }

    /// <summary>A nested function as a function body (parameters, vararg, statements, lines).</summary>
    public static FunctionBody DecompileFunction(Proto f)
    {
        var d = new LuaDecompiler(f);
        var body = new FunctionBody
        {
            Line = f.LineDefined,
            ParenLine = f.LineDefined,
            EndLine = f.LastLineDefined,
            IsVararg = f.IsVararg,
        };
        for (int i = 0; i < f.ParameterCount; i++)
            body.Parameters.Add(i < f.Locals.Count ? f.Locals[i].Name : ParamName(i));
        body.Body = d.Range(0, d.BodyEnd(), d.BodyEnd(), out _);
        return body;
    }

    private static string ParamName(int i) => "p" + (i + 1);

    // The final RETURN luac always adds is not a statement of the source.
    private int BodyEnd()
    {
        int n = _p.Code.Count;
        if (n > 0 && Op(_p.Code[n - 1]) == OpCode.Return && B(_p.Code[n - 1]) == 1)
            return n - 1;
        return n;
    }

    private int Line(int pc) => _p.GetLine(pc);

    private uint Code(int pc) => _p.Code[pc];

    // ------------------------------------------------------------ registers

    /// <summary>The symbolic contents of the temporary registers.</summary>
    private sealed class Regs
    {
        public readonly Expr?[] Values;
        /// <summary>Set for the registers a multi-result call fills after its first.</summary>
        public readonly bool[] MultiTail;

        public Regs(int size)
        {
            Values = new Expr?[size + 1];
            MultiTail = new bool[size + 1];
        }

        public Regs Clone()
        {
            var r = new Regs(Values.Length - 1);
            Array.Copy(Values, r.Values, Values.Length);
            Array.Copy(MultiTail, r.MultiTail, MultiTail.Length);
            return r;
        }

        public bool AnyPending(int from)
        {
            for (int i = from; i < Values.Length; i++)
            {
                if (Values[i] != null || MultiTail[i])
                    return true;
            }
            return false;
        }

        public void Clear(int from)
        {
            for (int i = from; i < Values.Length; i++)
            {
                Values[i] = null;
                MultiTail[i] = false;
            }
        }
    }

    private bool IsLocal(int reg, int pc) => reg < _activeCount[pc];

    private string LocalName(int reg, int pc) => _activeNames[pc]![reg];

    private Expr Read(Regs regs, int reg, int pc)
    {
        if (IsLocal(reg, pc))
            return new NameExpr(LocalName(reg, pc)) { Line = Line(pc), EndLine = Line(pc) };
        Expr? e = regs.Values[reg];
        if (e == null)
            throw new DecompileException($"register {reg} is read before it is set", pc);
        regs.Values[reg] = null;
        return e;
    }

    private Expr ReadRK(Regs regs, int rk, int pc) => IsK(rk) ? Constant(IndexK(rk), pc) : Read(regs, rk, pc);

    private Expr Constant(int index, int pc)
    {
        LuaConstant k = _p.Constants[index];
        int line = Line(pc);
        Expr e = k.Kind switch
        {
            ConstantKind.Nil => new NilExpr(),
            ConstantKind.Boolean => k.Boolean ? new TrueExpr() : new FalseExpr(),
            ConstantKind.Number => NumberLiteral(k.Number),
            _ => new StringExpr(k.String!),
        };
        e.Line = e.EndLine = line;
        return e;
    }

    // A negative constant is written as minus a number (the compiler folds it back).
    private static Expr NumberLiteral(double d) =>
        d < 0 || (d == 0 && double.IsNegative(d)) ? new UnaryExpr(UnaryOp.Minus, new NumberExpr(-d)) : new NumberExpr(d);

    private string GlobalName(int index, int pc)
    {
        LuaConstant k = _p.Constants[index];
        if (k.Kind != ConstantKind.String)
            throw new DecompileException("global name is no string", pc);
        return k.String!;
    }

    private string UpvalueName(int index) => index < _p.UpvalueNames.Count ? _p.UpvalueNames[index] : "u" + (index + 1);

    // ------------------------------------------------------------ ranges

    /// <summary>
    /// Decompiles [start, end): the statements; <paramref name="exit"/> is where control goes after
    /// the range (a jump there ends the range, as luac chains the jumps of nested blocks), and
    /// <paramref name="loopExit"/> where a break of the innermost loop goes (-1 outside loops).
    /// </summary>
    private Block Range(int start, int end, int exit, out Regs regs, int loopExit = -1)
    {
        var block = new Block();
        regs = new Regs(_p.MaxStackSize);
        int pc = start;
        int stmtStart = start;
        while (pc < end)
        {
            DeclareLocalsStartingAt(pc, regs, block, ref stmtStart);
            uint i = Code(pc);
            OpCode op = Op(i);
            Stat? control = null;
            int after = pc;
            if (IsTest(op))
            {
                if (pc + 1 >= end || Op(Code(pc + 1)) != OpCode.Jmp)
                    throw new DecompileException("test without a jump", pc);
                control = IfOrWhile(pc, stmtStart, end, exit, loopExit, regs, out after);
            }
            else if (op == OpCode.ForPrep)
            {
                control = NumericFor(pc, regs, out after);
            }
            else if (op == OpCode.Jmp)
            {
                int target = pc + 1 + SBx(i);
                if (IsBreak(target, loopExit))
                {
                    control = new BreakStat();
                    after = pc + 1;
                }
                else if (IsGenericFor(pc, target))
                {
                    control = GenericFor(pc, target, regs, out after);
                }
                else
                {
                    throw new DecompileException("jump that is no if, loop or break", pc);
                }
            }
            if (control != null)
            {
                control.Line = stmtStart < pc ? MinLine(stmtStart, pc + 1) : Line(pc);
                block.Statements.Add(control);
                pc = after;
                stmtStart = pc;
                continue;
            }
            Stat? stat = Step(pc, regs, out int next);
            if (stat != null)
            {
                stat.Line = MinLine(stmtStart, next);
                stat.EndLine = Line(next - 1);
                block.Statements.Add(stat);
                stmtStart = next;
            }
            pc = next;
        }
        DeclareLocalsStartingAt(end, regs, block, ref stmtStart);
        return block;
    }

    // ------------------------------------------------------------ loops

    // A jump to the loop's exit; luac chains a break to the jump that may sit there.
    private bool IsBreak(int target, int loopExit) => loopExit >= 0 && Resolve(target) == Resolve(loopExit);

    private int Resolve(int pc)
    {
        for (int guard = 0; guard < 100 && pc < _p.Code.Count && Op(Code(pc)) == OpCode.Jmp; guard++)
            pc = pc + 1 + SBx(Code(pc));
        return pc;
    }

    // for v = start, limit[, step] do ... end: FORPREP A to the FORLOOP, the body between.
    private NumericForStat NumericFor(int pc, Regs regs, out int after)
    {
        uint i = Code(pc);
        int a = A(i);
        int loop = pc + 1 + SBx(i);
        if (loop >= _p.Code.Count || Op(Code(loop)) != OpCode.ForLoop)
            throw new DecompileException("FORPREP without its FORLOOP", pc);
        Expr step = TakeTemp(regs, a + 2, pc);
        Expr limit = TakeTemp(regs, a + 1, pc);
        Expr start = TakeTemp(regs, a, pc);
        string variable = DeclareLoopVariables(pc + 1, 1)[0];
        var stat = new NumericForStat
        {
            Variable = variable,
            Start = start,
            Limit = limit,
            // the default step is the constant 1 the compiler loads, as an explicit 1 is
            Step = step is NumberExpr { Value: 1 } ? null : step,
            DoLine = Line(pc),
        };
        stat.Body = Range(pc + 1, loop, loop, out _, loopExit: loop + 1);
        stat.EndLine = Line(loop);
        after = loop + 1;
        return stat;
    }

    // for k, v in explist do ... end: JMP to the TFORLOOP, which a JMP back to the body follows.
    private bool IsGenericFor(int pc, int target) =>
        target > pc && target + 1 < _p.Code.Count && Op(Code(target)) == OpCode.TForLoop
        && Op(Code(target + 1)) == OpCode.Jmp && target + 2 + SBx(Code(target + 1)) == pc + 1;

    private GenericForStat GenericFor(int pc, int loop, Regs regs, out int after)
    {
        uint tfor = Code(loop);
        int a = A(tfor), nvars = C(tfor);
        var values = new List<Expr>();
        for (int r = a; r <= a + 2; r++)
        {
            if (regs.MultiTail[r])
            {
                regs.MultiTail[r] = false;
                continue;
            }
            if (regs.Values[r] != null)
                values.Add(TakeTemp(regs, r, pc));
        }
        if (values.Count == 0)
            throw new DecompileException("generic for without its values", pc);
        var stat = new GenericForStat { Names = DeclareLoopVariables(pc + 1, nvars), Values = values, DoLine = Line(pc) };
        stat.Body = Range(pc + 1, loop, loop, out _, loopExit: loop + 2);
        stat.EndLine = Line(loop);
        after = loop + 2;
        return stat;
    }

    // The loop's own locals start at its first body instruction: they are no local statements.
    private List<string> DeclareLoopVariables(int bodyStart, int count)
    {
        var names = new List<string>();
        for (int i = 0; i < _p.Locals.Count && names.Count < count; i++)
        {
            if (_p.Locals[i].StartPc == bodyStart && !_declared.Contains(i) && !_p.Locals[i].Name.StartsWith('('))
            {
                _declared.Add(i);
                names.Add(_p.Locals[i].Name);
            }
        }
        while (names.Count < count)
            names.Add("v" + (names.Count + 1));
        return names;
    }

    private int MinLine(int from, int to)
    {
        int line = int.MaxValue;
        for (int pc = from; pc < to; pc++)
            line = Math.Min(line, Line(pc));
        return line == int.MaxValue ? 0 : line;
    }

    private void DeclareLocalsStartingAt(int pc, Regs regs, Block block, ref int stmtStart)
    {
        var starting = new List<int>();
        for (int i = 0; i < _p.Locals.Count; i++)
        {
            if (_p.Locals[i].StartPc == pc && !_declared.Contains(i))
            {
                if (_p.Locals[i].Name.StartsWith('('))
                    _declared.Add(i); // the control variables of a for loop
                else
                    starting.Add(i);
            }
        }
        if (starting.Count == 0)
            return;
        int firstReg = _activeCount[pc] - starting.Count;
        if (firstReg < 0)
            throw new DecompileException("bad local variable information", pc);
        var stat = new LocalStat();
        var values = new List<Expr>();
        bool multi = false;
        for (int k = 0; k < starting.Count; k++)
        {
            int reg = firstReg + k;
            stat.Names.Add(_p.Locals[starting[k]].Name);
            _declared.Add(starting[k]);
            if (regs.MultiTail[reg])
            {
                regs.MultiTail[reg] = false;
                multi = true;
                continue;
            }
            Expr? v = regs.Values[reg];
            regs.Values[reg] = null;
            if (v != null)
                values.Add(v);
            else if (values.Count > 0 && !multi)
                throw new DecompileException("local without a value after one with", pc);
        }
        // a trailing run of nils is "local a, b" when nothing else is assigned
        if (values.Count > 0 && values.All(v => v is NilExpr) && values.Count == starting.Count && pc > 0 && Op(Code(pc - 1)) == OpCode.LoadNil)
            values.Clear();
        stat.Values = values;
        int line = stmtStart < pc ? MinLine(stmtStart, pc) : Line(Math.Max(0, pc - 1));
        stat.Line = line;
        stat.EndLine = line;
        block.Statements.Add(stat);
        stmtStart = pc;
    }

    // ------------------------------------------------------------ simple instructions

    /// <summary>One instruction (with the pseudo instructions after CLOSURE): a statement or null when it only fills registers.</summary>
    private Stat? Step(int pc, Regs regs, out int next)
    {
        uint i = Code(pc);
        OpCode op = Op(i);
        int a = A(i), b = B(i), c = C(i);
        next = pc + 1;
        int line = Line(pc);
        switch (op)
        {
            case OpCode.Move:
                return Write(regs, a, Read(regs, b, pc), pc);
            case OpCode.LoadK:
                return Write(regs, a, Constant(Bx(i), pc), pc);
            case OpCode.LoadBool:
                if (c != 0)
                    throw new DecompileException("boolean value of a condition is not rebuilt", pc);
                return Write(regs, a, b != 0 ? new TrueExpr { Line = line, EndLine = line } : new FalseExpr { Line = line, EndLine = line }, pc);
            case OpCode.LoadNil:
                {
                    Stat? last = null;
                    for (int r = a; r <= b; r++)
                        last = Write(regs, r, new NilExpr { Line = line, EndLine = line }, pc) ?? last;
                    if (last != null && b > a)
                        throw new DecompileException("nil assigned to several locals", pc);
                    return last;
                }
            case OpCode.GetUpval:
                return Write(regs, a, new NameExpr(UpvalueName(b)) { Line = line, EndLine = line }, pc);
            case OpCode.GetGlobal:
                return Write(regs, a, new NameExpr(GlobalName(Bx(i), pc)) { Line = line, EndLine = line }, pc);
            case OpCode.GetTable:
                {
                    Expr key = ReadRK(regs, c, pc);
                    Expr obj = Read(regs, b, pc);
                    return Write(regs, a, Index(obj, key, line), pc);
                }
            case OpCode.SetGlobal:
                {
                    Expr value = Read(regs, a, pc);
                    string name = GlobalName(Bx(i), pc);
                    if (value is FunctionExpr fe)
                        return new FunctionStat { NamePath = [name], Function = fe.Body };
                    return new AssignStat { Targets = [new NameExpr(name) { Line = line, EndLine = line }], Values = [value], EqualsLine = line };
                }
            case OpCode.SetUpval:
                {
                    Expr value = Read(regs, a, pc);
                    return new AssignStat { Targets = [new NameExpr(UpvalueName(b)) { Line = line, EndLine = line }], Values = [value], EqualsLine = line };
                }
            case OpCode.SetTable:
                {
                    Expr value = ReadRK(regs, c, pc);
                    Expr key = ReadRK(regs, b, pc);
                    if (!IsLocal(a, pc) && regs.Values[a] is TableExpr table)
                    {
                        bool isName = key is StringExpr s && IsName(s.Value);
                        table.Fields.Add(new TableField { Key = key, KeyIsName = isName, Value = value, SeparatorLine = line });
                        return null;
                    }
                    Expr target = Index(Read(regs, a, pc), key, line);
                    return new AssignStat { Targets = [target], Values = [value], EqualsLine = line };
                }
            case OpCode.NewTable:
                return Write(regs, a, new TableExpr { Line = line, EndLine = line }, pc);
            case OpCode.SetList:
                {
                    if (regs.Values[a] is not TableExpr table || IsLocal(a, pc))
                        throw new DecompileException("SETLIST without a table", pc);
                    if (c == 0)
                        throw new DecompileException("long SETLIST is not rebuilt", pc);
                    int count = b == 0 ? CountMulti(regs, a + 1) : b;
                    for (int r = a + 1; r <= a + count; r++)
                    {
                        if (regs.MultiTail[r])
                            continue;
                        table.Fields.Add(new TableField { Value = TakeTemp(regs, r, pc), SeparatorLine = line });
                    }
                    return null;
                }
            case OpCode.Self:
                {
                    Expr key = ReadRK(regs, c, pc);
                    Expr obj = Read(regs, b, pc);
                    if (key is not StringExpr method || !IsName(method.Value))
                        throw new DecompileException("method name is no name", pc);
                    regs.Values[a] = new SelfMarker(obj, method.Value) { Line = line, EndLine = line };
                    regs.Values[a + 1] = new SelfMarker(obj, method.Value);
                    return null;
                }
            case OpCode.Add: case OpCode.Sub: case OpCode.Mul: case OpCode.Div: case OpCode.Mod: case OpCode.Pow:
                {
                    // codearith reads the second operand into its register first when it is not a constant
                    Expr left, right;
                    if (!IsK(b) && !IsK(c) && b > c)
                    {
                        right = ReadRK(regs, c, pc);
                        left = ReadRK(regs, b, pc);
                    }
                    else
                    {
                        left = ReadRK(regs, b, pc);
                        right = ReadRK(regs, c, pc);
                    }
                    BinaryOp bop = op switch
                    {
                        OpCode.Add => BinaryOp.Add, OpCode.Sub => BinaryOp.Sub, OpCode.Mul => BinaryOp.Mul,
                        OpCode.Div => BinaryOp.Div, OpCode.Mod => BinaryOp.Mod, _ => BinaryOp.Pow,
                    };
                    return Write(regs, a, new BinaryExpr(bop, left, right) { Line = left.Line, OpLine = line, EndLine = line }, pc);
                }
            case OpCode.Unm:
                return Write(regs, a, new UnaryExpr(UnaryOp.Minus, Read(regs, b, pc)) { Line = line, EndLine = line }, pc);
            case OpCode.Not:
                return Write(regs, a, new UnaryExpr(UnaryOp.Not, Read(regs, b, pc)) { Line = line, EndLine = line }, pc);
            case OpCode.Len:
                return Write(regs, a, new UnaryExpr(UnaryOp.Length, Read(regs, b, pc)) { Line = line, EndLine = line }, pc);
            case OpCode.Concat:
                {
                    Expr e = Read(regs, c, pc);
                    for (int r = c - 1; r >= b; r--)
                    {
                        Expr l = Read(regs, r, pc);
                        e = new BinaryExpr(BinaryOp.Concat, l, e) { Line = l.Line, OpLine = line, EndLine = line };
                    }
                    return Write(regs, a, e, pc);
                }
            case OpCode.Call:
            case OpCode.TailCall:
                {
                    CallExpr call = Call(regs, a, b, pc);
                    if (op == OpCode.TailCall)
                    {
                        // TAILCALL is followed by the RETURN of its results
                        if (pc + 1 < _p.Code.Count && Op(Code(pc + 1)) == OpCode.Return)
                            next = pc + 2;
                        return new ReturnStat { Values = [call] };
                    }
                    if (c == 1)
                        return new CallStat(call);
                    if (c == 2)
                        return Write(regs, a, call, pc);
                    if (c == 0)
                    {
                        regs.Values[a] = call; // open results: the last argument of the next call / return / list
                        regs.MultiTail[a] = false;
                        return null;
                    }
                    // c - 1 results in a .. a + c - 2: a multiple local declaration
                    if (IsLocal(a, pc))
                        throw new DecompileException("several results assigned to locals", pc);
                    regs.Values[a] = call;
                    for (int r = a + 1; r <= a + c - 2; r++)
                        regs.MultiTail[r] = true;
                    return null;
                }
            case OpCode.Return:
                {
                    var ret = new ReturnStat();
                    if (b == 0)
                    {
                        int count = CountMulti(regs, a);
                        for (int r = a; r < a + count; r++)
                            ret.Values.Add(Read(regs, r, pc));
                    }
                    else
                    {
                        for (int r = a; r < a + b - 1; r++)
                            ret.Values.Add(Read(regs, r, pc));
                    }
                    return ret;
                }
            case OpCode.Closure:
                {
                    Proto child = _p.Functions[Bx(i)];
                    FunctionBody body = DecompileFunction(child);
                    next = pc + 1 + child.UpvalueCount;
                    var fe = new FunctionExpr(body) { Line = line, EndLine = line };
                    if (!IsLocal(a, pc) && LocalStartsWithRegister(next, a) is int local && SelfReferencing(pc, a, child))
                    {
                        _declared.Add(local);
                        return new LocalFunctionStat { Name = _p.Locals[local].Name, Function = body };
                    }
                    return Write(regs, a, fe, pc);
                }
            case OpCode.VarArg:
                {
                    var e = new VarargExpr { Line = line, EndLine = line };
                    if (b == 0)
                    {
                        regs.Values[a] = e;
                        return null;
                    }
                    if (b != 2)
                        throw new DecompileException("several values of '...' are not rebuilt", pc);
                    return Write(regs, a, e, pc);
                }
            case OpCode.Close:
                return null;
            default:
                throw new DecompileException($"{op} is not rebuilt", pc);
        }
    }

    // The local that starts at pc in register reg (a local function's variable starts after its CLOSURE).
    private int? LocalStartsWithRegister(int pc, int reg)
    {
        for (int i = 0; i < _p.Locals.Count; i++)
        {
            if (_p.Locals[i].StartPc == pc && !_declared.Contains(i) && pc <= _p.Code.Count && _activeCount[pc] - 1 == reg)
                return i;
        }
        return null;
    }

    // "local function f" binds f before the body: the closure captures its own register.
    private bool SelfReferencing(int pc, int reg, Proto child)
    {
        for (int k = 1; k <= child.UpvalueCount; k++)
        {
            uint pseudo = Code(pc + k);
            if (Op(pseudo) == OpCode.Move && B(pseudo) == reg)
                return true;
        }
        return false;
    }

    /// <summary>A register written by an instruction: a local is assigned, a temporary keeps the value.</summary>
    private Stat? Write(Regs regs, int reg, Expr value, int pc)
    {
        if (IsLocal(reg, pc))
        {
            int line = Line(pc);
            return new AssignStat
            {
                Targets = [new NameExpr(LocalName(reg, pc)) { Line = line, EndLine = line }],
                Values = [value],
                EqualsLine = line,
            };
        }
        regs.Values[reg] = value;
        regs.MultiTail[reg] = false;
        return null;
    }

    private Expr TakeTemp(Regs regs, int reg, int pc)
    {
        Expr? e = regs.Values[reg];
        if (e == null)
            throw new DecompileException($"register {reg} is read before it is set", pc);
        regs.Values[reg] = null;
        return e;
    }

    // The values from reg up to an open call or '...' (B = 0 of CALL / RETURN / SETLIST).
    private static int CountMulti(Regs regs, int reg)
    {
        int r = reg;
        while (r < regs.Values.Length && regs.Values[r] != null && regs.Values[r] is not (CallExpr { } or VarargExpr))
            r++;
        if (r >= regs.Values.Length || regs.Values[r] == null)
            throw new DecompileException("open results without a call");
        return r - reg + 1;
    }

    private CallExpr Call(Regs regs, int a, int b, int pc)
    {
        int line = Line(pc);
        var args = new List<Expr>();
        int argCount = b == 0 ? CountMulti(regs, a + 1) : b - 1;
        bool isMethod = regs.Values[a] is SelfMarker;
        for (int r = a + argCount; r >= a + 1; r--)
        {
            if (isMethod && r == a + 1)
                break;
            args.Insert(0, IsLocal(r, pc) ? Read(regs, r, pc) : TakeTemp(regs, r, pc));
        }
        Expr function = TakeTemp(regs, a, pc);
        CallExpr call;
        if (function is SelfMarker self)
        {
            regs.Values[a + 1] = null;
            call = new CallExpr(self.Object, args) { Method = self.Method, MethodLine = line };
        }
        else
        {
            call = new CallExpr(function, args);
        }
        call.Line = call.Function.Line == 0 ? line : call.Function.Line;
        call.OpenLine = line;
        call.EndLine = line;
        call.Style = CallStyle.Parens;
        // a call or '...' that is not the last argument gives one value: (f())
        for (int k = 0; k < args.Count - 1; k++)
        {
            if (args[k] is CallExpr or VarargExpr)
                args[k] = new ParenExpr(args[k]) { Line = args[k].Line, EndLine = args[k].EndLine };
        }
        return call;
    }

    private static Expr Index(Expr obj, Expr key, int line)
    {
        bool dot = key is StringExpr s && IsName(s.Value);
        return new IndexExpr(obj, key, dot) { Line = obj.Line, OpenLine = line, EndLine = line };
    }

    public static bool IsName(string s) =>
        s.Length > 0 && (char.IsAsciiLetter(s[0]) || s[0] == '_') && s.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '_') && !Lexer.IsReserved(s);

    /// <summary>The receiver and method of a SELF, until the CALL that uses it.</summary>
    private sealed class SelfMarker(Expr obj, string method) : Expr
    {
        public Expr Object { get; } = obj;
        public string Method { get; } = method;
    }

    // ------------------------------------------------------------ if statements

    private sealed record Group(int Start, int Test, int Target, Expr Jump, Expr NoJump, int Line);

    private Stat IfOrWhile(int testPc, int stmtStart, int end, int exit, int loopExit, Regs regs, out int after)
    {
        // the condition: groups of (loads, test, jump); the first group's loads are in regs already
        var groups = new List<Group> { MakeGroup(stmtStart, testPc, regs) };
        var candidates = new List<int>();
        if (ValidChain(groups, 1))
            candidates.Add(1);
        Regs sim = regs.Clone();
        int q = testPc + 2;
        while (q < end)
        {
            int? test = PureLoadsUntilTest(q, end, sim);
            if (test is not int t || t + 1 >= end || Op(Code(t + 1)) != OpCode.Jmp)
                break;
            groups.Add(MakeGroup(q, t, sim));
            if (ValidChain(groups, groups.Count))
                candidates.Add(groups.Count);
            q = t + 2;
        }
        if (candidates.Count == 0)
            throw new DecompileException("condition jumps are not an if statement", testPc);

        // Nested ifs and "and" give the same code; a group on a new source line starts a nested if.
        int length = candidates[^1];
        foreach (int c in candidates)
        {
            if (c < groups.Count && groups[c].Line > groups[c - 1].Line && Line(groups[c - 1].Test) == groups[c - 1].Line)
            {
                length = c;
                break;
            }
        }
        groups.RemoveRange(length, groups.Count - length);
        // the loads of the groups taken from the simulation are now consumed in regs as well
        regs.Clear(_activeCount[testPc]);

        Group last = groups[^1];
        int T = last.Test + 2;
        int F = last.Target;
        Expr condition = BuildCondition(groups, 0, groups.Count - 1, T, F, fallIsTrue: true);

        // while cond do ... end: the body ends with the jump back to the condition
        if (F - 1 >= T && F <= end && Op(Code(F - 1)) == OpCode.Jmp && F + SBx(Code(F - 1)) == stmtStart)
        {
            var loop = new WhileStat { Condition = condition, DoLine = Line(last.Test) };
            loop.Body = Range(T, F - 1, stmtStart, out _, loopExit: F);
            if (loop.Body.Statements.Count > 0 && loop.Body.Statements[^1] is IfStat or WhileStat or DoStat or NumericForStat or GenericForStat)
                loop.Body.Statements[^1].EndLine = Line(F - 1);
            loop.EndLine = Line(F - 1);
            after = F;
            return loop;
        }

        var stat = new IfStat();
        var clause = new IfClause { Condition = condition, Line = groups[0].Line, ThenLine = Line(last.Test) };
        stat.Clauses.Add(clause);

        // the false jumps were chained to the enclosing block's exit: the then part runs to the block's end
        if (F == exit && (F > end || F < T))
        {
            clause.Body = Range(T, end, exit, out _, loopExit);
            after = end;
            return stat;
        }
        if (F < T)
            throw new DecompileException("backward condition jump (repeat loops are not rebuilt)", testPc);
        if (F > end)
            throw new DecompileException("condition jumps out of its block", testPc);

        int escapePc = F - 1;
        if (escapePc >= T && Op(Code(escapePc)) == OpCode.Jmp)
        {
            int E = escapePc + 1 + SBx(Code(escapePc));
            bool isBreak = E != exit && IsBreak(E, loopExit);
            if (!isBreak && ((E >= F && E <= end) || E == exit))
            {
                int elseEnd = E >= F && E <= end ? E : end;
                int elseExit = E >= F && E <= end ? E : exit;
                clause.Body = Range(T, escapePc, elseExit, out _, loopExit);
                // the escape jump carries the line of the then part's last token: the 'end' of a block statement there
                if (clause.Body.Statements.Count > 0 && clause.Body.Statements[^1] is IfStat or WhileStat or DoStat or NumericForStat or GenericForStat)
                    clause.Body.Statements[^1].EndLine = Line(escapePc);
                Block elseBlock = Range(F, elseEnd, elseExit, out _, loopExit);
                stat.ElseLine = F < _p.Code.Count ? Line(F) : 0;
                if (elseBlock.Statements.Count == 1 && elseBlock.Statements[0] is IfStat inner)
                {
                    stat.Clauses.AddRange(inner.Clauses);
                    stat.Else = inner.Else;
                    stat.ElseLine = inner.ElseLine;
                }
                else
                {
                    stat.Else = elseBlock;
                }
                after = elseEnd;
                return stat;
            }
        }
        clause.Body = Range(T, F, F, out _, loopExit);
        after = F;
        return stat;
    }

    private Group MakeGroup(int start, int test, Regs regs)
    {
        uint i = Code(test);
        OpCode op = Op(i);
        int a = A(i), b = B(i), c = C(i);
        int jmp = test + 1;
        int target = jmp + 1 + SBx(Code(jmp));
        int line = Line(start);
        Expr jump, noJump;
        switch (op)
        {
            case OpCode.Eq:
                {
                    Expr l = ReadRK(regs, b, test), r = ReadRK(regs, c, test);
                    Expr eq = new BinaryExpr(BinaryOp.Eq, l, r) { Line = l.Line, OpLine = Line(test), EndLine = r.EndLine };
                    Expr ne = new BinaryExpr(BinaryOp.Ne, l, r) { Line = l.Line, OpLine = Line(test), EndLine = r.EndLine };
                    // the jump is taken when (b == c) equals A
                    jump = a != 0 ? eq : ne;
                    noJump = a != 0 ? ne : eq;
                    break;
                }
            case OpCode.Lt:
            case OpCode.Le:
                {
                    Expr l = ReadRK(regs, b, test), r = ReadRK(regs, c, test);
                    // "x > y" is compiled as LT y x (operands swapped, x evaluated first): a constant
                    // on the left, or a left register filled after the right one, tells that form
                    bool swapped = (IsK(b) && !IsK(c)) || (!IsK(b) && !IsK(c) && b > c && !IsLocal(b, test) && !IsLocal(c, test));
                    Expr cmp = swapped
                        ? new BinaryExpr(op == OpCode.Lt ? BinaryOp.Gt : BinaryOp.Ge, r, l) { Line = r.Line, OpLine = Line(test), EndLine = l.EndLine }
                        : new BinaryExpr(op == OpCode.Lt ? BinaryOp.Lt : BinaryOp.Le, l, r) { Line = l.Line, OpLine = Line(test), EndLine = r.EndLine };
                    Expr not = new UnaryExpr(UnaryOp.Not, new ParenExpr(cmp) { Line = cmp.Line, EndLine = cmp.EndLine }) { Line = cmp.Line, EndLine = cmp.EndLine };
                    jump = a != 0 ? cmp : not;
                    noJump = a != 0 ? not : cmp;
                    break;
                }
            case OpCode.Test:
                {
                    Expr e = Read(regs, a, test);
                    Expr not = new UnaryExpr(UnaryOp.Not, e) { Line = e.Line, EndLine = e.EndLine };
                    // the jump is taken when the truth of R(A) equals C
                    jump = c != 0 ? e : not;
                    noJump = c != 0 ? not : e;
                    break;
                }
            default:
                throw new DecompileException($"{op} in a condition is not rebuilt", test);
        }
        return new Group(start, test, target, jump, noJump, line);
    }

    // Each jump of the chain goes to T (after the last group), F (the last group's target) or the start of a later group.
    private static bool ValidChain(List<Group> groups, int count)
    {
        Group last = groups[count - 1];
        int T = last.Test + 2, F = last.Target;
        for (int g = 0; g < count; g++)
        {
            int t = groups[g].Target;
            if (t == T || t == F)
                continue;
            bool inner = false;
            for (int h = g + 1; h < count; h++)
            {
                if (groups[h].Start == t)
                {
                    inner = true;
                    break;
                }
            }
            if (!inner)
                return false;
        }
        return true;
    }

    // The loads of a later condition group: register fills only, up to the test.
    private int? PureLoadsUntilTest(int pc, int end, Regs sim)
    {
        int at = pc;
        while (at < end)
        {
            OpCode op = Op(Code(at));
            if (IsTest(op))
                return at;
            if (op is OpCode.Jmp or OpCode.SetGlobal or OpCode.SetUpval or OpCode.SetTable or OpCode.Return
                or OpCode.TailCall or OpCode.SetList or OpCode.Close or OpCode.Closure or OpCode.NewTable or OpCode.LoadNil)
                return null;
            if (op == OpCode.Call && C(Code(at)) != 2)
                return null;
            if (Instruction.SetsA(op) && IsLocal(A(Code(at)), at))
                return null;
            foreach (LocalVar l in _p.Locals)
            {
                if (l.StartPc == at + 1)
                    return null;
            }
            try
            {
                if (Step(at, sim, out int next) != null)
                    return null;
                at = next;
            }
            catch (DecompileException)
            {
                return null;
            }
        }
        return null;
    }

    private Expr BuildCondition(List<Group> g, int lo, int hi, int fall, int other, bool fallIsTrue)
    {
        int trueLabel = fallIsTrue ? fall : other;
        int falseLabel = fallIsTrue ? other : fall;
        if (lo == hi)
        {
            if (g[hi].Target != other)
                throw new DecompileException("condition jump goes to an unexpected place", g[hi].Test);
            return fallIsTrue ? g[hi].NoJump : g[hi].Jump;
        }
        int t = g[lo].Target;
        if (t == trueLabel)
            return Or(g[lo].Jump, BuildCondition(g, lo + 1, hi, fall, other, fallIsTrue));
        if (t == falseLabel)
            return And(g[lo].NoJump, BuildCondition(g, lo + 1, hi, fall, other, fallIsTrue));
        int m = -1;
        for (int k = lo + 1; k <= hi; k++)
        {
            if (g[k].Start == t)
            {
                m = k;
                break;
            }
        }
        if (m < 0)
            throw new DecompileException("condition jump goes to an unexpected place", g[lo].Test);
        // the subexpression lo .. m-1 goes to t or to one of the outer labels
        int? outer = null;
        for (int k = lo; k < m && outer == null; k++)
        {
            int target = g[k].Target;
            if (target == trueLabel || target == falseLabel)
                outer = target;
        }
        if (outer == null)
            throw new DecompileException("condition is not rebuilt", g[lo].Test);
        Expr rest = BuildCondition(g, m, hi, fall, other, fallIsTrue);
        if (outer == falseLabel)
            return And(BuildCondition(g, lo, m - 1, t, falseLabel, fallIsTrue: true), rest);
        return Or(BuildCondition(g, lo, m - 1, t, trueLabel, fallIsTrue: false), rest);
    }

    // a and (b and c) and (a and b) and c compile alike: chains are kept left-associative, as they are read.
    private static Expr And(Expr l, Expr r) => Join(BinaryOp.And, l, r);

    private static Expr Or(Expr l, Expr r) => Join(BinaryOp.Or, l, r);

    private static Expr Join(BinaryOp op, Expr l, Expr r)
    {
        if (r is BinaryExpr rb && rb.Op == op)
            return new BinaryExpr(op, Join(op, l, rb.Left), rb.Right) { Line = l.Line, OpLine = rb.OpLine, EndLine = rb.EndLine };
        return new BinaryExpr(op, l, r) { Line = l.Line, OpLine = l.EndLine, EndLine = r.EndLine };
    }
}
