using System.Globalization;

namespace QuestScript.Lua.Bytecode;

public enum ConstantKind : byte { Nil = 0, Boolean = 1, Number = 3, String = 4 }

/// <summary>A constant of a function (nil, boolean, number or string).</summary>
public readonly record struct LuaConstant(ConstantKind Kind, double Number, string? String)
{
    public static readonly LuaConstant Nil = new(ConstantKind.Nil, 0, null);
    public static LuaConstant Of(bool b) => new(ConstantKind.Boolean, b ? 1 : 0, null);
    public static LuaConstant Of(double d) => new(ConstantKind.Number, d, null);
    public static LuaConstant Of(string s) => new(ConstantKind.String, 0, s);

    public bool Boolean => Number != 0;

    // Constants are told apart as Lua's table keys are: numbers by value (bit pattern for NaN /
    // signed zero, which luac also keeps apart), strings by content.
    public bool Equals(LuaConstant other) => Kind == other.Kind && Kind switch
    {
        ConstantKind.Number => BitConverter.DoubleToInt64Bits(Number) == BitConverter.DoubleToInt64Bits(other.Number),
        ConstantKind.String => string.Equals(String, other.String, StringComparison.Ordinal),
        ConstantKind.Boolean => Boolean == other.Boolean,
        _ => true,
    };

    public override int GetHashCode() => Kind switch
    {
        ConstantKind.Number => BitConverter.DoubleToInt64Bits(Number).GetHashCode(),
        ConstantKind.String => String!.GetHashCode(StringComparison.Ordinal),
        _ => (int)Kind * 31 + (Boolean ? 1 : 0),
    };

    public override string ToString() => Kind switch
    {
        ConstantKind.Nil => "nil",
        ConstantKind.Boolean => Boolean ? "true" : "false",
        ConstantKind.Number => Number.ToString("R", CultureInfo.InvariantCulture),
        _ => "\"" + String + "\"",
    };
}

/// <summary>A local variable's name and the instructions it is active for (LocVar).</summary>
public readonly record struct LocalVar(string Name, int StartPc, int EndPc);

/// <summary>
/// One compiled function (Lua 5.1 <c>Proto</c>): code, constants, nested functions and the debug
/// information. Mutable: the compiler fills it, the reader rebuilds it from a chunk.
/// </summary>
public sealed class Proto
{
    /// <summary>The chunk name ("@file.lua", "=(luac)"); null when it is the parent function's.</summary>
    public string? Source { get; set; }
    public int LineDefined { get; set; }
    public int LastLineDefined { get; set; }
    public int UpvalueCount { get; set; }
    public int ParameterCount { get; set; }
    /// <summary>VARARG_HASARG 1, VARARG_ISVARARG 2, VARARG_NEEDSARG 4.</summary>
    public int VarargFlags { get; set; }
    public int MaxStackSize { get; set; }
    public List<uint> Code { get; } = [];
    public List<LuaConstant> Constants { get; } = [];
    public List<Proto> Functions { get; } = [];
    /// <summary>The source line of each instruction (empty in a stripped chunk).</summary>
    public List<int> LineInfo { get; } = [];
    public List<LocalVar> Locals { get; } = [];
    public List<string> UpvalueNames { get; } = [];

    public bool IsVararg => (VarargFlags & 2) != 0;

    /// <summary>The name of the local in register <paramref name="register"/> at <paramref name="pc"/> (luaF_getlocalname).</summary>
    public string? GetLocalName(int register, int pc)
    {
        int n = register + 1;
        foreach (LocalVar local in Locals)
        {
            if (local.StartPc > pc)
                break;
            if (pc < local.EndPc && --n == 0)
                return local.Name;
        }
        return null;
    }

    public int GetLine(int pc) => pc >= 0 && pc < LineInfo.Count ? LineInfo[pc] : 0;

    /// <summary>The source of this function: its own, else the parent's.</summary>
    public string? EffectiveSource(string? parentSource) => Source ?? parentSource;
}
