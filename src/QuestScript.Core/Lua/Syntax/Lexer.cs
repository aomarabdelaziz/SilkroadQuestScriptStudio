using System.Globalization;
using System.Text;

namespace QuestScript.Lua.Syntax;

public sealed class LuaSyntaxException(string message, int line) : Exception($"line {line}: {message}")
{
    public int Line { get; } = line;
    public string Reason { get; } = message;
}

public enum TokenKind
{
    // reserved words (llex.c luaX_tokens order)
    And, Break, Do, Else, ElseIf, End, False, For, Function, If, In, Local, Nil, Not, Or, Repeat,
    Return, Then, True, Until, While,
    // other terminals
    Concat, Dots, Eq, Ge, Le, Ne, Number, Name, String, Eos,
    // single characters
    Plus, Minus, Star, Slash, Percent, Caret, Hash, Lt, Gt, Assign, LParen, RParen, LBrace, RBrace,
    LBracket, RBracket, Semicolon, Colon, Comma, Dot,
}

public readonly record struct Token(TokenKind Kind, string? Text, double Number, int Line);

/// <summary>
/// The Lua 5.1 lexer (llex.c): names, reserved words, numerals (read as luaO_str2d reads them),
/// short and long strings with their escapes, comments. A token's line is the line it ends on,
/// as Lua's linenumber after reading it.
/// </summary>
public sealed class Lexer
{
    private static readonly Dictionary<string, TokenKind> Reserved = new(StringComparer.Ordinal)
    {
        ["and"] = TokenKind.And, ["break"] = TokenKind.Break, ["do"] = TokenKind.Do, ["else"] = TokenKind.Else,
        ["elseif"] = TokenKind.ElseIf, ["end"] = TokenKind.End, ["false"] = TokenKind.False, ["for"] = TokenKind.For,
        ["function"] = TokenKind.Function, ["if"] = TokenKind.If, ["in"] = TokenKind.In, ["local"] = TokenKind.Local,
        ["nil"] = TokenKind.Nil, ["not"] = TokenKind.Not, ["or"] = TokenKind.Or, ["repeat"] = TokenKind.Repeat,
        ["return"] = TokenKind.Return, ["then"] = TokenKind.Then, ["true"] = TokenKind.True, ["until"] = TokenKind.Until,
        ["while"] = TokenKind.While,
    };

    private readonly string _src;
    private int _pos;
    private int _line = 1;

    public Lexer(string source)
    {
        _src = source;
        // A first line starting with '#' (a Unix shebang) is skipped, as luaL_loadfile does.
        if (_src.StartsWith('#'))
        {
            while (_pos < _src.Length && _src[_pos] != '\n' && _src[_pos] != '\r')
                _pos++;
        }
    }

    public int Line => _line;

    public static bool IsReserved(string name) => Reserved.ContainsKey(name);

    private char Cur => _pos < _src.Length ? _src[_pos] : '\0';
    private bool AtEnd => _pos >= _src.Length;
    private char PeekAt(int offset) => _pos + offset < _src.Length ? _src[_pos + offset] : '\0';

    public Token Next()
    {
        while (true)
        {
            if (AtEnd)
                return new Token(TokenKind.Eos, null, 0, _line);
            char c = Cur;
            switch (c)
            {
                case '\n':
                case '\r':
                    IncLine();
                    continue;
                case ' ': case '\t': case '\f': case '\v':
                    _pos++;
                    continue;
                case '-':
                    if (PeekAt(1) != '-')
                    {
                        _pos++;
                        return Tok(TokenKind.Minus);
                    }
                    _pos += 2;
                    if (Cur == '[')
                    {
                        int sep = SkipSep();
                        if (sep >= 0)
                        {
                            ReadLongString(sep, false);
                            continue;
                        }
                    }
                    while (!AtEnd && Cur != '\n' && Cur != '\r')
                        _pos++;
                    continue;
                case '[':
                    {
                        int sep = SkipSep();
                        if (sep >= 0)
                            return new Token(TokenKind.String, ReadLongString(sep, true), 0, _line);
                        if (sep == -1)
                            return Tok(TokenKind.LBracket);
                        throw Error("invalid long string delimiter");
                    }
                case '=':
                    _pos++;
                    if (Cur != '=')
                        return Tok(TokenKind.Assign);
                    _pos++;
                    return Tok(TokenKind.Eq);
                case '<':
                    _pos++;
                    if (Cur != '=')
                        return Tok(TokenKind.Lt);
                    _pos++;
                    return Tok(TokenKind.Le);
                case '>':
                    _pos++;
                    if (Cur != '=')
                        return Tok(TokenKind.Gt);
                    _pos++;
                    return Tok(TokenKind.Ge);
                case '~':
                    _pos++;
                    if (Cur != '=')
                        throw Error("unexpected symbol near '~'");
                    _pos++;
                    return Tok(TokenKind.Ne);
                case '"':
                case '\'':
                    return new Token(TokenKind.String, ReadString(c), 0, _line);
                case '.':
                    if (PeekAt(1) == '.')
                    {
                        if (PeekAt(2) == '.')
                        {
                            _pos += 3;
                            return Tok(TokenKind.Dots);
                        }
                        _pos += 2;
                        return Tok(TokenKind.Concat);
                    }
                    if (!char.IsAsciiDigit(PeekAt(1)))
                    {
                        _pos++;
                        return Tok(TokenKind.Dot);
                    }
                    return ReadNumeral();
                default:
                    if (char.IsAsciiDigit(c))
                        return ReadNumeral();
                    if (char.IsAsciiLetter(c) || c == '_')
                    {
                        int start = _pos;
                        while (char.IsAsciiLetterOrDigit(Cur) || Cur == '_')
                            _pos++;
                        string word = _src[start.._pos];
                        return Reserved.TryGetValue(word, out TokenKind kw)
                            ? Tok(kw)
                            : new Token(TokenKind.Name, word, 0, _line);
                    }
                    _pos++;
                    return c switch
                    {
                        '+' => Tok(TokenKind.Plus),
                        '*' => Tok(TokenKind.Star),
                        '/' => Tok(TokenKind.Slash),
                        '%' => Tok(TokenKind.Percent),
                        '^' => Tok(TokenKind.Caret),
                        '#' => Tok(TokenKind.Hash),
                        '(' => Tok(TokenKind.LParen),
                        ')' => Tok(TokenKind.RParen),
                        '{' => Tok(TokenKind.LBrace),
                        '}' => Tok(TokenKind.RBrace),
                        ']' => Tok(TokenKind.RBracket),
                        ';' => Tok(TokenKind.Semicolon),
                        ':' => Tok(TokenKind.Colon),
                        ',' => Tok(TokenKind.Comma),
                        _ => throw Error($"unexpected symbol near '{c}'"),
                    };
            }
        }
    }

    private Token Tok(TokenKind kind) => new(kind, null, 0, _line);

    // inclinenumber: \n, \r, \n\r and \r\n each count as one line break.
    private void IncLine()
    {
        char old = Cur;
        _pos++;
        if ((Cur == '\n' || Cur == '\r') && Cur != old)
            _pos++;
        _line++;
    }

    // read_numeral: digits and dots, an exponent with its sign, then letters / digits / '_'.
    private Token ReadNumeral()
    {
        int start = _pos;
        while (char.IsAsciiDigit(Cur) || Cur == '.')
            _pos++;
        if (Cur is 'e' or 'E')
        {
            _pos++;
            if (Cur is '+' or '-')
                _pos++;
        }
        while (char.IsAsciiLetterOrDigit(Cur) || Cur == '_')
            _pos++;
        string text = _src[start.._pos];
        if (!TryParseNumber(text, out double value))
            throw Error($"malformed number near '{text}'");
        return new Token(TokenKind.Number, text, value, _line);
    }

    /// <summary>luaO_str2d: a decimal numeral (strtod) or a hexadecimal integer 0x...</summary>
    public static bool TryParseNumber(string text, out double value)
    {
        string s = text.Trim();
        if (s.Length > 2 && s[0] == '0' && (s[1] | 0x20) == 'x')
        {
            if (ulong.TryParse(s.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong hex))
            {
                value = hex;
                return true;
            }
            value = 0;
            return false;
        }
        return double.TryParse(s, NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent | NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture, out value) && s.Length > 0 && !s.StartsWith('+');
    }

    // skip_sep: at '[' or ']', counts the '='; the count when the bracket repeats, else -1 - count.
    private int SkipSep()
    {
        char s = Cur;
        _pos++;
        int count = 0;
        while (Cur == '=')
        {
            _pos++;
            count++;
        }
        if (Cur == s)
            return count;
        return -count - 1;
    }

    private string ReadLongString(int sep, bool keep)
    {
        int startLine = _line;
        _pos++; // the second '['
        if (Cur is '\n' or '\r')
            IncLine(); // a first newline is skipped
        var sb = keep ? new StringBuilder() : null;
        while (true)
        {
            if (AtEnd)
                throw new LuaSyntaxException(keep ? "unfinished long string" : "unfinished long comment", startLine);
            char c = Cur;
            if (c == ']')
            {
                int save = _pos;
                if (SkipSep() == sep)
                {
                    _pos++; // the second ']'
                    return sb?.ToString() ?? "";
                }
                sb?.Append(_src, save, _pos - save);
                continue;
            }
            if (c is '\n' or '\r')
            {
                sb?.Append('\n');
                IncLine();
                continue;
            }
            sb?.Append(c);
            _pos++;
        }
    }

    private string ReadString(char quote)
    {
        _pos++;
        var sb = new StringBuilder();
        while (Cur != quote)
        {
            if (AtEnd)
                throw Error("unfinished string");
            char c = Cur;
            if (c is '\n' or '\r')
                throw Error("unfinished string");
            if (c != '\\')
            {
                sb.Append(c);
                _pos++;
                continue;
            }
            _pos++;
            char e = Cur;
            switch (e)
            {
                case 'a': sb.Append('\a'); _pos++; break;
                case 'b': sb.Append('\b'); _pos++; break;
                case 'f': sb.Append('\f'); _pos++; break;
                case 'n': sb.Append('\n'); _pos++; break;
                case 'r': sb.Append('\r'); _pos++; break;
                case 't': sb.Append('\t'); _pos++; break;
                case 'v': sb.Append('\v'); _pos++; break;
                case '\n':
                case '\r':
                    sb.Append('\n');
                    IncLine();
                    break;
                case '\0' when AtEnd:
                    throw Error("unfinished string");
                default:
                    if (!char.IsAsciiDigit(e))
                    {
                        sb.Append(e); // \\ \" \' and any other character stand for themselves
                        _pos++;
                        break;
                    }
                    int code = 0;
                    for (int i = 0; i < 3 && char.IsAsciiDigit(Cur); i++)
                    {
                        code = code * 10 + (Cur - '0');
                        _pos++;
                    }
                    if (code > 255)
                        throw Error("escape sequence too large");
                    sb.Append((char)code);
                    break;
            }
        }
        _pos++;
        return sb.ToString();
    }

    private LuaSyntaxException Error(string message) => new(message, _line);
}
