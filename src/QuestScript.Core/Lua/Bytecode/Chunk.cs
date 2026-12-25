using System.Buffers.Binary;
using System.Text;

namespace QuestScript.Lua.Bytecode;

/// <summary>A malformed precompiled chunk.</summary>
public sealed class ChunkFormatException(string message) : Exception(message);

/// <summary>
/// Reads and writes precompiled Lua 5.1 chunks (lundump.c / ldump.c): little endian, 4-byte int
/// and Instruction, 8-byte double, and a 4-byte (the game's 32-bit luac) or 8-byte size_t.
/// Strings are bytes (Latin-1 in the strings of this library, so every byte survives).
/// </summary>
public static class Chunk
{
    public static readonly Encoding Latin1 = Encoding.Latin1;
    private static ReadOnlySpan<byte> Signature => "\x1bLua"u8;

    public static bool IsBinary(ReadOnlySpan<byte> data) => data.StartsWith(Signature);

    /// <summary>The size of size_t in the header (4 or 8); 4 when the data is no chunk.</summary>
    public static int SizeTOf(ReadOnlySpan<byte> data) => data.Length >= 12 && IsBinary(data) ? data[8] : 4;

    public static Proto Read(ReadOnlySpan<byte> data)
    {
        var r = new Reader(data);
        r.Header();
        return r.Function();
    }

    public static byte[] Write(Proto main, int sizeT = 4, bool strip = false)
    {
        if (sizeT is not (4 or 8))
            throw new ArgumentOutOfRangeException(nameof(sizeT));
        var w = new Writer(sizeT, strip);
        w.Header();
        w.Function(main, null);
        return w.ToArray();
    }

    private ref struct Reader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _pos;
        private int _sizeT;

        public void Header()
        {
            ReadOnlySpan<byte> h = Take(12);
            if (!h[..4].SequenceEqual(Signature))
                throw new ChunkFormatException("not a precompiled chunk");
            if (h[4] != 0x51 || h[5] != 0)
                throw new ChunkFormatException($"version mismatch (0x{h[4]:X2}, Lua 5.1 expected)");
            if (h[6] != 1 || h[7] != 4 || h[8] is not (4 or 8) || h[9] != 4 || h[10] != 8 || h[11] != 0)
                throw new ChunkFormatException("unsupported chunk format (little endian, int 4, Instruction 4, double expected)");
            _sizeT = h[8];
        }

        public Proto Function()
        {
            var p = new Proto
            {
                Source = String(),
                LineDefined = Int(),
                LastLineDefined = Int(),
            };
            ReadOnlySpan<byte> sizes = Take(4);
            p.UpvalueCount = sizes[0];
            p.ParameterCount = sizes[1];
            p.VarargFlags = sizes[2];
            p.MaxStackSize = sizes[3];

            int n = Count(4);
            for (int i = 0; i < n; i++)
                p.Code.Add(BinaryPrimitives.ReadUInt32LittleEndian(Take(4)));
            n = Count(1);
            for (int i = 0; i < n; i++)
                p.Constants.Add(Constant());
            n = Count(1);
            for (int i = 0; i < n; i++)
                p.Functions.Add(Function());
            n = Count(4);
            for (int i = 0; i < n; i++)
                p.LineInfo.Add(Int());
            n = Count(1);
            for (int i = 0; i < n; i++)
                p.Locals.Add(new LocalVar(String() ?? "", Int(), Int()));
            n = Count(1);
            for (int i = 0; i < n; i++)
                p.UpvalueNames.Add(String() ?? "");
            return p;
        }

        private LuaConstant Constant()
        {
            byte kind = Take(1)[0];
            return kind switch
            {
                0 => LuaConstant.Nil,
                1 => LuaConstant.Of(Take(1)[0] != 0),
                3 => LuaConstant.Of(BinaryPrimitives.ReadDoubleLittleEndian(Take(8))),
                4 => LuaConstant.Of(String() ?? ""),
                _ => throw new ChunkFormatException($"bad constant type {kind} at {_pos - 1}"),
            };
        }

        private string? String()
        {
            ulong length = _sizeT == 4 ? BinaryPrimitives.ReadUInt32LittleEndian(Take(4)) : BinaryPrimitives.ReadUInt64LittleEndian(Take(8));
            if (length == 0)
                return null;
            if (length > (ulong)(_data.Length - _pos))
                throw new ChunkFormatException("string past the end of the chunk");
            return Latin1.GetString(Take((int)length)[..^1]);
        }

        private int Int() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));

        // A count of items of at least minSize bytes each: rejects counts the rest cannot hold.
        private int Count(int minSize)
        {
            int n = Int();
            if (n < 0 || (long)n * minSize > _data.Length - _pos)
                throw new ChunkFormatException($"bad count {n} at {_pos - 4}");
            return n;
        }

        private ReadOnlySpan<byte> Take(int n)
        {
            if (n > _data.Length - _pos)
                throw new ChunkFormatException("unexpected end of chunk");
            ReadOnlySpan<byte> s = _data.Slice(_pos, n);
            _pos += n;
            return s;
        }
    }

    private sealed class Writer(int sizeT, bool strip)
    {
        private readonly MemoryStream _out = new();
        private readonly byte[] _buf = new byte[8];

        public byte[] ToArray() => _out.ToArray();

        public void Header() => _out.Write([0x1B, (byte)'L', (byte)'u', (byte)'a', 0x51, 0, 1, 4, (byte)sizeT, 4, 8, 0]);

        // DumpFunction: the source is written only where it differs from the parent's.
        public void Function(Proto p, string? parentSource)
        {
            String(strip || p.Source == null || p.Source == parentSource ? null : p.Source);
            Int(p.LineDefined);
            Int(p.LastLineDefined);
            _out.WriteByte((byte)p.UpvalueCount);
            _out.WriteByte((byte)p.ParameterCount);
            _out.WriteByte((byte)p.VarargFlags);
            _out.WriteByte((byte)p.MaxStackSize);
            Int(p.Code.Count);
            foreach (uint i in p.Code)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(_buf, i);
                _out.Write(_buf, 0, 4);
            }
            Int(p.Constants.Count);
            foreach (LuaConstant k in p.Constants)
            {
                _out.WriteByte((byte)k.Kind);
                switch (k.Kind)
                {
                    case ConstantKind.Boolean:
                        _out.WriteByte(k.Boolean ? (byte)1 : (byte)0);
                        break;
                    case ConstantKind.Number:
                        BinaryPrimitives.WriteDoubleLittleEndian(_buf, k.Number);
                        _out.Write(_buf, 0, 8);
                        break;
                    case ConstantKind.String:
                        String(k.String);
                        break;
                }
            }
            Int(p.Functions.Count);
            string? source = p.Source ?? parentSource;
            foreach (Proto f in p.Functions)
                Function(f, source);
            if (strip)
            {
                Int(0);
                Int(0);
                Int(0);
                return;
            }
            Int(p.LineInfo.Count);
            foreach (int line in p.LineInfo)
                Int(line);
            Int(p.Locals.Count);
            foreach (LocalVar l in p.Locals)
            {
                String(l.Name);
                Int(l.StartPc);
                Int(l.EndPc);
            }
            Int(p.UpvalueNames.Count);
            foreach (string u in p.UpvalueNames)
                String(u);
        }

        private void String(string? s)
        {
            if (s == null)
            {
                Size(0);
                return;
            }
            byte[] bytes = Latin1.GetBytes(s);
            Size((ulong)bytes.Length + 1);
            _out.Write(bytes);
            _out.WriteByte(0);
        }

        private void Size(ulong n)
        {
            if (sizeT == 4)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(_buf, (uint)n);
                _out.Write(_buf, 0, 4);
            }
            else
            {
                BinaryPrimitives.WriteUInt64LittleEndian(_buf, n);
                _out.Write(_buf, 0, 8);
            }
        }

        private void Int(int n)
        {
            BinaryPrimitives.WriteInt32LittleEndian(_buf, n);
            _out.Write(_buf, 0, 4);
        }
    }
}
