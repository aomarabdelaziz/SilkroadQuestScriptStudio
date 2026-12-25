using QuestScript.Lua.Bytecode;
using static QuestScript.Lua.Bytecode.Instruction;

namespace QuestScript.Lua.Compiler;

public sealed class LuaCompileException(string message, int line) : Exception($"line {line}: {message}")
{
    public int Line { get; } = line;
}

/// <summary>expkind of lparser.h.</summary>
internal enum ExpKind
{
    Void, Nil, True, False, K, KNum, Local, Upval, Global, Indexed, Jmp, Relocable, NonReloc, Call, Vararg,
}

/// <summary>expdesc: an expression being compiled, with its true / false jump lists.</summary>
internal sealed class ExpDesc
{
    public ExpKind K;
    public int Info;
    public int Aux;
    public double NVal;
    public int T = NoJump;
    public int F = NoJump;

    public ExpDesc() { }

    public ExpDesc(ExpKind k, int info)
    {
        K = k;
        Info = info;
    }

    public void Init(ExpKind k, int info)
    {
        K = k;
        Info = info;
        Aux = 0;
        NVal = 0;
        T = F = NoJump;
    }

    public void CopyFrom(ExpDesc o)
    {
        K = o.K;
        Info = o.Info;
        Aux = o.Aux;
        NVal = o.NVal;
        T = o.T;
        F = o.F;
    }

    public bool HasJumps => T != F;
    public bool HasMultRet => K is ExpKind.Call or ExpKind.Vararg;
}

/// <summary>BlockCnt: a block's active locals, break list and whether a local of it is an upvalue.</summary>
internal sealed class BlockCnt
{
    public BlockCnt? Previous;
    public int BreakList = NoJump;
    public int ActiveVars;
    public bool Upval;
    public bool IsBreakable;
}

/// <summary>
/// FuncState and lcode.c: the code generator of one function. A port of Lua 5.1.5's, so the code,
/// the constant order, the registers and the jumps are those luac makes.
/// </summary>
internal sealed class FuncState
{
    public const int NoReg = MaxArgA;
    public const int MultRet = -1;
    private const int MaxStack = 250;
    private const int MaxVars = 200;
    private const int MaxUpvalues = 60;

    private sealed class ConstantComparer : IEqualityComparer<LuaConstant>
    {
        public static readonly ConstantComparer Instance = new();

        // Keys of a Lua table: numbers by value (0 and -0 are one key), strings by content.
        public bool Equals(LuaConstant a, LuaConstant b) => a.Kind == b.Kind && a.Kind switch
        {
            ConstantKind.Number => a.Number == b.Number,
            ConstantKind.String => string.Equals(a.String, b.String, StringComparison.Ordinal),
            ConstantKind.Boolean => a.Boolean == b.Boolean,
            _ => true,
        };

        public int GetHashCode(LuaConstant k) => k.Kind switch
        {
            ConstantKind.Number => (k.Number == 0 ? 0.0 : k.Number).GetHashCode(),
            ConstantKind.String => k.String!.GetHashCode(StringComparison.Ordinal),
            _ => (int)k.Kind * 31 + (k.Boolean ? 1 : 0),
        };
    }

    public readonly Proto F = new() { MaxStackSize = 2 };
    public readonly FuncState? Prev;
    private readonly Func<int> _lastLine;
    private readonly Dictionary<LuaConstant, int> _constants = new(ConstantComparer.Instance);
    public BlockCnt? Bl;
    public int Pc => F.Code.Count;
    public int LastTarget = -1;
    public int Jpc = NoJump;
    public int FreeReg;
    public int ActiveVars;
    public readonly List<int> ActVar = [];
    public readonly List<(ExpKind K, int Info)> Upvalues = [];

    public FuncState(FuncState? prev, Func<int> lastLine)
    {
        Prev = prev;
        _lastLine = lastLine;
    }

    public LuaCompileException Error(string message) => new(message, _lastLine());

    // ------------------------------------------------------------ code

    private int Code(uint i, int line)
    {
        DischargeJpc();
        F.Code.Add(i);
        F.LineInfo.Add(line);
        return F.Code.Count - 1;
    }

    public int CodeABC(OpCode o, int a, int b, int c) => Code(ABC(o, a, b, c), _lastLine());
    public int CodeABx(OpCode o, int a, int bx) => Code(ABx(o, a, bx), _lastLine());
    public int CodeAsBx(OpCode o, int a, int sbx) => CodeABx(o, a, sbx + MaxArgSBx);
    public void CodeRaw(uint word) => Code(word, _lastLine());

    public void FixLine(int line) => F.LineInfo[Pc - 1] = line;

    public uint GetCode(ExpDesc e) => F.Code[e.Info];
    public void SetCode(ExpDesc e, uint i) => F.Code[e.Info] = i;

    public void Nil(int from, int n)
    {
        if (Pc > LastTarget)
        {
            if (Pc == 0)
            {
                if (from >= ActiveVars)
                    return;
            }
            else
            {
                uint previous = F.Code[Pc - 1];
                if (Op(previous) == OpCode.LoadNil)
                {
                    int pfrom = A(previous), pto = B(previous);
                    if (pfrom <= from && from <= pto + 1)
                    {
                        if (from + n - 1 > pto)
                            F.Code[Pc - 1] = SetB(previous, from + n - 1);
                        return;
                    }
                }
            }
        }
        CodeABC(OpCode.LoadNil, from, from + n - 1, 0);
    }

    public int Jump()
    {
        int jpc = Jpc;
        Jpc = NoJump;
        int j = CodeAsBx(OpCode.Jmp, 0, NoJump);
        Concat(ref j, jpc);
        return j;
    }

    public void Ret(int first, int nret) => CodeABC(OpCode.Return, first, nret + 1, 0);

    private int CondJump(OpCode op, int a, int b, int c)
    {
        CodeABC(op, a, b, c);
        return Jump();
    }

    private void FixJump(int pc, int dest)
    {
        int offset = dest - (pc + 1);
        if (Math.Abs(offset) > MaxArgSBx)
            throw Error("control structure too long");
        F.Code[pc] = SetSBx(F.Code[pc], offset);
    }

    public int GetLabel()
    {
        LastTarget = Pc;
        return Pc;
    }

    private int GetJump(int pc)
    {
        int offset = SBx(F.Code[pc]);
        return offset == NoJump ? NoJump : pc + 1 + offset;
    }

    private int GetJumpControl(int pc) => pc >= 1 && IsTest(Op(F.Code[pc - 1])) ? pc - 1 : pc;

    private bool NeedValue(int list)
    {
        for (; list != NoJump; list = GetJump(list))
        {
            if (Op(F.Code[GetJumpControl(list)]) != OpCode.TestSet)
                return true;
        }
        return false;
    }

    private bool PatchTestReg(int node, int reg)
    {
        int at = GetJumpControl(node);
        uint i = F.Code[at];
        if (Op(i) != OpCode.TestSet)
            return false;
        if (reg != NoReg && reg != B(i))
            F.Code[at] = SetA(i, reg);
        else
            F.Code[at] = ABC(OpCode.Test, B(i), 0, C(i));
        return true;
    }

    private void RemoveValues(int list)
    {
        for (; list != NoJump; list = GetJump(list))
            PatchTestReg(list, NoReg);
    }

    private void PatchListAux(int list, int vtarget, int reg, int dtarget)
    {
        while (list != NoJump)
        {
            int next = GetJump(list);
            if (PatchTestReg(list, reg))
                FixJump(list, vtarget);
            else
                FixJump(list, dtarget);
            list = next;
        }
    }

    private void DischargeJpc()
    {
        PatchListAux(Jpc, Pc, NoReg, Pc);
        Jpc = NoJump;
    }

    public void PatchList(int list, int target)
    {
        if (target == Pc)
            PatchToHere(list);
        else
            PatchListAux(list, target, NoReg, target);
    }

    public void PatchToHere(int list)
    {
        GetLabel();
        Concat(ref Jpc, list);
    }

    public void Concat(ref int l1, int l2)
    {
        if (l2 == NoJump)
            return;
        if (l1 == NoJump)
        {
            l1 = l2;
            return;
        }
        int list = l1, next;
        while ((next = GetJump(list)) != NoJump)
            list = next;
        FixJump(list, l2);
    }

    // ------------------------------------------------------------ registers and constants

    public void CheckStack(int n)
    {
        int newStack = FreeReg + n;
        if (newStack > F.MaxStackSize)
        {
            if (newStack >= MaxStack)
                throw Error("function or expression too complex");
            F.MaxStackSize = newStack;
        }
    }

    public void ReserveRegs(int n)
    {
        CheckStack(n);
        FreeReg += n;
    }

    private void FreeRegister(int reg)
    {
        if (!IsK(reg) && reg >= ActiveVars)
            FreeReg--;
    }

    private void FreeExp(ExpDesc e)
    {
        if (e.K == ExpKind.NonReloc)
            FreeRegister(e.Info);
    }

    private int AddK(LuaConstant k)
    {
        if (_constants.TryGetValue(k, out int index))
            return index;
        index = F.Constants.Count;
        F.Constants.Add(k);
        _constants[k] = index;
        return index;
    }

    public int StringK(string s) => AddK(LuaConstant.Of(s));
    public int NumberK(double r) => AddK(LuaConstant.Of(r));
    private int BoolK(bool b) => AddK(LuaConstant.Of(b));
    private int NilK() => AddK(LuaConstant.Nil);

    // ------------------------------------------------------------ expressions

    public void SetReturns(ExpDesc e, int nresults)
    {
        if (e.K == ExpKind.Call)
        {
            SetCode(e, SetC(GetCode(e), nresults + 1));
        }
        else if (e.K == ExpKind.Vararg)
        {
            SetCode(e, SetB(GetCode(e), nresults + 1));
            SetCode(e, SetA(GetCode(e), FreeReg));
            ReserveRegs(1);
        }
    }

    public void SetMultRet(ExpDesc e) => SetReturns(e, MultRet);

    public void SetOneRet(ExpDesc e)
    {
        if (e.K == ExpKind.Call)
        {
            e.K = ExpKind.NonReloc;
            e.Info = A(GetCode(e));
        }
        else if (e.K == ExpKind.Vararg)
        {
            SetCode(e, SetB(GetCode(e), 2));
            e.K = ExpKind.Relocable;
        }
    }

    public void DischargeVars(ExpDesc e)
    {
        switch (e.K)
        {
            case ExpKind.Local:
                e.K = ExpKind.NonReloc;
                break;
            case ExpKind.Upval:
                e.Info = CodeABC(OpCode.GetUpval, 0, e.Info, 0);
                e.K = ExpKind.Relocable;
                break;
            case ExpKind.Global:
                e.Info = CodeABx(OpCode.GetGlobal, 0, e.Info);
                e.K = ExpKind.Relocable;
                break;
            case ExpKind.Indexed:
                FreeRegister(e.Aux);
                FreeRegister(e.Info);
                e.Info = CodeABC(OpCode.GetTable, 0, e.Info, e.Aux);
                e.K = ExpKind.Relocable;
                break;
            case ExpKind.Vararg:
            case ExpKind.Call:
                SetOneRet(e);
                break;
        }
    }

    private int CodeLabel(int a, int b, int jump)
    {
        GetLabel();
        return CodeABC(OpCode.LoadBool, a, b, jump);
    }

    private void Discharge2Reg(ExpDesc e, int reg)
    {
        DischargeVars(e);
        switch (e.K)
        {
            case ExpKind.Nil:
                Nil(reg, 1);
                break;
            case ExpKind.False:
            case ExpKind.True:
                CodeABC(OpCode.LoadBool, reg, e.K == ExpKind.True ? 1 : 0, 0);
                break;
            case ExpKind.K:
                CodeABx(OpCode.LoadK, reg, e.Info);
                break;
            case ExpKind.KNum:
                CodeABx(OpCode.LoadK, reg, NumberK(e.NVal));
                break;
            case ExpKind.Relocable:
                SetCode(e, SetA(GetCode(e), reg));
                break;
            case ExpKind.NonReloc:
                if (reg != e.Info)
                    CodeABC(OpCode.Move, reg, e.Info, 0);
                break;
            default:
                return; // Void or Jmp: nothing to do
        }
        e.Info = reg;
        e.K = ExpKind.NonReloc;
    }

    private void Discharge2AnyReg(ExpDesc e)
    {
        if (e.K != ExpKind.NonReloc)
        {
            ReserveRegs(1);
            Discharge2Reg(e, FreeReg - 1);
        }
    }

    private void Exp2Reg(ExpDesc e, int reg)
    {
        Discharge2Reg(e, reg);
        if (e.K == ExpKind.Jmp)
            Concat(ref e.T, e.Info);
        if (e.HasJumps)
        {
            int pf = NoJump, pt = NoJump;
            if (NeedValue(e.T) || NeedValue(e.F))
            {
                int fj = e.K == ExpKind.Jmp ? NoJump : Jump();
                pf = CodeLabel(reg, 0, 1);
                pt = CodeLabel(reg, 1, 0);
                PatchToHere(fj);
            }
            int final = GetLabel();
            PatchListAux(e.F, final, reg, pf);
            PatchListAux(e.T, final, reg, pt);
        }
        e.F = e.T = NoJump;
        e.Info = reg;
        e.K = ExpKind.NonReloc;
    }

    public void Exp2NextReg(ExpDesc e)
    {
        DischargeVars(e);
        FreeExp(e);
        ReserveRegs(1);
        Exp2Reg(e, FreeReg - 1);
    }

    public int Exp2AnyReg(ExpDesc e)
    {
        DischargeVars(e);
        if (e.K == ExpKind.NonReloc)
        {
            if (!e.HasJumps)
                return e.Info;
            if (e.Info >= ActiveVars)
            {
                Exp2Reg(e, e.Info);
                return e.Info;
            }
        }
        Exp2NextReg(e);
        return e.Info;
    }

    public void Exp2Val(ExpDesc e)
    {
        if (e.HasJumps)
            Exp2AnyReg(e);
        else
            DischargeVars(e);
    }

    public int Exp2RK(ExpDesc e)
    {
        Exp2Val(e);
        switch (e.K)
        {
            case ExpKind.KNum:
            case ExpKind.True:
            case ExpKind.False:
            case ExpKind.Nil:
                if (F.Constants.Count <= MaxIndexRK)
                {
                    e.Info = e.K == ExpKind.Nil ? NilK() : e.K == ExpKind.KNum ? NumberK(e.NVal) : BoolK(e.K == ExpKind.True);
                    e.K = ExpKind.K;
                    return RKAsK(e.Info);
                }
                break;
            case ExpKind.K:
                if (e.Info <= MaxIndexRK)
                    return RKAsK(e.Info);
                break;
        }
        return Exp2AnyReg(e);
    }

    public void StoreVar(ExpDesc var, ExpDesc ex)
    {
        switch (var.K)
        {
            case ExpKind.Local:
                FreeExp(ex);
                Exp2Reg(ex, var.Info);
                return;
            case ExpKind.Upval:
                {
                    int e = Exp2AnyReg(ex);
                    CodeABC(OpCode.SetUpval, e, var.Info, 0);
                    break;
                }
            case ExpKind.Global:
                {
                    int e = Exp2AnyReg(ex);
                    CodeABx(OpCode.SetGlobal, e, var.Info);
                    break;
                }
            case ExpKind.Indexed:
                {
                    int e = Exp2RK(ex);
                    CodeABC(OpCode.SetTable, var.Info, var.Aux, e);
                    break;
                }
            default:
                throw Error("syntax error");
        }
        FreeExp(ex);
    }

    public void Self(ExpDesc e, ExpDesc key)
    {
        Exp2AnyReg(e);
        FreeExp(e);
        int func = FreeReg;
        ReserveRegs(2);
        CodeABC(OpCode.Self, func, e.Info, Exp2RK(key));
        FreeExp(key);
        e.Info = func;
        e.K = ExpKind.NonReloc;
    }

    private void InvertJump(ExpDesc e)
    {
        int at = GetJumpControl(e.Info);
        F.Code[at] = SetA(F.Code[at], A(F.Code[at]) == 0 ? 1 : 0);
    }

    private int JumpOnCond(ExpDesc e, int cond)
    {
        if (e.K == ExpKind.Relocable)
        {
            uint ie = GetCode(e);
            if (Op(ie) == OpCode.Not)
            {
                F.Code.RemoveAt(Pc - 1);
                F.LineInfo.RemoveAt(F.LineInfo.Count - 1);
                return CondJump(OpCode.Test, B(ie), 0, cond == 0 ? 1 : 0);
            }
        }
        Discharge2AnyReg(e);
        FreeExp(e);
        return CondJump(OpCode.TestSet, NoReg, e.Info, cond);
    }

    public void GoIfTrue(ExpDesc e)
    {
        int pc;
        DischargeVars(e);
        switch (e.K)
        {
            case ExpKind.K:
            case ExpKind.KNum:
            case ExpKind.True:
                pc = NoJump;
                break;
            case ExpKind.False:
                pc = Jump();
                break;
            case ExpKind.Jmp:
                InvertJump(e);
                pc = e.Info;
                break;
            default:
                pc = JumpOnCond(e, 0);
                break;
        }
        Concat(ref e.F, pc);
        PatchToHere(e.T);
        e.T = NoJump;
    }

    private void GoIfFalse(ExpDesc e)
    {
        int pc;
        DischargeVars(e);
        switch (e.K)
        {
            case ExpKind.Nil:
            case ExpKind.False:
                pc = NoJump;
                break;
            case ExpKind.True:
                pc = Jump();
                break;
            case ExpKind.Jmp:
                pc = e.Info;
                break;
            default:
                pc = JumpOnCond(e, 1);
                break;
        }
        Concat(ref e.T, pc);
        PatchToHere(e.F);
        e.F = NoJump;
    }

    private void CodeNot(ExpDesc e)
    {
        DischargeVars(e);
        switch (e.K)
        {
            case ExpKind.Nil:
            case ExpKind.False:
                e.K = ExpKind.True;
                break;
            case ExpKind.K:
            case ExpKind.KNum:
            case ExpKind.True:
                e.K = ExpKind.False;
                break;
            case ExpKind.Jmp:
                InvertJump(e);
                break;
            case ExpKind.Relocable:
            case ExpKind.NonReloc:
                Discharge2AnyReg(e);
                FreeExp(e);
                e.Info = CodeABC(OpCode.Not, 0, e.Info, 0);
                e.K = ExpKind.Relocable;
                break;
            default:
                throw Error("cannot negate this expression");
        }
        (e.F, e.T) = (e.T, e.F);
        RemoveValues(e.F);
        RemoveValues(e.T);
    }

    public void Indexed(ExpDesc t, ExpDesc k)
    {
        t.Aux = Exp2RK(k);
        t.K = ExpKind.Indexed;
    }

    private static bool IsNumeral(ExpDesc e) => e.K == ExpKind.KNum && e.T == NoJump && e.F == NoJump;

    private static bool ConstFolding(OpCode op, ExpDesc e1, ExpDesc e2)
    {
        if (!IsNumeral(e1) || !IsNumeral(e2))
            return false;
        double v1 = e1.NVal, v2 = e2.NVal, r;
        switch (op)
        {
            case OpCode.Add: r = v1 + v2; break;
            case OpCode.Sub: r = v1 - v2; break;
            case OpCode.Mul: r = v1 * v2; break;
            case OpCode.Div:
                if (v2 == 0)
                    return false;
                r = v1 / v2;
                break;
            case OpCode.Mod:
                if (v2 == 0)
                    return false;
                r = v1 - Math.Floor(v1 / v2) * v2;
                break;
            case OpCode.Pow: r = Math.Pow(v1, v2); break;
            case OpCode.Unm: r = -v1; break;
            default: return false; // Len
        }
        if (double.IsNaN(r))
            return false;
        e1.NVal = r;
        return true;
    }

    private void CodeArith(OpCode op, ExpDesc e1, ExpDesc e2)
    {
        if (ConstFolding(op, e1, e2))
            return;
        int o2 = op != OpCode.Unm && op != OpCode.Len ? Exp2RK(e2) : 0;
        int o1 = Exp2RK(e1);
        if (o1 > o2)
        {
            FreeExp(e1);
            FreeExp(e2);
        }
        else
        {
            FreeExp(e2);
            FreeExp(e1);
        }
        e1.Info = CodeABC(op, 0, o1, o2);
        e1.K = ExpKind.Relocable;
    }

    private void CodeComp(OpCode op, int cond, ExpDesc e1, ExpDesc e2)
    {
        int o1 = Exp2RK(e1);
        int o2 = Exp2RK(e2);
        FreeExp(e2);
        FreeExp(e1);
        if (cond == 0 && op != OpCode.Eq)
        {
            (o1, o2) = (o2, o1);
            cond = 1;
        }
        e1.Info = CondJump(op, cond, o1, o2);
        e1.K = ExpKind.Jmp;
    }

    public void Prefix(Syntax.UnaryOp op, ExpDesc e)
    {
        var e2 = new ExpDesc(ExpKind.KNum, 0);
        switch (op)
        {
            case Syntax.UnaryOp.Minus:
                if (!IsNumeral(e))
                    Exp2AnyReg(e);
                CodeArith(OpCode.Unm, e, e2);
                break;
            case Syntax.UnaryOp.Not:
                CodeNot(e);
                break;
            case Syntax.UnaryOp.Length:
                Exp2AnyReg(e);
                CodeArith(OpCode.Len, e, e2);
                break;
        }
    }

    public void Infix(Syntax.BinaryOp op, ExpDesc v)
    {
        switch (op)
        {
            case Syntax.BinaryOp.And:
                GoIfTrue(v);
                break;
            case Syntax.BinaryOp.Or:
                GoIfFalse(v);
                break;
            case Syntax.BinaryOp.Concat:
                Exp2NextReg(v);
                break;
            case Syntax.BinaryOp.Add:
            case Syntax.BinaryOp.Sub:
            case Syntax.BinaryOp.Mul:
            case Syntax.BinaryOp.Div:
            case Syntax.BinaryOp.Mod:
            case Syntax.BinaryOp.Pow:
                if (!IsNumeral(v))
                    Exp2RK(v);
                break;
            default:
                Exp2RK(v);
                break;
        }
    }

    public void Posfix(Syntax.BinaryOp op, ExpDesc e1, ExpDesc e2)
    {
        switch (op)
        {
            case Syntax.BinaryOp.And:
                DischargeVars(e2);
                Concat(ref e2.F, e1.F);
                e1.CopyFrom(e2);
                break;
            case Syntax.BinaryOp.Or:
                DischargeVars(e2);
                Concat(ref e2.T, e1.T);
                e1.CopyFrom(e2);
                break;
            case Syntax.BinaryOp.Concat:
                Exp2Val(e2);
                if (e2.K == ExpKind.Relocable && Op(GetCode(e2)) == OpCode.Concat)
                {
                    FreeExp(e1);
                    SetCode(e2, SetB(GetCode(e2), e1.Info));
                    e1.K = ExpKind.Relocable;
                    e1.Info = e2.Info;
                }
                else
                {
                    Exp2NextReg(e2);
                    CodeArith(OpCode.Concat, e1, e2);
                }
                break;
            case Syntax.BinaryOp.Add: CodeArith(OpCode.Add, e1, e2); break;
            case Syntax.BinaryOp.Sub: CodeArith(OpCode.Sub, e1, e2); break;
            case Syntax.BinaryOp.Mul: CodeArith(OpCode.Mul, e1, e2); break;
            case Syntax.BinaryOp.Div: CodeArith(OpCode.Div, e1, e2); break;
            case Syntax.BinaryOp.Mod: CodeArith(OpCode.Mod, e1, e2); break;
            case Syntax.BinaryOp.Pow: CodeArith(OpCode.Pow, e1, e2); break;
            case Syntax.BinaryOp.Eq: CodeComp(OpCode.Eq, 1, e1, e2); break;
            case Syntax.BinaryOp.Ne: CodeComp(OpCode.Eq, 0, e1, e2); break;
            case Syntax.BinaryOp.Lt: CodeComp(OpCode.Lt, 1, e1, e2); break;
            case Syntax.BinaryOp.Le: CodeComp(OpCode.Le, 1, e1, e2); break;
            case Syntax.BinaryOp.Gt: CodeComp(OpCode.Lt, 0, e1, e2); break;
            case Syntax.BinaryOp.Ge: CodeComp(OpCode.Le, 0, e1, e2); break;
        }
    }

    public void SetList(int b, int nelems, int toStore)
    {
        int c = (nelems - 1) / FieldsPerFlush + 1;
        int bb = toStore == MultRet ? 0 : toStore;
        if (c <= MaxArgC)
        {
            CodeABC(OpCode.SetList, b, bb, c);
        }
        else
        {
            CodeABC(OpCode.SetList, b, bb, 0);
            CodeRaw((uint)c);
        }
        FreeReg = b + 1;
    }

    // ------------------------------------------------------------ locals and upvalues

    public LocalVar GetLocVar(int i) => F.Locals[ActVar[i]];

    public void NewLocalVar(string name, int n)
    {
        if (ActiveVars + n + 1 > MaxVars)
            throw Error($"too many local variables (limit is {MaxVars})");
        F.Locals.Add(new LocalVar(name, 0, 0));
        int index = ActiveVars + n;
        while (ActVar.Count <= index)
            ActVar.Add(0);
        ActVar[index] = F.Locals.Count - 1;
    }

    public void AdjustLocalVars(int nvars)
    {
        ActiveVars += nvars;
        for (; nvars > 0; nvars--)
        {
            int at = ActVar[ActiveVars - nvars];
            F.Locals[at] = F.Locals[at] with { StartPc = Pc };
        }
    }

    public void RemoveVars(int toLevel)
    {
        while (ActiveVars > toLevel)
        {
            int at = ActVar[--ActiveVars];
            F.Locals[at] = F.Locals[at] with { EndPc = Pc };
        }
    }

    public void SetLocalStartPc(int activeIndex, int pc)
    {
        int at = ActVar[activeIndex];
        F.Locals[at] = F.Locals[at] with { StartPc = pc };
    }

    private int IndexUpvalue(string name, ExpDesc v)
    {
        for (int i = 0; i < Upvalues.Count; i++)
        {
            if (Upvalues[i].K == v.K && Upvalues[i].Info == v.Info)
                return i;
        }
        if (Upvalues.Count >= MaxUpvalues)
            throw Error($"too many upvalues (limit is {MaxUpvalues})");
        Upvalues.Add((v.K, v.Info));
        F.UpvalueNames.Add(name);
        F.UpvalueCount = Upvalues.Count;
        return Upvalues.Count - 1;
    }

    private int SearchVar(string n)
    {
        for (int i = ActiveVars - 1; i >= 0; i--)
        {
            if (GetLocVar(i).Name == n)
                return i;
        }
        return -1;
    }

    private void MarkUpval(int level)
    {
        BlockCnt? bl = Bl;
        while (bl != null && bl.ActiveVars > level)
            bl = bl.Previous;
        if (bl != null)
            bl.Upval = true;
    }

    public static ExpKind SingleVarAux(FuncState? fs, string n, ExpDesc var, bool isBase)
    {
        if (fs == null)
        {
            var.Init(ExpKind.Global, NoReg);
            return ExpKind.Global;
        }
        int v = fs.SearchVar(n);
        if (v >= 0)
        {
            var.Init(ExpKind.Local, v);
            if (!isBase)
                fs.MarkUpval(v);
            return ExpKind.Local;
        }
        if (SingleVarAux(fs.Prev, n, var, false) == ExpKind.Global)
            return ExpKind.Global;
        var.Info = fs.IndexUpvalue(n, var);
        var.K = ExpKind.Upval;
        return ExpKind.Upval;
    }

    // ------------------------------------------------------------ blocks

    public void EnterBlock(BlockCnt bl, bool isBreakable)
    {
        bl.BreakList = NoJump;
        bl.IsBreakable = isBreakable;
        bl.ActiveVars = ActiveVars;
        bl.Upval = false;
        bl.Previous = Bl;
        Bl = bl;
    }

    public void LeaveBlock()
    {
        BlockCnt bl = Bl!;
        Bl = bl.Previous;
        RemoveVars(bl.ActiveVars);
        if (bl.Upval)
            CodeABC(OpCode.Close, bl.ActiveVars, 0, 0);
        FreeReg = ActiveVars;
        PatchToHere(bl.BreakList);
    }

    /// <summary>luaO_int2fb: the "floating point byte" of a table size.</summary>
    public static int Int2Fb(int x)
    {
        int e = 0;
        uint ux = (uint)x;
        while (ux >= 16)
        {
            ux = (ux + 1) >> 1;
            e++;
        }
        return ux < 8 ? (int)ux : ((e + 1) << 3) | ((int)ux - 8);
    }
}
