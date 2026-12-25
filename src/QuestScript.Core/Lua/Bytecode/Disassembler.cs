using System.Text;

namespace QuestScript.Lua.Bytecode;

/// <summary>A luac -l style listing of a function and its nested functions.</summary>
public static class Disassembler
{
    public static string List(Proto p, string? parentSource = null)
    {
        var sb = new StringBuilder();
        List(p, parentSource, sb, "main");
        return sb.ToString();
    }

    private static void List(Proto p, string? parentSource, StringBuilder sb, string name)
    {
        string source = p.EffectiveSource(parentSource) ?? "?";
        sb.Append($"; function {name} <{source}:{p.LineDefined},{p.LastLineDefined}> ")
          .Append($"{p.ParameterCount}{(p.IsVararg ? "+" : "")} params, {p.MaxStackSize} slots, {p.UpvalueCount} upvalues, ")
          .Append($"{p.Locals.Count} locals, {p.Constants.Count} constants, {p.Functions.Count} functions\n");
        for (int pc = 0; pc < p.Code.Count; pc++)
        {
            uint i = p.Code[pc];
            OpCode op = Instruction.Op(i);
            int a = Instruction.A(i), b = Instruction.B(i), c = Instruction.C(i);
            string line = p.LineInfo.Count > pc ? $"[{p.LineInfo[pc]}]" : "[-]";
            string args = Instruction.Mode(op) switch
            {
                OpMode.ABx => $"{a} {Instruction.Bx(i)}",
                OpMode.AsBx => $"{a} {Instruction.SBx(i)}",
                _ => $"{a} {b} {c}",
            };
            string comment = Comment(p, op, i, pc);
            sb.Append($"  {pc + 1,5} {line,-7} {op.ToString().ToUpperInvariant(),-9} {args,-12}");
            if (comment.Length > 0)
                sb.Append("; ").Append(comment);
            sb.Append('\n');
        }
        for (int f = 0; f < p.Functions.Count; f++)
        {
            sb.Append('\n');
            List(p.Functions[f], p.EffectiveSource(parentSource), sb, $"{name}.{f}");
        }
    }

    private static string Comment(Proto p, OpCode op, uint i, int pc)
    {
        int a = Instruction.A(i), b = Instruction.B(i), c = Instruction.C(i);
        string K(int index) => index < p.Constants.Count ? p.Constants[index].ToString() : "?";
        string RK(int rk) => Instruction.IsK(rk) ? K(Instruction.IndexK(rk)) : "-";
        switch (op)
        {
            case OpCode.LoadK:
            case OpCode.GetGlobal:
            case OpCode.SetGlobal:
                return K(Instruction.Bx(i));
            case OpCode.GetTable:
            case OpCode.Self:
                return Instruction.IsK(c) ? RK(c) : "";
            case OpCode.SetTable:
            case OpCode.Add: case OpCode.Sub: case OpCode.Mul: case OpCode.Div: case OpCode.Mod: case OpCode.Pow:
            case OpCode.Eq: case OpCode.Lt: case OpCode.Le:
                return Instruction.IsK(b) || Instruction.IsK(c) ? $"{RK(b)} {RK(c)}" : "";
            case OpCode.Jmp:
            case OpCode.ForLoop:
            case OpCode.ForPrep:
                return $"to {pc + 2 + Instruction.SBx(i)}";
            case OpCode.Closure:
                return $"function {Instruction.Bx(i)}";
            default:
                return "";
        }
    }
}
