namespace QuestScript.Lua.Syntax;

// The syntax tree of a Lua 5.1 chunk. Besides the structure every node keeps the source lines of
// the tokens Lua's code generator reads the line of (lparser.c emits code while it reads and
// stamps each instruction with the line of the last token read): with them the compiler gives
// the instructions the same lines luac gives them.

public abstract class Node
{
    /// <summary>Line of the first token.</summary>
    public int Line { get; set; }
    /// <summary>Line of the last token.</summary>
    public int EndLine { get; set; }
}

// ---------------------------------------------------------------- expressions

public abstract class Expr : Node;

public sealed class NilExpr : Expr;
public sealed class TrueExpr : Expr;
public sealed class FalseExpr : Expr;
public sealed class VarargExpr : Expr;

public sealed class NumberExpr(double value) : Expr
{
    public double Value { get; set; } = value;
}

public sealed class StringExpr(string value) : Expr
{
    public string Value { get; set; } = value;
}

/// <summary>A name: a local, an upvalue or a global (the compiler resolves it).</summary>
public sealed class NameExpr(string name) : Expr
{
    public string Name { get; set; } = name;
}

/// <summary><c>obj.name</c> (IsDot) or <c>obj[key]</c>.</summary>
public sealed class IndexExpr(Expr obj, Expr key, bool isDot) : Expr
{
    public Expr Object { get; set; } = obj;
    public Expr Key { get; set; } = key;
    public bool IsDot { get; set; } = isDot;
    /// <summary>Line of '.' or '['.</summary>
    public int OpenLine { get; set; }
}

public enum CallStyle { Parens, String, Table }

/// <summary><c>f(args)</c>, <c>f "s"</c>, <c>f {t}</c>, or with a method <c>obj:name(args)</c>.</summary>
public sealed class CallExpr(Expr function, List<Expr> args) : Expr
{
    public Expr Function { get; set; } = function;
    /// <summary>The method name of <c>obj:name(...)</c>; Function is then obj.</summary>
    public string? Method { get; set; }
    public int MethodLine { get; set; }
    public List<Expr> Args { get; set; } = args;
    public CallStyle Style { get; set; }
    /// <summary>Line of '(' (or of the string / table argument).</summary>
    public int OpenLine { get; set; }
    /// <summary>Line of each ',' between the arguments.</summary>
    public List<int> CommaLines { get; set; } = [];
}

public sealed class FunctionExpr(FunctionBody body) : Expr
{
    public FunctionBody Body { get; set; } = body;
}

public sealed class TableField
{
    /// <summary>null for a list item.</summary>
    public Expr? Key { get; set; }
    /// <summary>The key was written as a name (<c>name = v</c>), not <c>[k] = v</c>.</summary>
    public bool KeyIsName { get; set; }
    public required Expr Value { get; set; }
    /// <summary>Line of the ',' or ';' after the field (its end line when there is none).</summary>
    public int SeparatorLine { get; set; }
}

public sealed class TableExpr : Expr
{
    public List<TableField> Fields { get; set; } = [];
}

public enum BinaryOp { Add, Sub, Mul, Div, Mod, Pow, Concat, Ne, Eq, Lt, Le, Gt, Ge, And, Or }

public enum UnaryOp { Minus, Not, Length }

public sealed class BinaryExpr(BinaryOp op, Expr left, Expr right) : Expr
{
    public BinaryOp Op { get; set; } = op;
    public Expr Left { get; set; } = left;
    public Expr Right { get; set; } = right;
    public int OpLine { get; set; }
}

public sealed class UnaryExpr(UnaryOp op, Expr operand) : Expr
{
    public UnaryOp Op { get; set; } = op;
    public Expr Operand { get; set; } = operand;
}

/// <summary><c>(e)</c>: one value of e (a call or '...' is cut to one result).</summary>
public sealed class ParenExpr(Expr inner) : Expr
{
    public Expr Inner { get; set; } = inner;
}

// ---------------------------------------------------------------- statements

public abstract class Stat : Node;

public sealed class Block
{
    public List<Stat> Statements { get; set; } = [];

    public Block() { }
    public Block(IEnumerable<Stat> statements) => Statements = [.. statements];
}

public sealed class FunctionBody
{
    public List<string> Parameters { get; set; } = [];
    public bool IsVararg { get; set; }
    public Block Body { get; set; } = new();
    /// <summary>Line of 'function'.</summary>
    public int Line { get; set; }
    /// <summary>Line of '(' before the parameters.</summary>
    public int ParenLine { get; set; }
    /// <summary>Line of 'end'.</summary>
    public int EndLine { get; set; }
}

public sealed class LocalStat : Stat
{
    public List<string> Names { get; set; } = [];
    public List<Expr> Values { get; set; } = [];
    public List<int> CommaLines { get; set; } = [];
}

public sealed class AssignStat : Stat
{
    public List<Expr> Targets { get; set; } = [];
    public List<Expr> Values { get; set; } = [];
    /// <summary>Lines of the ',' between the targets.</summary>
    public List<int> CommaLines { get; set; } = [];
    /// <summary>Lines of the ',' between the values.</summary>
    public List<int> ValueCommaLines { get; set; } = [];
    public int EqualsLine { get; set; }
}

public sealed class CallStat(CallExpr call) : Stat
{
    public CallExpr Call { get; set; } = call;
}

public sealed class DoStat : Stat
{
    public Block Body { get; set; } = new();
}

public sealed class WhileStat : Stat
{
    public required Expr Condition { get; set; }
    public Block Body { get; set; } = new();
    public int DoLine { get; set; }
}

public sealed class RepeatStat : Stat
{
    public Block Body { get; set; } = new();
    public required Expr Condition { get; set; }
    public int UntilLine { get; set; }
}

public sealed class IfClause
{
    public required Expr Condition { get; set; }
    public Block Body { get; set; } = new();
    /// <summary>Line of 'if' / 'elseif'.</summary>
    public int Line { get; set; }
    public int ThenLine { get; set; }
}

public sealed class IfStat : Stat
{
    public List<IfClause> Clauses { get; set; } = [];
    public Block? Else { get; set; }
    public int ElseLine { get; set; }
}

public sealed class NumericForStat : Stat
{
    public required string Variable { get; set; }
    public required Expr Start { get; set; }
    public required Expr Limit { get; set; }
    public Expr? Step { get; set; }
    public Block Body { get; set; } = new();
    public int DoLine { get; set; }
    public List<int> CommaLines { get; set; } = [];
}

public sealed class GenericForStat : Stat
{
    public List<string> Names { get; set; } = [];
    public List<Expr> Values { get; set; } = [];
    public Block Body { get; set; } = new();
    public int DoLine { get; set; }
    public List<int> CommaLines { get; set; } = [];
}

/// <summary><c>function a.b.c:m() ... end</c>.</summary>
public sealed class FunctionStat : Stat
{
    /// <summary>The name and the fields after it (a, b, c).</summary>
    public List<string> NamePath { get; set; } = [];
    public string? Method { get; set; }
    public required FunctionBody Function { get; set; }
}

public sealed class LocalFunctionStat : Stat
{
    public required string Name { get; set; }
    public required FunctionBody Function { get; set; }
}

public sealed class ReturnStat : Stat
{
    public List<Expr> Values { get; set; } = [];
    public List<int> CommaLines { get; set; } = [];
}

public sealed class BreakStat : Stat;

/// <summary>A parsed chunk (the main function's body).</summary>
public sealed class ChunkAst
{
    public Block Body { get; set; } = new();
    /// <summary>Line of the last token (the main function's final RETURN gets it).</summary>
    public int LastLine { get; set; }
}
