namespace QuestScript.Lua.Bytecode;

/// <summary>Compares two compiled functions (and their nested functions).</summary>
public static class ProtoComparer
{
    /// <summary>
    /// The first difference of what the functions do (code, constants, nested functions, sizes),
    /// null when they are the same. With <paramref name="debugInfo"/> the line information and the
    /// local names count too.
    /// </summary>
    public static string? Difference(Proto a, Proto b, bool debugInfo = false, string path = "main")
    {
        if (a.ParameterCount != b.ParameterCount)
            return $"{path}: parameters {a.ParameterCount} / {b.ParameterCount}";
        if (a.VarargFlags != b.VarargFlags)
            return $"{path}: vararg flags {a.VarargFlags} / {b.VarargFlags}";
        if (a.UpvalueCount != b.UpvalueCount)
            return $"{path}: upvalues {a.UpvalueCount} / {b.UpvalueCount}";
        if (a.MaxStackSize != b.MaxStackSize)
            return $"{path}: stack size {a.MaxStackSize} / {b.MaxStackSize}";
        for (int pc = 0; pc < Math.Min(a.Code.Count, b.Code.Count); pc++)
        {
            if (a.Code[pc] != b.Code[pc])
                return $"{path}: instruction {pc + 1} {Show(a.Code[pc])} / {Show(b.Code[pc])}";
        }
        if (a.Code.Count != b.Code.Count)
            return $"{path}: {a.Code.Count} / {b.Code.Count} instructions";
        for (int k = 0; k < Math.Min(a.Constants.Count, b.Constants.Count); k++)
        {
            if (!a.Constants[k].Equals(b.Constants[k]))
                return $"{path}: constant {k} {a.Constants[k]} / {b.Constants[k]}";
        }
        if (a.Constants.Count != b.Constants.Count)
            return $"{path}: {a.Constants.Count} / {b.Constants.Count} constants";
        if (a.Functions.Count != b.Functions.Count)
            return $"{path}: {a.Functions.Count} / {b.Functions.Count} functions";
        if (debugInfo)
        {
            if (a.LineDefined != b.LineDefined || a.LastLineDefined != b.LastLineDefined)
                return $"{path}: defined at lines {a.LineDefined}-{a.LastLineDefined} / {b.LineDefined}-{b.LastLineDefined}";
            if (!a.LineInfo.SequenceEqual(b.LineInfo))
            {
                int pc = 0;
                while (pc < Math.Min(a.LineInfo.Count, b.LineInfo.Count) && a.LineInfo[pc] == b.LineInfo[pc])
                    pc++;
                string la = pc < a.LineInfo.Count ? a.LineInfo[pc].ToString() : "-";
                string lb = pc < b.LineInfo.Count ? b.LineInfo[pc].ToString() : "-";
                return $"{path}: line of instruction {pc + 1} {la} / {lb}";
            }
            if (!a.Locals.SequenceEqual(b.Locals))
                return $"{path}: locals differ";
            if (!a.UpvalueNames.SequenceEqual(b.UpvalueNames))
                return $"{path}: upvalue names differ";
        }
        for (int f = 0; f < a.Functions.Count; f++)
        {
            string? d = Difference(a.Functions[f], b.Functions[f], debugInfo, $"{path}.{f}");
            if (d != null)
                return d;
        }
        return null;
    }

    private static string Show(uint i)
    {
        OpCode op = Instruction.Op(i);
        return Instruction.Mode(op) switch
        {
            OpMode.ABx => $"{op} {Instruction.A(i)} {Instruction.Bx(i)}",
            OpMode.AsBx => $"{op} {Instruction.A(i)} {Instruction.SBx(i)}",
            _ => $"{op} {Instruction.A(i)} {Instruction.B(i)} {Instruction.C(i)}",
        };
    }
}
