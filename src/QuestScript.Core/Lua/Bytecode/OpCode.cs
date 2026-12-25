namespace QuestScript.Lua.Bytecode;

/// <summary>The Lua 5.1 instruction set (lopcodes.h), in its numeric order.</summary>
public enum OpCode : byte
{
    Move, LoadK, LoadBool, LoadNil, GetUpval, GetGlobal, GetTable, SetGlobal, SetUpval, SetTable,
    NewTable, Self, Add, Sub, Mul, Div, Mod, Pow, Unm, Not, Len, Concat, Jmp, Eq, Lt, Le, Test,
    TestSet, Call, TailCall, Return, ForLoop, ForPrep, TForLoop, SetList, Close, Closure, VarArg,
}

/// <summary>
/// The fields of a Lua 5.1 instruction (lopcodes.h): op in bits 0-5, A in 6-13, C in 14-22,
/// B in 23-31; Bx is B and C together, sBx is Bx minus <see cref="MaxArgSBx"/>.
/// </summary>
public static class Instruction
{
    public const int MaxArgBx = (1 << 18) - 1;
    public const int MaxArgSBx = MaxArgBx >> 1;
    public const int MaxArgA = 255;
    public const int MaxArgB = 511;
    public const int MaxArgC = 511;
    /// <summary>Bit of an RK operand that marks a constant index.</summary>
    public const int BitRK = 1 << 8;
    public const int MaxIndexRK = BitRK - 1;
    /// <summary>The sBx of a jump that goes nowhere yet (the end of a jump list).</summary>
    public const int NoJump = -1;
    /// <summary>Fields per flush of SETLIST (LFIELDS_PER_FLUSH).</summary>
    public const int FieldsPerFlush = 50;

    public static OpCode Op(uint i) => (OpCode)(i & 0x3F);
    public static int A(uint i) => (int)((i >> 6) & 0xFF);
    public static int B(uint i) => (int)(i >> 23);
    public static int C(uint i) => (int)((i >> 14) & 0x1FF);
    public static int Bx(uint i) => (int)(i >> 14);
    public static int SBx(uint i) => Bx(i) - MaxArgSBx;

    public static bool IsK(int rk) => (rk & BitRK) != 0;
    public static int IndexK(int rk) => rk & ~BitRK;
    public static int RKAsK(int index) => index | BitRK;

    public static uint ABC(OpCode op, int a, int b, int c) =>
        (uint)op | (uint)a << 6 | (uint)b << 23 | (uint)c << 14;

    public static uint ABx(OpCode op, int a, int bx) => (uint)op | (uint)a << 6 | (uint)bx << 14;

    public static uint AsBx(OpCode op, int a, int sbx) => ABx(op, a, sbx + MaxArgSBx);

    public static uint SetA(uint i, int a) => (i & ~(0xFFu << 6)) | (uint)a << 6;
    public static uint SetB(uint i, int b) => (i & ~(0x1FFu << 23)) | (uint)b << 23;
    public static uint SetC(uint i, int c) => (i & ~(0x1FFu << 14)) | (uint)c << 14;
    public static uint SetBx(uint i, int bx) => (i & 0x3FFF) | (uint)bx << 14;
    public static uint SetSBx(uint i, int sbx) => SetBx(i, sbx + MaxArgSBx);

    /// <summary>The instruction format of an opcode (iABC, iABx or iAsBx).</summary>
    public static OpMode Mode(OpCode op) => op switch
    {
        OpCode.LoadK or OpCode.GetGlobal or OpCode.SetGlobal or OpCode.Closure => OpMode.ABx,
        OpCode.Jmp or OpCode.ForLoop or OpCode.ForPrep => OpMode.AsBx,
        _ => OpMode.ABC,
    };

    /// <summary>A test instruction: the next instruction is the jump it skips (testTMode).</summary>
    public static bool IsTest(OpCode op) =>
        op is OpCode.Eq or OpCode.Lt or OpCode.Le or OpCode.Test or OpCode.TestSet or OpCode.TForLoop;

    /// <summary>The instruction sets register A (testAMode).</summary>
    public static bool SetsA(OpCode op) => op switch
    {
        OpCode.SetGlobal or OpCode.SetUpval or OpCode.SetTable or OpCode.Jmp or OpCode.Eq or OpCode.Lt
            or OpCode.Le or OpCode.Test or OpCode.Return or OpCode.SetList or OpCode.Close => false,
        _ => true,
    };
}

public enum OpMode { ABC, ABx, AsBx }
