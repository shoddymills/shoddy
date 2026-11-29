// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Shoddy.Runtime;

/// <summary>
/// The execution engine woven programs run against: the value stack,
/// every builtin word, record operations, and I/O. Quotation values are
/// CLR closures — a body Action plus a chain of cells for sequence ops
/// and printing (Shoddy's lists ARE quotations, and a list is cons cells).
/// </summary>
public sealed partial class Engine
{
    readonly List<Value> Stk = new();
    readonly FileStream?[] files = new FileStream?[16];
    // Scribblers reached by SLOT NUMBER rather than as a value on the
    // stack. A SCRIBBLER is its own Value kind, so unlike a file or a
    // socket it cannot be carried by a number — which is exactly what a
    // reckoner seed needs, since a resource held in reckoner's named
    // table is found again by an integer the binding carries. These three
    // slots-and-numbers words exist for that and nothing else; a program
    // uses the ordinary SCRIBBLER* family with the value in hand.
    // A null slot IS the free slot, so there is no parallel "in use"
    // array to fall out of step with this one.
    readonly Value?[] scribs = new Value?[16];
    readonly Socket?[] socks = new Socket?[16];   // TCP: connected sockets and listeners share the table
    // The network is a gated capability — off unless the mill was armed
    // with --allow-net (which sets SHODDY_ALLOW_NET=1 in the environment,
    // so a standalone woven exe honors the same switch). Read once at
    // construction: policy is fixed for the life of a run.
    readonly bool netOK = Environment.GetEnvironmentVariable("SHODDY_ALLOW_NET") == "1";
    // The filesystem is gated the same way, and read at the same moment.
    // Null unless a host set SHODDY_FILE_ROOT, in which case NO file word
    // may reach outside that directory — see FileRoot, and PopPath below,
    // which is the one door every path in this file goes through. Null is
    // `mill run`'s case and means the runtime behaves exactly as it always
    // has.
    readonly string? fileRoot = FileRoot.Of(Environment.GetEnvironmentVariable(FileRoot.Variable));
    const int ConnectTimeoutMs = 10_000;          // TCPCONNECT: bounded handshake wait
    const int SendPollMicros = 5_000_000;         // TCPSEND: bounded wait for a full send buffer to drain

    /// <summary>The stack every launcher gives a Shoddy program: `mill
    /// run` and `mill dap`, a woven program's own Main, the hosting
    /// surface's RunWovenAsync and the perch's launch all start the
    /// program on a thread of this size. It is reserved address space,
    /// committed only as recursion deepens, so an ordinary program pays
    /// nothing for it; a non-tail recursion millions deep returns instead
    /// of killing the process at the twenty thousand frames a 1 MB thread
    /// allowed. Past it a CLR stack overflow is still a process kill.</summary>
    public const int ProgramStackBytes = 1 << 30;

    // ---- TLS ---------------------------------------------------------
    // A secured handle keeps its Socket in socks and gains an SslStream
    // here, at the same index. TCPSECURE is gated by the same RequireNet
    // as the rest of the family: it is more network, not a new capability.
    //
    // SECURED MEANS BLOCKING, and that is a deliberate split rather than an
    // oversight. SslStream cannot be driven off a non-blocking socket, and
    // once TLS frames wrap the stream a TCP-level Poll stops telling the
    // truth about plaintext: a partial record makes bytes look ready that
    // decrypt to nothing yet, and a fully buffered record makes plaintext
    // look absent when a Read would return it at once. So on a secured
    // handle TCPRECV blocks until data, EOF or timeout, and TCPPOLL refuses
    // outright rather than answer dishonestly.
    //
    // The two worlds genuinely differ. Nobody polls a TLS socket in a game
    // loop: TLS exists here for request/response at the edges, while the
    // polling contract exists for scribbler windows and game loops that go
    // on using plain sockets on the loopback. Both keep their own truth.
    readonly SslStream?[] tls = new SslStream?[16];
    readonly bool[] tlsEof = new bool[16];        // a Read returned 0 — the peer closed
    // Test hook, not a feature: accept any certificate. Read once at
    // construction like netOK, has no mill flag, and NetTests is its only
    // intended consumer.
    readonly bool tlsInsecure = Environment.GetEnvironmentVariable("SHODDY_TLS_INSECURE") == "1";
    const int TlsHandshakeTimeoutMs = 10_000;     // TCPSECURE: a handshake is a connect
    const int TlsReadTimeoutMs = 30_000;          // TCPRECV secured: a slow API is normal, a hung one must still die
    Random rnd = new();   // reassigned by SEED for reproducible runs
    readonly TextWriter O;
    readonly TextReader In;

    static readonly Encoding Bytes = Encoding.Latin1;   // 1 char = 1 byte
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    readonly string[] progArgs;

    public Engine(TextWriter? output = null, TextReader? input = null, string[]? args = null)
    {
        O = output ?? Console.Out;
        In = input ?? Console.In;
        progArgs = args ?? Array.Empty<string>();
    }

    static ShoddyError Die(int line, string msg) => new(line, msg);

    // ---- value stack --------------------------------------------------

    public int Depth => Stk.Count;

    public void Push(Value v) => Stk.Add(v);

    public Value Pop(int line)
    {
        if (Stk.Count == 0) throw Die(line, "stack underflow: a word needed more values than the stack holds");
        Value v = Stk[^1];
        Stk.RemoveAt(Stk.Count - 1);
        return v;
    }

    public void PushNum(double d) => Push(Value.OfNum(d));
    public void PushStr(string s) => Push(Value.OfStr(s));
    public void PushBool(bool b) => Push(Value.OfBool(b));

    public double PopNum(int line, string who)
    {
        Value v = Pop(line);
        if (v.T != VType.Num) throw Die(line, $"{who} expects a NUMBER, got {Value.TypeName(v.T)}");
        return v.Num;
    }

    public string PopStr(int line, string who)
    {
        Value v = Pop(line);
        if (v.T != VType.Str) throw Die(line, $"{who} expects a STRING, got {Value.TypeName(v.T)}");
        return v.Str!;
    }

    /// <summary>Pop a string WITHOUT reading its text, for the words whose
    /// answer needs no rope flattened: & and LEN.</summary>
    Value PopStrVal(int line, string who)
    {
        Value v = Pop(line);
        if (v.T != VType.Str) throw Die(line, $"{who} expects a STRING, got {Value.TypeName(v.T)}");
        return v;
    }

    /// <summary>Pop a path and contain it: THE one door every file word
    /// in this engine goes through, so a word added later cannot quietly
    /// skip the boundary by popping its path itself.
    ///
    /// Aborts when the path is outside the root, which is right for the
    /// aborting file words — they abort on an unopenable path too, and
    /// an escape attempt is not more forgivable than a typo. The guarded
    /// twins use PopPathOr and answer their own refusal.
    ///
    /// With no root this is PopStr and nothing else.</summary>
    string PopPath(int line, string w)
    {
        string asked = PopStr(line, w);
        return FileRoot.Contain(fileRoot, asked)
            ?? throw Die(line, $"{w}: '{asked}' is outside the file root");
    }

    /// <summary>PopPath for the words that report rather than abort:
    /// null when the path escapes, with what was asked for handed back
    /// so the refusal can name it. Each caller answers in its own shape
    /// — a Result, a Boolean — which is why this cannot be one helper
    /// with the refusal built in.</summary>
    string? PopPathOr(int line, string w, out string asked)
    {
        asked = PopStr(line, w);
        return FileRoot.Contain(fileRoot, asked);
    }

    public bool PopBool(int line, string who)
    {
        Value v = Pop(line);
        if (v.T != VType.Bool)
            throw Die(line, $"{who} expects a BOOLEAN, got {Value.TypeName(v.T)} (booleans are not numbers in Shoddy)");
        return v.B;
    }

    /* pop a function value, keeping its captured environment (closure) */
    public Value PopFunc(int line, string who)
    {
        Value v = Pop(line);
        if (v.T != VType.Quot)
            throw Die(line, $"{who} expects a QUOTATION, got {Value.TypeName(v.T)}");
        return v;
    }

    Value PopListVal(int line, string who)
    {
        Value v = Pop(line);
        if (v.T != VType.Quot)
            throw Die(line, $"{who} expects a QUOTATION or LIST, got {Value.TypeName(v.T)}");
        return v;
    }

    // ---- bytes --------------------------------------------------------
    // The checks every Bytes word shares. A value, a position or a length
    // that is out of range stops the program and is never cut to fit, and
    // each message names the word and the number at fault. They are here
    // and not in Blob.cs because the errors gate reads this file alone.

    Blob PopBytes(int line, string who)
    {
        Value v = Pop(line);
        if (v.T != VType.Bytes) throw Die(line, $"{who} expects BYTES, got {Value.TypeName(v.T)}");
        return v.Bytes!;
    }

    /// <summary>The numbers 0 to 255 as values, made once. A byte read
    /// out of a Bytes value is one of these, so a read makes nothing.</summary>
    static readonly Value[] ByteNums = MakeByteNums();

    static Value[] MakeByteNums()
    {
        var nums = new Value[256];
        for (int k = 0; k < nums.Length; k++) nums[k] = Value.OfNum(k);
        return nums;
    }

    static bool IsWhole(double d) => d == Math.Floor(d) && !double.IsInfinity(d);

    /// <summary>A number as one byte: whole, from 0 to 255.</summary>
    static byte ByteOf(double d, int line, string w)
    {
        if (!IsWhole(d)) throw Die(line, $"{w}: value {Format.Num(d)} is not a whole number");
        if (d < 0 || d > 255) throw Die(line, $"{w}: value {Format.Num(d)} is outside 0 to 255");
        return (byte)d;
    }

    /// <summary>A number as a bit pattern: a whole number from 0 to
    /// 2 ^ 53 - 1, the whole numbers a Number holds exactly. Negative zero
    /// is 0. The answer of AND, OR or XOR on two of these is one of these
    /// too, so it goes back into a Number exactly.</summary>
    static long BitsOf(double d, int line, string w)
    {
        if (!IsWhole(d)) throw Die(line, $"{w}: value {Format.Num(d)} is not a whole number");
        if (d < 0 || d >= 9007199254740992.0)
            throw Die(line, $"{w}: value {Format.Num(d)} is outside 0 to 2 ^ 53 - 1");
        return (long)d;
    }

    /// <summary>A position in a value, counted from 1, as the index
    /// counted from 0. The message carries the length, so an off-by-one
    /// shows.</summary>
    static int IndexIn(double d, Blob b, int line, string w)
    {
        if (!IsWhole(d)) throw Die(line, $"{w}: position {Format.Num(d)} is not a whole number");
        if (d < 1 || d > b.Length)
            throw Die(line, $"{w}: position {Format.Num(d)} is outside a value of {b.Length} bytes");
        return (int)d - 1;
    }

    /// <summary>A range of count bytes from start, counted from 1, as
    /// the index of its first byte counted from 0. An empty range may
    /// start anywhere from 1 to the length plus 1. The sum is worked out
    /// before either number is narrowed, so nothing overflows.</summary>
    static int RangeIn(double start, double count, Blob b, int line, string w)
    {
        if (!IsWhole(start)) throw Die(line, $"{w}: start {Format.Num(start)} is not a whole number");
        if (!IsWhole(count)) throw Die(line, $"{w}: length {Format.Num(count)} is not a whole number");
        if (start < 1) throw Die(line, $"{w}: start {Format.Num(start)} is below 1");
        if (count < 0) throw Die(line, $"{w}: length {Format.Num(count)} is below 0");
        if (start - 1 + count > b.Length)
            throw Die(line, $"{w}: {Format.Num(count)} bytes from position {Format.Num(start)} run past the end of a value of {b.Length} bytes");
        return (int)start - 1;
    }

    /// <summary>A lookup table must hold exactly one entry, or one group
    /// of entries, for each of the 256 byte values.</summary>
    static void TableIs(Blob table, long want, int line, string w)
    {
        if (table.Length != want)
            throw Die(line, $"{w}: the table is {table.Length} bytes, and it must be {want}");
    }

    /// <summary>The length a word is about to make, checked against the
    /// limit before any memory is asked for.</summary>
    static int WithinLimit(long length, int line, string w)
    {
        if (length > Blob.MaxLength)
            throw Die(line, $"{w}: the result would be {length} bytes, and the limit is {Blob.MaxLength}");
        return (int)length;
    }

    /// <summary>A whole file as bytes, or null when it is longer than the
    /// limit, decided from its length before a byte is read. A file that
    /// cannot be opened throws what the platform throws, and each caller
    /// answers that in its own shape.</summary>
    static Blob? ReadBlob(string path, out long size)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        size = f.Length;
        return size > Blob.MaxLength ? null : Blob.ReadFrom(f, (int)size);
    }

    // ---- number kinds ----------------------------------------------------
    // A kind names how a number is stored in bytes: how many, whether it
    // can be negative, and which end comes first. The runtime reads and
    // writes each one byte by byte with its byte order stated, and never
    // uses the processor's own order, so every platform gives the same
    // bytes. Whole-number kinds stop at 32 bits, because a Number holds
    // whole numbers exactly only to 2 ^ 53.

    enum KindOf { U8, I8, U16, I16, U32, I32, F32, F64 }

    sealed record NumKind(string Name, KindOf Of, int Size, bool Little, double Lo, double Hi)
    {
        public bool IsFloat => Of is KindOf.F32 or KindOf.F64;
    }

    static readonly NumKind[] NumKinds =
    {
        new("u8", KindOf.U8, 1, true, 0, 255),
        new("i8", KindOf.I8, 1, true, -128, 127),
        new("u16le", KindOf.U16, 2, true, 0, 65535),
        new("u16be", KindOf.U16, 2, false, 0, 65535),
        new("i16le", KindOf.I16, 2, true, -32768, 32767),
        new("i16be", KindOf.I16, 2, false, -32768, 32767),
        new("u32le", KindOf.U32, 4, true, 0, 4294967295),
        new("u32be", KindOf.U32, 4, false, 0, 4294967295),
        new("i32le", KindOf.I32, 4, true, -2147483648, 2147483647),
        new("i32be", KindOf.I32, 4, false, -2147483648, 2147483647),
        new("f32le", KindOf.F32, 4, true, 0, 0),
        new("f32be", KindOf.F32, 4, false, 0, 0),
        new("f64le", KindOf.F64, 8, true, 0, 0),
        new("f64be", KindOf.F64, 8, false, 0, 0),
    };

    static readonly string KindList = string.Join(", ", NumKinds.Select(k => k.Name));

    /// <summary>A kind given by name, matched in any case.</summary>
    NumKind PopKind(int line, string w)
    {
        string asked = PopStr(line, w);
        foreach (NumKind k in NumKinds)
            if (string.Equals(k.Name, asked, StringComparison.OrdinalIgnoreCase)) return k;
        throw Die(line, $"{w}: kind '{asked}' is not one of {KindList}");
    }

    /// <summary>The number of a kind held in the bytes from index at,
    /// which the caller has checked. Bytes that hold an infinity or a
    /// value that is not a number stop the program: the runtime makes no
    /// such number anywhere else.</summary>
    static double KindRead(Blob b, int at, NumKind k, int line, string w)
    {
        Span<byte> x = stackalloc byte[8];
        x = x[..k.Size];
        b.CopyTo(at, x);
        double v = k.Of switch
        {
            KindOf.U8 => x[0],
            KindOf.I8 => (sbyte)x[0],
            KindOf.U16 => k.Little ? BinaryPrimitives.ReadUInt16LittleEndian(x) : BinaryPrimitives.ReadUInt16BigEndian(x),
            KindOf.I16 => k.Little ? BinaryPrimitives.ReadInt16LittleEndian(x) : BinaryPrimitives.ReadInt16BigEndian(x),
            KindOf.U32 => k.Little ? BinaryPrimitives.ReadUInt32LittleEndian(x) : BinaryPrimitives.ReadUInt32BigEndian(x),
            KindOf.I32 => k.Little ? BinaryPrimitives.ReadInt32LittleEndian(x) : BinaryPrimitives.ReadInt32BigEndian(x),
            KindOf.F32 => k.Little ? BinaryPrimitives.ReadSingleLittleEndian(x) : BinaryPrimitives.ReadSingleBigEndian(x),
            _ => k.Little ? BinaryPrimitives.ReadDoubleLittleEndian(x) : BinaryPrimitives.ReadDoubleBigEndian(x),
        };
        if (!double.IsFinite(v))
            throw Die(line, $"{w}: the {k.Name} at position {at + 1} is infinite or not a number");
        return v;
    }

    /// <summary>A number checked against what a kind can hold. A whole
    /// kind takes a whole number in its range. A float kind takes a finite
    /// number, and f32 one that does not round to an infinity. Nothing is
    /// cut to fit.</summary>
    static void KindHolds(double v, NumKind k, int line, string w)
    {
        if (k.IsFloat)
        {
            if (!double.IsFinite(v)) throw Die(line, $"{w}: value {Format.Num(v)} is not a finite number");
            if (k.Of == KindOf.F32 && float.IsInfinity((float)v))
                throw Die(line, $"{w}: value {Format.Num(v)} is outside the range of {k.Name}");
            return;
        }
        if (!IsWhole(v)) throw Die(line, $"{w}: value {Format.Num(v)} is not a whole number");
        if (v < k.Lo || v > k.Hi)
            throw Die(line, $"{w}: value {Format.Num(v)} is outside {Format.Num(k.Lo)} to {Format.Num(k.Hi)}, the range of {k.Name}");
    }

    /// <summary>The bytes of a number that KindHolds has passed.</summary>
    static void KindWrite(Span<byte> x, NumKind k, double v)
    {
        switch (k.Of)
        {
            case KindOf.U8: x[0] = (byte)v; break;
            case KindOf.I8: x[0] = (byte)(sbyte)v; break;
            case KindOf.U16: if (k.Little) BinaryPrimitives.WriteUInt16LittleEndian(x, (ushort)v); else BinaryPrimitives.WriteUInt16BigEndian(x, (ushort)v); break;
            case KindOf.I16: if (k.Little) BinaryPrimitives.WriteInt16LittleEndian(x, (short)v); else BinaryPrimitives.WriteInt16BigEndian(x, (short)v); break;
            case KindOf.U32: if (k.Little) BinaryPrimitives.WriteUInt32LittleEndian(x, (uint)v); else BinaryPrimitives.WriteUInt32BigEndian(x, (uint)v); break;
            case KindOf.I32: if (k.Little) BinaryPrimitives.WriteInt32LittleEndian(x, (int)v); else BinaryPrimitives.WriteInt32BigEndian(x, (int)v); break;
            case KindOf.F32: if (k.Little) BinaryPrimitives.WriteSingleLittleEndian(x, (float)v); else BinaryPrimitives.WriteSingleBigEndian(x, (float)v); break;
            default: if (k.Little) BinaryPrimitives.WriteDoubleLittleEndian(x, v); else BinaryPrimitives.WriteDoubleBigEndian(x, v); break;
        }
    }

    // ---- text forms --------------------------------------------------------
    // Hex and Base64 come from outside a program, so a fault in them is a
    // fact about the input: an Err(why, at), with at the position of the
    // fault counted from 1. The runtime scans both itself, one character
    // at a time, because .NET's routines say only that the text is bad and
    // not where. Each is public, with the limit as an argument, so a test
    // can reach the limit without a string of a gigabyte.

    static Value OkOf(Value v) => Value.OfRec(Prelude.Ok, new[] { v });

    static Value ErrOf(string why, int at) =>
        Value.OfRec(Prelude.Err, new[] { Value.OfStr(why), Value.OfNum(at) });

    static int HexDigit(char c) =>
        c is >= '0' and <= '9' ? c - '0'
        : c is >= 'A' and <= 'F' ? c - 'A' + 10
        : c is >= 'a' and <= 'f' ? c - 'a' + 10
        : -1;

    static bool HexSkips(char c) => c is ' ' or '\t' or '\r' or '\n';

    /// <summary>BYTESFROMHEX's answer for s: Ok(bytes), or Err(why, at).
    /// Upper and lower case are both digits. Spaces, tabs and line ends
    /// are skipped, and a position counts them.</summary>
    public static Value BytesFromHexText(string s, int limit)
    {
        int digits = 0, lastDigit = 0;
        for (int i = 0; i < s.Length; i++)
        {
            if (HexSkips(s[i])) continue;
            if (HexDigit(s[i]) < 0) return ErrOf($"BYTESFROMHEX: CHARACTER {i + 1} IS NOT A HEX DIGIT", i + 1);
            digits++;
            lastDigit = i + 1;
        }
        if (digits % 2 != 0)
            return ErrOf($"BYTESFROMHEX: AN ODD NUMBER OF HEX DIGITS, THE LAST AT {lastDigit}", lastDigit);
        int length = digits / 2;
        if (length > limit)
            return ErrOf($"BYTESFROMHEX: THE RESULT WOULD BE {length} BYTES, AND THE LIMIT IS {limit}", 0);
        var made = new Blob.Builder(length);
        int high = -1;
        foreach (char c in s)
        {
            if (HexSkips(c)) continue;
            if (high < 0) high = HexDigit(c);
            else { made.Add((byte)(high * 16 + HexDigit(c))); high = -1; }
        }
        return OkOf(Value.OfBytes(made.Done()));
    }

    static int Base64Digit(char c) =>
        c is >= 'A' and <= 'Z' ? c - 'A'
        : c is >= 'a' and <= 'z' ? c - 'a' + 26
        : c is >= '0' and <= '9' ? c - '0' + 52
        : c == '+' ? 62
        : c == '/' ? 63
        : -1;

    /// <summary>BYTESFROMBASE64's answer for s: Ok(bytes), or Err(why, at).
    /// The standard alphabet, in groups of four, with = padding at the end
    /// of the last group only. Nothing is skipped, and the bits a short
    /// last group does not use must be zero, so each value has one
    /// spelling.</summary>
    public static Value BytesFromBase64Text(string s, int limit)
    {
        for (int i = 0; i < s.Length; i++)
            if (Base64Digit(s[i]) < 0 && s[i] != '=')
                return ErrOf($"BYTESFROMBASE64: CHARACTER {i + 1} IS NOT IN THE BASE64 ALPHABET", i + 1);
        if (s.Length % 4 != 0)
            return ErrOf("BYTESFROMBASE64: THE TEXT IS NOT A WHOLE NUMBER OF GROUPS OF FOUR", s.Length - s.Length % 4 + 1);
        int groups = s.Length / 4, pad = 0;
        for (int g = 0; g < groups; g++)
        {
            int at = g * 4;
            bool padded = s[at] == '=' || s[at + 1] == '=' || s[at + 2] == '=' || s[at + 3] == '=';
            if (!padded) continue;
            // A group may end in = or ==, and only the last group may.
            bool shaped = s[at] != '=' && s[at + 1] != '=' && s[at + 3] == '=';
            if (g != groups - 1 || !shaped)
                return ErrOf($"BYTESFROMBASE64: THE PADDING IN THE GROUP AT {at + 1} IS IN THE WRONG PLACE", at + 1);
            pad = s[at + 2] == '=' ? 2 : 1;
        }
        if (pad > 0)
        {
            int at = s.Length - 4;
            int k = pad == 2 ? at + 1 : at + 2;     // the character that holds the spare bits
            if ((Base64Digit(s[k]) & (pad == 2 ? 15 : 3)) != 0)
                return ErrOf($"BYTESFROMBASE64: CHARACTER {k + 1} HOLDS SPARE BITS THAT ARE NOT ZERO", k + 1);
        }
        long length = (long)groups * 3 - pad;
        if (length > limit)
            return ErrOf($"BYTESFROMBASE64: THE RESULT WOULD BE {length} BYTES, AND THE LIMIT IS {limit}", 0);
        var made = new Blob.Builder((int)length);
        for (int g = 0; g < groups; g++)
        {
            int at = g * 4, bits = 0;
            for (int k = 0; k < 4; k++) bits = (bits << 6) | Math.Max(0, Base64Digit(s[at + k]));
            int count = g == groups - 1 ? 3 - pad : 3;
            for (int k = 0; k < count; k++) made.Add((byte)(bits >> (16 - 8 * k)));
        }
        return OkOf(Value.OfBytes(made.Done()));
    }

    /// <summary>BYTESDUMP's longest value: 65,536 rows of sixteen.</summary>
    const int DumpLimit = 1_048_576;

    /// <summary>One of BYTESCRC's settings: a whole number that fits the
    /// width, as the catalogue writes it in hex.</summary>
    static ulong CrcSetting(double v, string name, int bits, int line, string w)
    {
        if (!IsWhole(v)) throw Die(line, $"{w}: {name} {Format.Num(v)} is not a whole number");
        double most = Math.Pow(2, bits) - 1;
        if (v < 0 || v > most) throw Die(line, $"{w}: {name} {Format.Num(v)} is outside 0 to {Format.Num(most)}");
        return (ulong)v;
    }

    /// <summary>For list construction: assert a compiled element left
    /// exactly one value since depth d0, and take it.</summary>
    public Value TakeOne(int d0, int line)
    {
        if (Stk.Count != d0 + 1)
            throw Die(line, "list element must yield exactly one value");
        return Pop(line);
    }

    // ---- quotations ----------------------------------------------------

    /// <summary>Execute a quotation value: its body closure, or (for a
    /// constructed list) push each item.</summary>
    public void CallQuot(Value f)
    {
        if (f.Body != null) { f.Body(); return; }
        for (Cell c = f.List!; c.Length > 0; c = c.Tail!)
        {
            QItem it = c.Head!;
            if (it.Lit != null) Push(it.Lit);
            else it.Act!();
        }
    }

    /// <summary>One item's value: a value item as it is; a code item run
    /// on its own, which must leave exactly one value.</summary>
    Value ItemValue(QItem it, int line, string who)
    {
        if (it.Lit != null) return it.Lit;
        int d0 = Stk.Count;
        it.Act!();
        if (Stk.Count != d0 + 1)
            throw Die(line, $"{who}: each list item must yield exactly one value");
        return Pop(line);
    }

    /// <summary>The k-th (0-based) item of a list, through the list's
    /// index: O(1) after the first call on that list.</summary>
    Value QuotItem(Value q, int k, int line, string who) =>
        ItemValue(q.List!.At(k).Head!, line, who);

    /// <summary>Every item of a sequence in order: an array's elements,
    /// or a list's cells walked once, any code item evaluated.</summary>
    IEnumerable<Value> SeqValues(Value s, int line, string who)
    {
        if (s.T == VType.Arr)
        {
            foreach (Value v in s.Elems!) yield return v;
            yield break;
        }
        for (Cell c = s.List!; c.Length > 0; c = c.Tail!)
            yield return ItemValue(c.Head!, line, who);
    }

    /// <summary>Selection without replacement, drawing exactly as
    /// random.shoddy's Shuffle and Sample did when they were Defs: k is
    /// RandomInt(1, remaining) from Rnd and the k-th remaining item is
    /// taken, so a seeded run answers the permutation it always did.</summary>
    List<Value> Draw(Value l, int n, int line, string who)
    {
        var remaining = new List<Value>(SeqValues(l, line, who));
        var picks = new List<Value>(Math.Min(n, remaining.Count));
        while (n > 0 && remaining.Count > 0)
        {
            int k = (int)(1 + Math.Floor(rnd.NextDouble() * remaining.Count));
            picks.Add(remaining[k - 1]);
            remaining.RemoveAt(k - 1);
            n--;
        }
        return picks;
    }

    /// <summary>A count argument as the Defs these builtins replaced read
    /// it: a recursion that stopped at n &lt;= 0 and took one per step
    /// took the ceiling of a fraction, and nothing at all below one.</summary>
    static int CountOf(double d) =>
        d <= 0 ? 0 : d >= int.MaxValue ? int.MaxValue : (int)Math.Ceiling(d);

    /// <summary>Build a new list (quotation-kind sequence) of values.</summary>
    static Value NewValueList(IReadOnlyList<Value> vals, int line) =>
        Value.OfList(Cell.FromValues(vals));

    /// <summary>A quotation literal: its items as the weave built them, the
    /// site as its identity, the whole body as one closure.</summary>
    public void PushCQuot(object id, QItem[] items, Action? body) =>
        Push(Value.OfCQuot(id, Cell.FromItems(items), body));

    /// <summary>Push a freshly-constructed list of values — the woven
    /// form of a <c>{ ... }</c> list literal (new identity per run).</summary>
    public void PushList(List<Value> vals, int line) => Push(NewValueList(vals, line));

    // ---- shared semantics ---------------------------------------------

    public static bool EqualValues(Value a, Value b)
    {
        if (a.T != b.T) return false;
        switch (a.T)
        {
            case VType.Num: return a.Num == b.Num;
            case VType.Str: return a.StrLength == b.StrLength && a.Str == b.Str;
            case VType.Bool: return a.B == b.B;
            case VType.Quot:
            {
                // Identity is the fast path; data compares cell by cell.
                // A quotation holding code keeps identity: two separately
                // built functions are never equal, whatever they compute.
                if (ReferenceEquals(a.CId, b.CId)) return true;
                Cell x = a.List!, y = b.List!;
                if (x.AnyCode || y.AnyCode || x.Length != y.Length) return false;
                for (; x.Length > 0; x = x.Tail!, y = y.Tail!)
                    if (!EqualValues(x.Head!.Lit!, y.Head!.Lit!)) return false;
                return true;
            }
            case VType.Rec:
                if (!ReferenceEquals(a.RType, b.RType)) return false;
                for (int k = 0; k < a.Elems!.Length; k++)
                    if (!EqualValues(a.Elems[k], b.Elems![k])) return false;
                return true;
            case VType.Arr:
                if (a.Elems!.Length != b.Elems!.Length) return false;
                for (int k = 0; k < a.Elems.Length; k++)
                    if (!EqualValues(a.Elems[k], b.Elems[k])) return false;
                return true;
            case VType.Scribbler:               // opaque mutable reference
                return ReferenceEquals(a.Scribbler, b.Scribbler);
            case VType.Bytes:                   // the same bytes, however each was made
                return a.Bytes!.SameBytes(b.Bytes!);
        }
        return false;
    }

    static int SeqLen(Value s) =>
        s.T == VType.Arr ? s.Elems!.Length : s.List!.Length;

    Value PopSeq(int line, string who)
    {
        Value v = Pop(line);
        if (v.T != VType.Quot && v.T != VType.Arr)
            throw Die(line, $"{who} expects a LIST or ARRAY, got {Value.TypeName(v.T)}");
        return v;
    }

    Value SeqItem(Value s, int k, int line, string who) =>
        s.T == VType.Arr ? s.Elems![k] : QuotItem(s, k, line, who);

    /// <summary>Record construction: pop fields (rightmost on top).</summary>
    public void Ctor(TypeDef t, int line)
    {
        var fields = new Value[t.Fields.Count];
        for (int k = t.Fields.Count - 1; k >= 0; k--)
            fields[k] = Pop(line);
        Push(Value.OfRec(t, fields));
    }

    /// <summary>Field accessor: ( rec -- value ).</summary>
    public void Field(string name, int line)
    {
        Value v = Pop(line);
        if (v.T != VType.Rec)
            throw Die(line, $"{name} expects a RECORD, got {Value.TypeName(v.T)}");
        int fi = v.RType!.FieldIndex(name);
        if (fi < 0)
            throw Die(line, $"{v.RType.Name} has no field {name}");
        Push(v.Elems![fi]);
    }

    /// <summary>WITH: pop field values (in names order, rightmost on top),
    /// then the record; push the functionally-updated record.</summary>
    public void With(int line, string[] names)
    {
        var vals = new Value[names.Length];
        for (int k = names.Length - 1; k >= 0; k--)
            vals[k] = Pop(line);
        Value r = Pop(line);
        if (r.T != VType.Rec)
            throw Die(line, $"WITH expects a RECORD, got {Value.TypeName(r.T)}");
        var fields = (Value[])r.Elems!.Clone();
        for (int k = 0; k < names.Length; k++)
        {
            int fi = r.RType!.FieldIndex(names[k]);
            if (fi < 0)
                throw Die(line, $"{r.RType.Name} has no field {names[k]}");
            fields[fi] = vals[k];
        }
        Push(Value.OfRec(r.RType!, fields));
    }

    public void UnknownWord(string name, int line) =>
        throw Die(line, $"unknown word: {name}");

    /// <summary>Execute a builtin word or die — for woven code.</summary>
    public void Op(string w, int line)
    {
        if (!Builtin(w, line)) UnknownWord(w, line);
    }

    // ---- text files ----

    /// <summary>The reason TRYREADFILE and TRYBOPEN report inside their Err,
    /// as a short phrase from a closed set. A caller that could act
    /// differently on why it failed is the whole test for Result over Option,
    /// so the phrase has to distinguish the cases a mistyped entry line
    /// actually produces — and it must not be the platform's exception text,
    /// which varies by OS and by locale and would make a golden test
    /// unwritable. The directory check is explicit rather than left to the
    /// exception: every platform reports it as access denied, which is the
    /// one wrong answer here, since a directory is exactly what FILEEXISTS
    /// also gets wrong.</summary>
    static string ReadWhy(Exception e, string path) =>
        Directory.Exists(path) ? "IS A DIRECTORY"
        : e is FileNotFoundException or DirectoryNotFoundException ? "NO SUCH FILE"
        : e is UnauthorizedAccessException ? "ACCESS DENIED"
        : "UNREADABLE";

    // ---- binary random-access files ----

    FileStream BinHandle(double h, int line, string w)
    {
        int k = (int)h;
        if (k < 1 || k > files.Length || files[k - 1] == null)
            throw Die(line, $"{w}: {k} is not an open file handle");
        return files[k - 1]!;
    }

    // ---- TCP/IP sockets ----

    // A socket handle is a 1-based index into socks, exactly like a file
    // handle. A slot holds either a listener (from TCPLISTEN) or a
    // connected socket (from TCPCONNECT / TCPACCEPT); both are raw Sockets,
    // so one table and one validator serve both roles.
    Socket SockHandle(double h, int line, string w)
    {
        int k = (int)h;
        if (k < 1 || k > socks.Length || socks[k - 1] == null)
            throw Die(line, $"{w}: {k} is not an open socket handle");
        return socks[k - 1]!;
    }

    int SockSlot(int line, string w)
    {
        int slot = Array.IndexOf(socks, null);
        if (slot < 0) throw Die(line, $"{w}: too many open sockets");
        return slot;
    }

    void RequireNet(int line, string w)
    {
        if (!netOK)
            throw Die(line, $"{w}: the network is off. Start the mill with --allow-net");
    }

    /// <summary>TRYTCPCONNECT's Err, in the shape TRYREADFILE and TRYBOPEN
    /// already established: one sentence naming what could not be reached
    /// and a reason from a closed set. At is 0 — a failure to connect has
    /// no position in anything.</summary>
    /// <summary>An Err carrying one sentence and no position, for the
    /// guarded words whose failure has nowhere in anything to point at.</summary>
    void PushErrAt(string why) =>
        Push(Value.OfRec(Prelude.Err, new[] { Value.OfStr(why), Value.OfNum(0) }));

    /// <summary>The slot a scribbler number names, or death. Only a seed
    /// holding its own binding reaches this.</summary>
    int ScribSlot(double n, int line, string w)
    {
        int k = (int)n;
        if (k < 1 || k > scribs.Length || scribs[k - 1] == null)
            throw Die(line, $"{w}: {k} is not an open scribbler");
        return k - 1;
    }

    /// <summary>Why a whole request failed, as a short phrase from a
    /// closed set — never the platform's socket or TLS text, which varies
    /// by OS and by locale and would make a golden test unwritable. The
    /// TLS cases are told apart from the plain ones because they are the
    /// two a caller can actually act on differently: a name that does not
    /// match its certificate is a typo in the host, and a refused
    /// connection is a port.</summary>
    static string RequestWhy(Exception e) => RequestWhyOf(Unwrap(e));

    /// <summary>ConnectAsync(...).Wait(...) and AuthenticateAsClientAsync
    /// both surface their real fault inside an AggregateException, so the
    /// phrase would be UNREACHABLE for everything without this. Nested
    /// aggregates unwrap too — Flatten then take the first, since a single
    /// awaited task has exactly one.</summary>
    static Exception Unwrap(Exception e) =>
        e is AggregateException ag && ag.Flatten().InnerExceptions.Count > 0
            ? ag.Flatten().InnerExceptions[0]
            : e;

    static string RequestWhyOf(Exception e) =>
        e is AuthenticationException ? "TLS HANDSHAKE FAILED (WRONG HOST NAME, OR AN UNTRUSTED CERTIFICATE)"
        : e is SocketException se && se.SocketErrorCode == SocketError.TimedOut ? "TIMED OUT"
        : e is SocketException sh && (sh.SocketErrorCode == SocketError.HostNotFound
                                      || sh.SocketErrorCode == SocketError.NoData) ? "NO SUCH HOST"
        : e is SocketException ? "REFUSED"
        : e is IOException ? "THE CONNECTION BROKE PART WAY THROUGH"
        : "UNREACHABLE";

    void PushConnErr(string host, int port, string why) =>
        Push(Value.OfRec(Prelude.Err, new[]
        {
            Value.OfStr($"CANNOT REACH '{host}:{port}' ({why})"),
            Value.OfNum(0),
        }));

    /// <summary>All builtin words, dispatched by folded name.
    /// Returns true if the word was handled.</summary>
    public bool Builtin(string w, int line)
    {
        switch (w)
        {
            /* ---- stack shuffling ---- */
            case "DUP": { Value a = Pop(line); Push(a); Push(a); return true; }
            case "DROP": Pop(line); return true;
            case "SWAP": { Value b = Pop(line), a = Pop(line); Push(b); Push(a); return true; }
            case "OVER": { Value b = Pop(line), a = Pop(line); Push(a); Push(b); Push(a); return true; }
            case "ROT": { Value c = Pop(line), b = Pop(line), a = Pop(line); Push(b); Push(c); Push(a); return true; }
            case "NIP": { Value b = Pop(line); Pop(line); Push(b); return true; }
            case "TUCK": { Value b = Pop(line), a = Pop(line); Push(b); Push(a); Push(b); return true; }
            case "DEPTH": PushNum(Stk.Count); return true;

            /* ---- arithmetic ---- */
            case "+": { double b = PopNum(line, w), a = PopNum(line, w); PushNum(a + b); return true; }
            case "-": { double b = PopNum(line, w), a = PopNum(line, w); PushNum(a - b); return true; }
            case "*": { double b = PopNum(line, w), a = PopNum(line, w); PushNum(a * b); return true; }
            case "/":
            {
                double b = PopNum(line, w), a = PopNum(line, w);
                if (b == 0) throw Die(line, "division by zero");
                PushNum(a / b); return true;
            }
            case "MOD":
            {
                double b = PopNum(line, w), a = PopNum(line, w);
                if (b == 0) throw Die(line, "MOD: division by zero");
                PushNum(a % b); return true;    // C fmod semantics
            }
            case "WRAP":
            {
                // Floored modulo: result carries the divisor's sign, so
                // Wrap(-10, 360) is 350, not -10 — angle and index wrapping.
                double b = PopNum(line, w), a = PopNum(line, w);
                if (b == 0) throw Die(line, "WRAP: division by zero");
                PushNum(a - b * Math.Floor(a / b)); return true;
            }
            case "NEGATE": PushNum(-PopNum(line, w)); return true;
            case "ABS": PushNum(Math.Abs(PopNum(line, w))); return true;
            case "SGN": { double a = PopNum(line, w); PushNum(a < 0 ? -1 : a > 0 ? 1 : 0); return true; }
            case "MIN": { double b = PopNum(line, w), a = PopNum(line, w); PushNum(a < b ? a : b); return true; }
            case "MAX": { double b = PopNum(line, w), a = PopNum(line, w); PushNum(a > b ? a : b); return true; }

            /* ---- bits: whole numbers below 2 ^ 53, checked and never cut ----
               These four are in this switch, and the Bytes words are not.
               A bit word is called in a hot loop, and a missed lookup here
               costs it about seven percent on the bench's Bit AND line. The
               bench showed no rise in the empty loop or in one builtin call
               with these four cases inside, as it did with seventeen. */
            case "BITAND":                      // ( a b -- c )
            {
                double bd = PopNum(line, w), ad = PopNum(line, w);
                long a = BitsOf(ad, line, w), b = BitsOf(bd, line, w);
                PushNum(a & b); return true;
            }
            case "BITOR":                       // ( a b -- c )
            {
                double bd = PopNum(line, w), ad = PopNum(line, w);
                long a = BitsOf(ad, line, w), b = BitsOf(bd, line, w);
                PushNum(a | b); return true;
            }
            case "BITXOR":                      // ( a b -- c )
            {
                double bd = PopNum(line, w), ad = PopNum(line, w);
                long a = BitsOf(ad, line, w), b = BitsOf(bd, line, w);
                PushNum(a ^ b); return true;
            }
            case "BITCOUNT":                    // ( a -- n ), the bits that are 1
                PushNum(System.Numerics.BitOperations.PopCount((ulong)BitsOf(PopNum(line, w), line, w)));
                return true;
            case "SQR":
            {
                double a = PopNum(line, w);
                if (a < 0) throw Die(line, "SQR of negative number");
                PushNum(Math.Sqrt(a)); return true;
            }
            case "FLOOR": PushNum(Math.Floor(PopNum(line, w))); return true;
            case "CEIL": PushNum(Math.Ceiling(PopNum(line, w))); return true;
            case "ROUND": PushNum(Math.Floor(PopNum(line, w) + 0.5)); return true;   // half-up
            case "FIX": PushNum(Math.Truncate(PopNum(line, w))); return true;   // toward zero, unlike FLOOR
            case "^":
            {
                double b = PopNum(line, w), a = PopNum(line, w);
                double r = Math.Pow(a, b);
                if (!double.IsFinite(r)) throw Die(line, "invalid exponentiation");
                PushNum(r); return true;
            }
            case "SIN": PushNum(Math.Sin(PopNum(line, w))); return true;
            case "COS": PushNum(Math.Cos(PopNum(line, w))); return true;
            case "TAN": PushNum(Math.Tan(PopNum(line, w))); return true;
            case "ATN": PushNum(Math.Atan(PopNum(line, w))); return true;
            case "ATN2": { double x = PopNum(line, w), y = PopNum(line, w); PushNum(Math.Atan2(y, x)); return true; }
            case "ASIN":
            {
                double a = PopNum(line, w);
                if (a < -1 || a > 1) throw Die(line, "ASIN outside [-1, 1]");
                PushNum(Math.Asin(a)); return true;
            }
            case "ACOS":
            {
                double a = PopNum(line, w);
                if (a < -1 || a > 1) throw Die(line, "ACOS outside [-1, 1]");
                PushNum(Math.Acos(a)); return true;
            }
            case "TANH": PushNum(Math.Tanh(PopNum(line, w))); return true;   // saturates to ±1, never overflows
            case "EXP": PushNum(Math.Exp(PopNum(line, w))); return true;
            case "LOG":
            {
                double a = PopNum(line, w);
                if (a <= 0) throw Die(line, "LOG of non-positive number");
                PushNum(Math.Log(a)); return true;
            }
            case "LOG10":
            {
                double a = PopNum(line, w);
                if (a <= 0) throw Die(line, "LOG10 of non-positive number");
                PushNum(Math.Log10(a)); return true;
            }
            case "PI": PushNum(Math.PI); return true;
            case "RND": PushNum(rnd.NextDouble()); return true;   // ( -- x ), in [0,1)
            case "SEED": rnd = new Random((int)PopNum(line, w)); return true;   // ( n -- ) reproducible RND

            /* ---- special functions (stats CDFs; not in System.Math) ---- */
            case "ERF":                         // ( x -- erf(x) ), odd, range (-1,1)
            {
                double x = PopNum(line, w);
                double p = GammaP(0.5, x * x);  // erf(|x|) = P(1/2, x^2)
                PushNum(x >= 0 ? p : -p);
                return true;
            }
            case "GAMMAP":                      // ( a x -- P(a,x) ), regularized lower incomplete gamma
            {
                double x = PopNum(line, w), a = PopNum(line, w);
                if (a <= 0) throw Die(line, "GAMMAP: A must be positive");
                if (x < 0) throw Die(line, "GAMMAP: X must be non-negative");
                PushNum(GammaP(a, x));
                return true;
            }
            case "BETAI":                       // ( a b x -- I_x(a,b) ), regularized incomplete beta
            {
                double x = PopNum(line, w), bb = PopNum(line, w), aa = PopNum(line, w);
                if (aa <= 0 || bb <= 0) throw Die(line, "BETAI: A and B must be positive");
                if (x < 0 || x > 1) throw Die(line, "BETAI: X outside [0, 1]");
                PushNum(BetaI(aa, bb, x));
                return true;
            }

            /* ---- errors and testing ---- */
            case "ERROR": throw Die(line, PopStr(line, w));
            case "ASSERT":                      // ( bool msg -- )
            {
                string msg = PopStr(line, w);
                if (!PopBool(line, w)) throw Die(line, $"ASSERTION FAILED: {msg}");
                return true;
            }
            case "INSTR":                       // ( s sub -- pos ), 0 if absent
            {
                string subs = PopStr(line, w), s = PopStr(line, w);
                if (subs.Length == 0) { PushNum(0); return true; }
                PushNum(s.IndexOf(subs, StringComparison.Ordinal) + 1);
                return true;
            }
            case "INSTRFROM":                   // ( s sub from -- pos ), 0 if absent
            {
                double from = PopNum(line, w);
                string subs = PopStr(line, w), s = PopStr(line, w);
                if (from < 1 || from != Math.Floor(from))
                    throw Die(line, "INSTRFROM: start must be a whole number, at least 1");
                // A start past the end is an ordinary answer — nothing occurs
                // there — but IndexOf throws on it, so the guard is the answer
                // and not tidiness. Ordinal to match INSTR above, without which
                // InstrFrom(s, sub, 1) would disagree with Instr(s, sub).
                if (subs.Length == 0 || from > s.Length) { PushNum(0); return true; }
                PushNum(s.IndexOf(subs, (int)from - 1, StringComparison.Ordinal) + 1);
                return true;
            }

            /* ---- comparison ---- */
            case "=":
            case "<>":
            {
                Value b = Pop(line), a = Pop(line);
                bool eq = EqualValues(a, b);
                PushBool(w == "=" ? eq : !eq);
                return true;
            }
            case "<":
            case ">":
            case "<=":
            case ">=":
            {
                Value b = Pop(line), a = Pop(line);
                double c;
                if (a.T == VType.Num && b.T == VType.Num) c = a.Num - b.Num;
                else if (a.T == VType.Str && b.T == VType.Str)
                    c = string.CompareOrdinal(a.Str, b.Str);
                else throw Die(line, $"{w} expects two NUMBERs or two STRINGs");
                PushBool(w switch { "<" => c < 0, ">" => c > 0, "<=" => c <= 0, _ => c >= 0 });
                return true;
            }

            /* ---- logic (strict postfix words; the expression dialect
             * compiles AND/OR to short-circuiting conditionals) ---- */
            case "AND": { bool b = PopBool(line, w), a = PopBool(line, w); PushBool(a && b); return true; }
            case "OR": { bool b = PopBool(line, w), a = PopBool(line, w); PushBool(a || b); return true; }
            case "NOT": PushBool(!PopBool(line, w)); return true;
            case "TRUE": PushBool(true); return true;
            case "FALSE": PushBool(false); return true;

            /* ---- strings ---- */
            case "&":
            {
                // A short result is joined at once. Past the threshold the
                // answer is one rope node over the two operands, copying
                // nothing; the text is built once, when first read (see
                // Value.Str). Both operands are flat when the total is
                // short, because a rope is only ever made above it.
                Value b = PopStrVal(line, w), a = PopStrVal(line, w);
                if (a.StrLength + b.StrLength <= Value.RopeThreshold) PushStr(a.Str + b.Str);
                else Push(Value.OfRope(a, b));
                return true;
            }
            case "LEN": PushNum(PopStrVal(line, w).StrLength); return true;
            case "STR": PushStr(Format.Num(PopNum(line, w))); return true;
            case "VAL":
            {
                string s = PopStr(line, w);
                if (!Strtod(s, out double v)) throw Die(line, $"VAL: '{s}' is not a number");
                PushNum(v); return true;
            }
            case "ISNUMERIC":                   // ( s -- bool ), true iff VAL would succeed
                PushBool(Strtod(PopStr(line, w), out _)); return true;
            case "VALOR":                       // ( s fallback -- n ), total VAL
            {
                double d = PopNum(line, w);
                string s = PopStr(line, w);
                PushNum(Strtod(s, out double v) ? v : d); return true;
            }
            case "LEFT":
            {
                int n = (int)PopNum(line, w);
                string s = PopStr(line, w);
                n = Math.Clamp(n, 0, s.Length);
                PushStr(s[..n]); return true;
            }
            case "RIGHT":
            {
                int n = (int)PopNum(line, w);
                string s = PopStr(line, w);
                n = Math.Clamp(n, 0, s.Length);
                PushStr(s[(s.Length - n)..]); return true;
            }
            case "MID":                         // ( s start len -- s' ), 1-based
            {
                int n = (int)PopNum(line, w);
                int start = (int)PopNum(line, w);
                string s = PopStr(line, w);
                if (start < 1) start = 1;
                if (start > s.Length) { PushStr(""); return true; }
                if (n < 0) n = 0;
                if (start - 1 + n > s.Length) n = s.Length - (start - 1);
                PushStr(s.Substring(start - 1, n)); return true;
            }
            case "CHR":
            {
                int c = (int)PopNum(line, w);
                PushStr(c == 0 ? "" : ((char)c).ToString());   // NUL ends a C string
                return true;
            }
            case "ASC":
            {
                string s = PopStr(line, w);
                if (s.Length == 0) throw Die(line, "ASC of empty string");
                PushNum(s[0]); return true;
            }
            case "CODES":                       // ( s -- arr ), total
            {
                string s = PopStr(line, w);
                var res = new Value[s.Length];
                for (int i = 0; i < s.Length; i++) res[i] = Value.OfNum(s[i]);
                Push(Value.OfArr(res)); return true;
            }
            case "CODEAT":                      // ( s k -- n ), 1-based
            {
                double k = PopNum(line, w);
                string s = PopStr(line, w);
                // Two bounds, two messages. Below 1 is a counting mistake;
                // past the end is a length mistake, and carries the length so
                // the caller can see the off-by-one. MID clamps here instead,
                // which is what puts the abort a word away from the mistake.
                if (k < 1 || k != Math.Floor(k))
                    throw Die(line, "CODEAT: position must be a whole number, at least 1");
                if (k > s.Length)
                    throw Die(line, $"CODEAT: position {Format.Num(k)} is past the end of a {s.Length}-character string");
                PushNum(s[(int)k - 1]); return true;
            }
            case "FROMCODES":                   // ( seq -- s ), the inverse of CODES
            {
                Value a = PopSeq(line, w);
                var sb = new StringBuilder(SeqLen(a));
                foreach (Value v in SeqValues(a, line, w))
                {
                    if (v.T != VType.Num)
                        throw Die(line, $"{w} expects a NUMBER, got {Value.TypeName(v.T)}");
                    // Checked before the cast, never after: (char) on a double
                    // truncates and wraps silently, which is the bug CHR's own
                    // 0..65535 refusal exists to prevent.
                    if (v.Num != Math.Floor(v.Num))
                        throw Die(line, $"FROMCODES: code {Format.Num(v.Num)} is not a whole number");
                    if (v.Num < 0 || v.Num > 65535)
                        throw Die(line, $"FROMCODES: code {Format.Num(v.Num)} is outside 0 to 65535");
                    sb.Append((char)v.Num);     // 0 appends a real NUL, unlike CHR
                }
                PushStr(sb.ToString()); return true;
            }
            case "UPPER":
            case "LOWER":
            {
                string s = PopStr(line, w);
                var sb = new StringBuilder(s.Length);
                foreach (char ch in s)                        // ASCII, like C's toupper
                    sb.Append(w == "UPPER"
                        ? ch is >= 'a' and <= 'z' ? (char)(ch - 32) : ch
                        : ch is >= 'A' and <= 'Z' ? (char)(ch + 32) : ch);
                PushStr(sb.ToString()); return true;
            }

            case "SPLIT":                       // ( s sep -- parts ), every field, empties kept
            {
                // A builtin so a string of any length splits in one pass:
                // str.shoddy's Def recursed once per field and built its
                // answer with Prepend on the way out, a frame per field.
                string sep = PopStr(line, w), s = PopStr(line, w);
                if (sep.Length == 0) throw Die(line, "SPLIT: EMPTY SEPARATOR");
                string[] parts = s.Split(sep, StringSplitOptions.None);
                var vals = new Value[parts.Length];
                for (int k = 0; k < parts.Length; k++) vals[k] = Value.OfStr(parts[k]);
                Push(NewValueList(vals, line));
                return true;
            }
            case "JOIN":                        // ( xs sep -- s ), one pass over the pieces
            {
                // A builtin so that joining n pieces costs their total
                // length once, whether or not any of them is a rope. It
                // was str.shoddy's Fold over &, which copied the growing
                // answer at every step.
                string sep = PopStr(line, w);
                Value xs = PopSeq(line, w);
                var sb = new StringBuilder();
                bool first = true;
                foreach (Value v in SeqValues(xs, line, w))
                {
                    if (v.T != VType.Str)
                        throw Die(line, $"JOIN expects a LIST of STRINGs, got {Value.TypeName(v.T)}");
                    if (!first) sb.Append(sep);
                    sb.Append(v.Str);
                    first = false;
                }
                PushStr(sb.ToString());
                return true;
            }

            /* ---- I/O ---- */
            case "PRINT":
                Printer.PrintValue(O, Pop(line));
                O.Write('\n');
                return true;
            case "READFILE":                    // ( path -- s ) whole file
            {
                string path = PopPath(line, w);
                byte[] buf;
                try { buf = File.ReadAllBytes(path); }
                catch (Exception) { throw Die(line, $"READFILE: cannot open '{path}'"); }
                PushStr(Bytes.GetString(buf));
                return true;
            }
            case "TRYREADFILE":                 // ( path -- Result )
            {
                // READFILE with the failure REPORTED rather than fatal, and
                // the twin TRYWRITEFILE has always had. Whole-file reads were
                // the one I/O family with no guarded form: writes answer
                // through TRYWRITEFILE, binary reads pre-flight through
                // BSIZE, but a mistyped path handed to READFILE ends the run,
                // and FILEEXISTS cannot stand in for the question -- a
                // directory reports false and an unreadable existing file
                // reports true.
                //
                // It answers the LANGUAGE's own Result rather than a Boolean
                // or a flat Array, because unlike TRYWRITEFILE it has a
                // payload to carry on success and a reason worth telling
                // apart on failure. Ok(text) or Err(why, 0) -- At is 0
                // because a failure to open has no position in the file.
                // Prelude's TypeDefs are the one shared instance, so the
                // record this pushes matches a Case Ok in any weave (the
                // usual "a builtin cannot reach a TypeDef" bar applies to
                // MACHINE types, not to the four the language predeclares).
                string? path = PopPathOr(line, w, out string readAsked);
                if (path is null)
                {
                    Push(Value.OfRec(Prelude.Err, new[]
                    {
                        Value.OfStr($"CANNOT READ '{readAsked}' (OUTSIDE THE FILE ROOT)"),
                        Value.OfNum(0),
                    }));
                    return true;
                }
                byte[] buf;
                try { buf = File.ReadAllBytes(path); }
                catch (Exception e) when (e is not ShoddyError)
                {
                    Push(Value.OfRec(Prelude.Err, new[]
                    {
                        Value.OfStr($"CANNOT READ '{readAsked}' ({ReadWhy(e, path)})"),
                        Value.OfNum(0),
                    }));
                    return true;
                }
                Push(Value.OfRec(Prelude.Ok, new[] { Value.OfStr(Bytes.GetString(buf)) }));
                return true;
            }
            case "TRYREADLINES":                // ( path -- Result ) the file's lines, guarded
            {
                // The line-oriented read, native: the lines come off a
                // StreamReader one at a time -- the read-a-line, add-to-the-
                // list loop -- so a file's length costs nothing but the list
                // that holds it, and the read sits beside TRYREADFILE with the
                // same guard and the same Err phrases rather than being a
                // whole-file read split afterwards. (file.shoddy's ReadLines
                // was a Def over READFILE and str's Split until the autumn of
                // 2026, and died of a stack overflow on a long file; that is
                // no longer possible, and the native read stays for its
                // shape.) Same decoding as READFILE (one byte, one
                // character, no BOM sniffing), the same file-root guard, and
                // the same Err phrases as TRYREADFILE. A line ends at \n, \r\n
                // or a bare \r; a final newline closes the last line rather
                // than opening an empty one; an empty file is Ok of an empty
                // list. ReadLines in file.shoddy is the aborting form, defined
                // over this one.
                string? path = PopPathOr(line, w, out string linesAsked);
                if (path is null)
                {
                    Push(Value.OfRec(Prelude.Err, new[]
                    {
                        Value.OfStr($"CANNOT READ '{linesAsked}' (OUTSIDE THE FILE ROOT)"),
                        Value.OfNum(0),
                    }));
                    return true;
                }
                var lines = new List<Value>();
                try
                {
                    using var reader = new StreamReader(path, Bytes, false);
                    for (string? text = reader.ReadLine(); text is not null; text = reader.ReadLine())
                        lines.Add(Value.OfStr(text));
                }
                catch (Exception e) when (e is not ShoddyError)
                {
                    Push(Value.OfRec(Prelude.Err, new[]
                    {
                        Value.OfStr($"CANNOT READ '{linesAsked}' ({ReadWhy(e, path)})"),
                        Value.OfNum(0),
                    }));
                    return true;
                }
                Push(Value.OfRec(Prelude.Ok, new[] { NewValueList(lines, line) }));
                return true;
            }
            case "WRITEFILE":
            case "APPENDFILE":
            {
                string s = PopStr(line, w);     // ( path s -- )
                string path = PopPath(line, w);
                try
                {
                    using var f = new FileStream(path,
                        w == "WRITEFILE" ? FileMode.Create : FileMode.Append, FileAccess.Write);
                    f.Write(Bytes.GetBytes(s));
                }
                catch (Exception e) when (e is not ShoddyError)
                {
                    throw Die(line, $"{w}: cannot open '{path}'");
                }
                return true;
            }
            case "TRYWRITEFILE":                // ( path s -- ok )
            {
                // WRITEFILE with the failure reported rather than fatal.
                // Shoddy has no catchable errors, so without this "can this
                // path be written?" is an unaskable question -- FILEEXISTS
                // cannot answer it, since a directory reports false and an
                // unwritable existing file reports true.
                string s = PopStr(line, w);
                string? path = PopPathOr(line, w, out _);
                if (path is null) { PushBool(false); return true; }
                try
                {
                    using var f = new FileStream(path, FileMode.Create, FileAccess.Write);
                    f.Write(Bytes.GetBytes(s));
                    PushBool(true);
                }
                catch (Exception e) when (e is not ShoddyError)
                {
                    PushBool(false);
                }
                return true;
            }
            case "FILEEXISTS":                  // ( path -- bool )
            {
                // A path outside the root answers FALSE rather than
                // aborting: the word's whole job is to answer a question
                // without a fuss, and "no" is both the containing answer
                // and the true one from inside the boundary. Aborting
                // here would also make the word a probe for what exists
                // outside, which is the opposite of the point.
                string? probe = PopPathOr(line, w, out _);
                PushBool(probe != null && File.Exists(probe));
                return true;
            }
            case "DELETEFILE":                  // ( path -- )
            {
                string path = PopPath(line, w);
                try
                {
                    if (!File.Exists(path)) throw new IOException();
                    File.Delete(path);
                }
                catch (Exception e) when (e is not ShoddyError)
                {
                    throw Die(line, $"DELETEFILE: cannot delete '{path}'");
                }
                return true;
            }
            case "TRYDELETEFILE":               // ( path -- ok )
            {
                // DELETEFILE with the failure reported rather than fatal, and
                // the last of the aborting file words to get a guarded twin.
                // FILEEXISTS cannot stand in for it: a file that exists can
                // still be locked, read-only or a directory when the delete
                // lands, and DELETEFILE then ends the run. Answers a Boolean
                // rather than a Result because, unlike a read, there is no
                // payload to carry back and nothing a caller would do
                // differently per reason -- the file is gone or it is not.
                //
                // Deleting a path that was ALREADY absent answers False, not
                // True, matching DELETEFILE's own view that a missing file is
                // a failed delete. A caller who means "make sure it is gone"
                // writes that as an ignored answer, which reads as the
                // intention it is.
                string? path = PopPathOr(line, w, out _);
                if (path is null) { PushBool(false); return true; }
                try
                {
                    if (!File.Exists(path)) { PushBool(false); return true; }
                    File.Delete(path);
                    PushBool(true);
                }
                catch (Exception e) when (e is not ShoddyError)
                {
                    PushBool(false);
                }
                return true;
            }

            /* binary random-access: handles are NUMBERs, positions are
             * 1-based bytes, GET/PUT advance. NUMBER = 8-byte native-endian
             * double, BOOLEAN = 1 byte, strings = fixed zero-padded fields. */
            case "BOPEN":                       // ( path -- handle )
            {
                string path = PopPath(line, w);
                int slot = Array.IndexOf(files, null);
                if (slot < 0) throw Die(line, "BOPEN: too many open files");
                try
                {
                    files[slot] = new FileStream(path, FileMode.OpenOrCreate,
                                                 FileAccess.ReadWrite);
                }
                catch (Exception e) when (e is not ShoddyError)
                {
                    throw Die(line, $"BOPEN: cannot open '{path}'");
                }
                PushNum(slot + 1);
                return true;
            }
            case "TRYBOPEN":                    // ( path -- Result )
            {
                // BOPEN with the failure REPORTED rather than fatal, and with
                // the OpenOrCreate wart removed: this opens an EXISTING file
                // only. That distinction is the whole reason it exists.
                // BOPEN's FileMode.OpenOrCreate means a failed READ leaves an
                // empty file behind, so a caller that wanted to ask "is there
                // a model at this path?" damages the answer by asking; and
                // nothing can ask a file its size or its magic number without
                // opening it first, so there was no way to pre-flight a
                // binary read at all. Both halves are why the binary model
                // formats could never be reached from a reckoner session.
                //
                // Answers the language's own Result, like TRYREADFILE and for
                // the same reason: there is a payload on success (the handle)
                // and reasons worth telling apart on failure. Err's At is 0 --
                // a failure to open has no position in the file.
                //
                // The handle it carries is still a handle, and R3.5(b) still
                // keeps it off a session's stack. What this changes is that a
                // WORD can now open, check, read and close inside its own
                // body without a bad file ending the run mid-way, which is
                // what a seed needs and all it needs.
                string? path = PopPathOr(line, w, out string openAsked);
                if (path is null)
                {
                    Push(Value.OfRec(Prelude.Err, new[]
                    {
                        Value.OfStr($"CANNOT OPEN '{openAsked}' (OUTSIDE THE FILE ROOT)"),
                        Value.OfNum(0),
                    }));
                    return true;
                }
                int slot = Array.IndexOf(files, null);
                if (slot < 0)
                {
                    Push(Value.OfRec(Prelude.Err, new[]
                    {
                        Value.OfStr($"CANNOT OPEN '{openAsked}' (TOO MANY OPEN FILES)"),
                        Value.OfNum(0),
                    }));
                    return true;
                }
                try
                {
                    // FileShare.None, explicitly: the default (Read) is only
                    // enforced by the OS on Windows. On Unix, .NET only backs
                    // a share mode with an advisory flock() when it is None —
                    // anything looser is unenforced there, so two opens of
                    // the same path would silently both succeed on Linux
                    // while correctly conflicting on Windows.
                    files[slot] = new FileStream(path, FileMode.Open,
                                                 FileAccess.ReadWrite, FileShare.None);
                }
                catch (Exception e) when (e is not ShoddyError)
                {
                    Push(Value.OfRec(Prelude.Err, new[]
                    {
                        Value.OfStr($"CANNOT OPEN '{path}' ({ReadWhy(e, path)})"),
                        Value.OfNum(0),
                    }));
                    return true;
                }
                Push(Value.OfRec(Prelude.Ok, new[] { Value.OfNum(slot + 1) }));
                return true;
            }
            case "BCLOSE":                      // ( h -- )
            {
                double h = PopNum(line, w);
                BinHandle(h, line, w).Dispose();
                files[(int)h - 1] = null;
                return true;
            }
            case "SEEK":                        // ( h pos -- ), 1-based bytes
            {
                double pos = PopNum(line, w);
                FileStream f = BinHandle(PopNum(line, w), line, w);
                if (pos < 1) throw Die(line, "SEEK: position must be at least 1");
                f.Position = (long)pos - 1;
                return true;
            }
            case "BPOS":                        // ( h -- pos )
                PushNum(BinHandle(PopNum(line, w), line, w).Position + 1);
                return true;
            case "BSIZE":                       // ( h -- bytes )
                PushNum(BinHandle(PopNum(line, w), line, w).Length);
                return true;
            case "PUTNUM":                      // ( h n -- ), 8 bytes
            {
                double d = PopNum(line, w);
                FileStream f = BinHandle(PopNum(line, w), line, w);
                f.Write(BitConverter.GetBytes(d));
                return true;
            }
            case "GETNUM":                      // ( h -- n )
            {
                FileStream f = BinHandle(PopNum(line, w), line, w);
                var buf = new byte[8];
                if (f.ReadAtLeast(buf, 8, false) != 8)
                    throw Die(line, "GETNUM: read past end of file");
                PushNum(BitConverter.ToDouble(buf));
                return true;
            }
            case "PUTBOOL":                     // ( h b -- ), 1 byte
            {
                byte c = PopBool(line, w) ? (byte)1 : (byte)0;
                FileStream f = BinHandle(PopNum(line, w), line, w);
                f.WriteByte(c);
                return true;
            }
            case "GETBOOL":                     // ( h -- b )
            {
                FileStream f = BinHandle(PopNum(line, w), line, w);
                int c = f.ReadByte();
                if (c < 0) throw Die(line, "GETBOOL: read past end of file");
                PushBool(c != 0);
                return true;
            }
            case "PUTSTR":                      // ( h s len -- ), fixed field
            {
                int len = (int)PopNum(line, w);
                string s = PopStr(line, w);
                FileStream f = BinHandle(PopNum(line, w), line, w);
                if (len < 1) throw Die(line, "PUTSTR: field length must be at least 1");
                byte[] sb = Bytes.GetBytes(s);
                if (sb.Length > len)
                    throw Die(line, $"PUTSTR: string of {sb.Length} bytes exceeds the {len}-byte field");
                f.Write(sb);
                for (int k = sb.Length; k < len; k++) f.WriteByte(0);
                return true;
            }
            case "GETSTR":                      // ( h len -- s ), strips padding
            {
                int len = (int)PopNum(line, w);
                FileStream f = BinHandle(PopNum(line, w), line, w);
                if (len < 1) throw Die(line, "GETSTR: field length must be at least 1");
                var buf = new byte[len];
                if (f.ReadAtLeast(buf, len, false) != len)
                    throw Die(line, "GETSTR: read past end of file");
                string s = Bytes.GetString(buf);
                int z = s.IndexOf('\0');        // C strings end at the first NUL
                PushStr(z < 0 ? s : s[..z]);
                return true;
            }
            /* ---- TCP/IP sockets ----------------------------------------
             * Handles are NUMBERs, like file handles. Payloads cross as
             * STRINGs through the Latin1 Bytes codec (1 char = 1 byte), the
             * same binary-safe convention ReadFile and PutStr use. Every
             * readiness op is NON-BLOCKING: TCPRECV yields "" when no data
             * has arrived, TCPACCEPT yields 0 when no client is waiting, so
             * a program polls (optionally around Sleep) and never freezes a
             * scribbler window or a debug session. TCPRECV returns "" for
             * both "nothing yet" and "peer closed" — TCPEOF tells them
             * apart. The whole family is gated behind --allow-net. */
            case "TCPCONNECT":                  // ( host port -- h )
            {
                RequireNet(line, w);
                int port = (int)PopNum(line, w);
                string host = PopStr(line, w);
                int slot = SockSlot(line, w);
                Socket sk = new(SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    // Bounded handshake: a dead host must not hang the run.
                    if (!sk.ConnectAsync(host, port).Wait(ConnectTimeoutMs))
                    {
                        sk.Dispose();
                        throw Die(line, $"TCPCONNECT: '{host}:{port}' timed out");
                    }
                    sk.Blocking = false;        // every op hereafter returns at once
                }
                catch (Exception e) when (e is not ShoddyError)
                {
                    sk.Dispose();
                    throw Die(line, $"TCPCONNECT: cannot reach '{host}:{port}'");
                }
                socks[slot] = sk;
                PushNum(slot + 1);
                return true;
            }
            case "NETALLOWED":                  // ( -- bool )
                // Whether the network capability is on, ASKED rather than
                // discovered by dying. Every other TCP word begins with
                // RequireNet, which aborts — so without this a bridged word
                // could not tell "no network" from "no answer" except by
                // ending the run, and a seed may not do that. It is
                // deliberately NOT gated itself: the question has to stay
                // askable when the answer is no.
                PushBool(netOK);
                return true;
            case "TRYTCPCONNECT":               // ( host port -- Result )
            {
                // TCPCONNECT with every failure REPORTED rather than fatal.
                // TCPCONNECT can die three ways — no capability, no free
                // slot, no host — and a session mistyping a hostname is an
                // ordinary thing rather than the end of a session. The
                // reasons are a closed set of Shoddy's own, never the
                // platform's socket text, for the reason TryReadFile's are.
                //
                // The handle it carries is still a handle, and R3.5(b) still
                // keeps it off a session's stack. This exists so a WORD can
                // connect, ask and close inside its own body, which is what
                // a request/response bridge needs and all it needs.
                int cport = (int)PopNum(line, w);
                string chost = PopStr(line, w);
                if (!netOK)
                {
                    PushConnErr(chost, cport, "NETWORK IS DISABLED");
                    return true;
                }
                int cslot = Array.IndexOf(socks, null);
                if (cslot < 0)
                {
                    PushConnErr(chost, cport, "TOO MANY OPEN SOCKETS");
                    return true;
                }
                Socket csk = new(SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    if (!csk.ConnectAsync(chost, cport).Wait(ConnectTimeoutMs))
                    {
                        csk.Dispose();
                        PushConnErr(chost, cport, "TIMED OUT");
                        return true;
                    }
                    csk.Blocking = false;
                }
                catch (Exception e) when (e is not ShoddyError)
                {
                    csk.Dispose();
                    PushConnErr(chost, cport, "NO SUCH HOST OR REFUSED");
                    return true;
                }
                socks[cslot] = csk;
                Push(Value.OfRec(Prelude.Ok, new[] { Value.OfNum(cslot + 1) }));
                return true;
            }
            case "TRYTCPREQUEST":               // ( host port secure msg -- Result )
            {
                // THE WHOLE CONVERSATION, GUARDED, AS ONE WORD: connect,
                // optionally secure, send, read to end of reply, close.
                // Ok(reply) or Err(why, 0), and no socket is ever visible.
                //
                // WHY A WHOLE OPERATION RATHER THAN GUARDED PARTS. The
                // request/response shape needs five steps and TCPSEND and
                // TCPRECV alone die eight ways between them on ordinary
                // network faults — so a bridge built from guarded pieces
                // would be a socket that has to be closed on each of a
                // dozen error paths, and a leak on the one that was
                // missed. Doing it here means the socket cannot outlive
                // the word: every exit runs through the same close.
                // TRYREADFILE settled the same question the same way,
                // guarding the whole read rather than open/read/close.
                //
                // IT CANNOT HANG, which matters more at a prompt than in a
                // program. net.shoddy's RecvAll polls until the peer
                // closes and never returns against a keep-alive server;
                // this is bounded by a read deadline and gives back what
                // it has when the deadline passes.
                string msg = PopStr(line, w);
                bool secure = PopBool(line, w);
                int rport = (int)PopNum(line, w);
                string rhost = PopStr(line, w);
                if (!netOK)
                {
                    PushConnErr(rhost, rport, "NETWORK IS DISABLED");
                    return true;
                }
                Socket rsk = new(SocketType.Stream, ProtocolType.Tcp);
                SslStream? rss = null;
                try
                {
                    if (!rsk.ConnectAsync(rhost, rport).Wait(ConnectTimeoutMs))
                    {
                        PushConnErr(rhost, rport, "TIMED OUT");
                        return true;
                    }
                    if (secure)
                    {
                        rss = new SslStream(new NetworkStream(rsk, ownsSocket: false), false,
                            (sender, cert, chain, errors) =>
                                tlsInsecure || errors == SslPolicyErrors.None);
                        if (!rss.AuthenticateAsClientAsync(rhost).Wait(TlsHandshakeTimeoutMs))
                        {
                            PushConnErr(rhost, rport, "TLS HANDSHAKE TIMED OUT");
                            return true;
                        }
                        rss.ReadTimeout = TlsReadTimeoutMs;
                    }
                    else
                    {
                        rsk.SendTimeout = ConnectTimeoutMs;
                        rsk.ReceiveTimeout = TlsReadTimeoutMs;
                    }
                    byte[] outb = Bytes.GetBytes(msg);
                    if (rss != null) rss.Write(outb, 0, outb.Length);
                    else
                    {
                        int sent = 0;
                        while (sent < outb.Length)
                        {
                            int n = rsk.Send(outb, sent, outb.Length - sent, SocketFlags.None);
                            if (n <= 0) break;
                            sent += n;
                        }
                    }
                    var got = new MemoryStream();
                    var buf = new byte[4096];
                    while (true)
                    {
                        int n = rss != null ? rss.Read(buf, 0, buf.Length)
                                            : rsk.Receive(buf, 0, buf.Length, SocketFlags.None);
                        if (n <= 0) break;
                        got.Write(buf, 0, n);
                    }
                    Push(Value.OfRec(Prelude.Ok, new[]
                        { Value.OfStr(Bytes.GetString(got.ToArray())) }));
                }
                catch (Exception e) when (e is not ShoddyError)
                {
                    PushConnErr(rhost, rport, RequestWhy(e));
                }
                finally
                {
                    rss?.Dispose();
                    try { rsk.Dispose(); } catch (Exception) { }
                }
                return true;
            }
            case "TCPLISTEN":                   // ( host port -- h ), host is an IP literal
            {
                RequireNet(line, w);
                int port = (int)PopNum(line, w);
                string host = PopStr(line, w);
                int slot = SockSlot(line, w);
                Socket sk = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    if (!IPAddress.TryParse(host, out IPAddress? ip))
                        throw Die(line, $"TCPLISTEN: '{host}' is not an IP address (try \"127.0.0.1\")");
                    sk.Bind(new IPEndPoint(ip, port));
                    sk.Listen(16);
                    sk.Blocking = false;
                }
                catch (Exception e) when (e is not ShoddyError)
                {
                    sk.Dispose();
                    throw Die(line, $"TCPLISTEN: cannot bind {host}:{port}");
                }
                socks[slot] = sk;
                PushNum(slot + 1);
                return true;
            }
            case "TCPACCEPT":                   // ( h -- connH ), 0 when none pending
            {
                RequireNet(line, w);
                Socket srv = SockHandle(PopNum(line, w), line, w);
                Socket? c = null;
                try
                {
                    if (srv.Poll(0, SelectMode.SelectRead))   // a client is waiting?
                        c = srv.Accept();
                }
                catch (SocketException) { c = null; }
                if (c == null) { PushNum(0); return true; }
                int slot = Array.IndexOf(socks, null);
                if (slot < 0) { c.Dispose(); throw Die(line, "TCPACCEPT: too many open sockets"); }
                c.Blocking = false;
                socks[slot] = c;
                PushNum(slot + 1);
                return true;
            }
            case "TCPSECURE":                   // ( h host -- )
            {
                // host drives BOTH the SNI extension and certificate name
                // validation, so it is a parameter rather than something
                // remembered from TCPCONNECT — which may have been given a
                // bare IP, and an IP is not a name a certificate can match.
                RequireNet(line, w);
                string host = PopStr(line, w);
                int k = (int)PopNum(line, w);
                Socket sk = SockHandle(k, line, w);
                if (tls[k - 1] != null) throw Die(line, "TCPSECURE: already secured");
                if (!sk.Connected) throw Die(line, "TCPSECURE: handle is a listener");
                SslStream? ss = null;
                try
                {
                    sk.Blocking = true;         // SslStream cannot drive a non-blocking socket
                    ss = new SslStream(new NetworkStream(sk, ownsSocket: false), false,
                        (sender, cert, chain, errors) =>
                            tlsInsecure || errors == SslPolicyErrors.None);
                    if (!ss.AuthenticateAsClientAsync(host).Wait(TlsHandshakeTimeoutMs))
                        throw new TimeoutException("handshake timed out");
                    ss.ReadTimeout = TlsReadTimeoutMs;
                }
                catch (Exception e) when (e is not ShoddyError)
                {
                    // A connection whose handshake failed has no useful
                    // half-open state to offer a language with no catchable
                    // errors, so the handle dies with it.
                    ss?.Dispose();
                    sk.Dispose();
                    socks[k - 1] = null;
                    tls[k - 1] = null;
                    tlsEof[k - 1] = false;
                    Exception inner = e is AggregateException ag ? ag.GetBaseException() : e;
                    throw Die(line, $"TCPSECURE: handshake with '{host}' failed: {inner.Message}");
                }
                tls[k - 1] = ss;
                tlsEof[k - 1] = false;
                return true;
            }
            case "TCPSEND":                     // ( h s -- )
            {
                RequireNet(line, w);
                string s = PopStr(line, w);
                int sh = (int)PopNum(line, w);
                Socket sk = SockHandle(sh, line, w);
                if (tls[sh - 1] is SslStream sec)
                {
                    // Blocking, and naturally bounded by TCP itself.
                    byte[] enc = Bytes.GetBytes(s);
                    try { sec.Write(enc, 0, enc.Length); sec.Flush(); }
                    catch (Exception e) when (e is not ShoddyError)
                    {
                        throw Die(line, $"TCPSEND: {e.Message}");
                    }
                    return true;
                }
                byte[] data = Bytes.GetBytes(s);
                int sent = 0;
                try
                {
                    while (sent < data.Length)
                    {
                        int n = sk.Send(data, sent, data.Length - sent,
                                        SocketFlags.None, out SocketError err);
                        if (n > 0) { sent += n; continue; }
                        if (err == SocketError.WouldBlock)
                        {
                            // Send buffer full: wait (bounded) for it to drain
                            // rather than spin or drop bytes.
                            if (!sk.Poll(SendPollMicros, SelectMode.SelectWrite))
                                throw Die(line, "TCPSEND: send timed out");
                            continue;
                        }
                        throw Die(line, $"TCPSEND: {err}");
                    }
                }
                catch (SocketException e)
                {
                    throw Die(line, $"TCPSEND: {e.SocketErrorCode}");
                }
                return true;
            }
            case "TCPRECV":                     // ( h max -- s ), "" when nothing pending
            {
                RequireNet(line, w);
                int max = (int)PopNum(line, w);
                int rh = (int)PopNum(line, w);
                Socket sk = SockHandle(rh, line, w);
                if (max < 1) throw Die(line, "TCPRECV: byte count must be at least 1");
                if (tls[rh - 1] is SslStream sec)
                {
                    // Blocks until data, EOF or the read timeout. "" means
                    // EOF here and ONLY EOF — there is no "nothing yet"
                    // answer to give once records are in the way.
                    var sbuf = new byte[max];
                    int sn;
                    try { sn = sec.Read(sbuf, 0, max); }
                    catch (IOException) { throw Die(line, "TCPRECV: secure read timed out"); }
                    catch (Exception e) when (e is not ShoddyError)
                    {
                        throw Die(line, $"TCPRECV: {e.Message}");
                    }
                    if (sn == 0) tlsEof[rh - 1] = true;
                    PushStr(Bytes.GetString(sbuf, 0, sn));
                    return true;
                }
                var buf = new byte[max];
                int n;
                try
                {
                    n = sk.Receive(buf, 0, max, SocketFlags.None, out SocketError err);
                    if (err == SocketError.WouldBlock) { PushStr(""); return true; }
                    if (err != SocketError.Success) throw Die(line, $"TCPRECV: {err}");
                }
                catch (SocketException e) when (e.SocketErrorCode == SocketError.WouldBlock)
                {
                    PushStr(""); return true;   // no data available right now
                }
                // n == 0 is a clean peer close: also "", disambiguated by TCPEOF
                PushStr(Bytes.GetString(buf, 0, n));
                return true;
            }
            case "TCPEOF":                      // ( h -- bool ), has the peer closed?
            {
                RequireNet(line, w);
                int eh = (int)PopNum(line, w);
                Socket sk = SockHandle(eh, line, w);
                if (tls[eh - 1] != null)
                {
                    // Poll cannot see through the records, so the flag a
                    // zero-length secure read left behind is the only truth.
                    PushBool(tlsEof[eh - 1]);
                    return true;
                }
                bool closed;
                // Readable with nothing buffered is the standard closed signal.
                try { closed = sk.Poll(0, SelectMode.SelectRead) && sk.Available == 0; }
                catch (SocketException) { closed = true; }
                PushBool(closed);
                return true;
            }
            case "TCPPOLL":                     // ( h -- bool ), would recv/accept find something now?
            {
                RequireNet(line, w);
                int ph = (int)PopNum(line, w);
                Socket sk = SockHandle(ph, line, w);
                // It cannot answer honestly on a secured handle, so it
                // refuses rather than lies. Read the socket instead: a
                // secured TCPRECV blocks until there is an answer.
                if (tls[ph - 1] != null)
                    throw Die(line, "TCPPOLL: not meaningful on a secured connection");
                bool ready;
                try { ready = sk.Poll(0, SelectMode.SelectRead); }
                catch (SocketException) { ready = true; }
                PushBool(ready);
                return true;
            }
            case "TCPPEER":                     // ( h -- s ), remote "ip:port" or ""
            {
                RequireNet(line, w);
                Socket sk = SockHandle(PopNum(line, w), line, w);
                string who;
                try { who = sk.RemoteEndPoint?.ToString() ?? ""; }
                catch (SocketException) { who = ""; }
                PushStr(who);
                return true;
            }
            case "TCPCLOSE":                    // ( h -- )
            {
                RequireNet(line, w);
                int k = (int)PopNum(line, w);
                Socket sk = SockHandle(k, line, w);
                // The stream first: disposing it sends the TLS close-notify
                // the peer is entitled to before the socket goes away.
                if (tls[k - 1] is SslStream sec)
                {
                    try { sec.Dispose(); } catch (Exception e) when (e is not ShoddyError) { }
                    tls[k - 1] = null;
                }
                tlsEof[k - 1] = false;
                try { sk.Shutdown(SocketShutdown.Both); } catch (SocketException) { }
                sk.Dispose();
                socks[k - 1] = null;
                return true;
            }
            case "INPUT":                       // ( prompt -- s )
            {
                // The console and a scribbler window are separate input
                // channels routed by OS focus; reading the LIVE console
                // while a window is up silently hangs, so it is refused.
                // Piped or test-supplied input has no focus to lose — a
                // host feeding the reader itself may keep a canvas open
                // beside a prompt, and both work.
                if (ReferenceEquals(In, Console.In) && !Console.IsInputRedirected
                    && Volatile.Read(ref ScribblerRegistry.OpenCount) > 0)
                    throw Die(line, "Input: cannot read the console while a scribbler window is open" +
                                    ". Read keystrokes with ScribblerWait or ScribblerPoll.");
                O.Write(PopStr(line, w));
                O.Flush();
                PushStr(In.ReadLine() ?? "");
                return true;
            }
            case "INPUTLINE":                   // ( prompt -- [atEof, text] )
            {
                // Like INPUT, but says whether the read hit end of stream.
                // INPUT collapses EOF and a blank line into "", so a program
                // reading a redirected script can either reprompt on a blank
                // line or terminate at EOF, never both. A flat Array carrier,
                // not a record: a builtin cannot reach a TypeDef, so lifting
                // this into a sum type is the Shoddy wrapper's job.
                if (ReferenceEquals(In, Console.In) && !Console.IsInputRedirected
                    && Volatile.Read(ref ScribblerRegistry.OpenCount) > 0)
                    throw Die(line, "InputLine: cannot read the console while a scribbler window is open" +
                                    ". Read keystrokes with ScribblerWait or ScribblerPoll.");
                O.Write(PopStr(line, w));
                O.Flush();
                string? got = In.ReadLine();
                Push(Value.OfArr(new[]
                {
                    Value.OfBool(got == null),
                    Value.OfStr(got ?? ""),
                }));
                return true;
            }
            case "INKEY":                       // ( -- s ) one pending keystroke, "" if none
            {
                // Non-blocking and unechoed, unlike INPUT: returns at once
                // with "" when nothing is pending, so a game loop can poll
                // it between frames. Arrow keys and PF1-4 arrive as their
                // VT100 application-mode sequences (ESC OA .. ESC OS), the
                // exact strings machines/vt100.shoddy's EvalKey classifies.
                if (ReferenceEquals(In, Console.In) && !Console.IsInputRedirected
                    && Volatile.Read(ref ScribblerRegistry.OpenCount) > 0)
                    throw Die(line, "InKey: cannot read the console while a scribbler window is open" +
                                    ". Read keystrokes with ScribblerWait or ScribblerPoll.");
                if (!ReferenceEquals(In, Console.In) || Console.IsInputRedirected)
                {
                    // Redirected or test-supplied input: consume one pending
                    // character; "" at end of input. Keeps INKEY testable
                    // headless (feed a StringReader) and sane under pipes.
                    // One assembly rule so every path answers the same
                    // strings: an ESC with a pending 'O' or '[' straight
                    // behind it is an arrow/PF sequence a piped host fed
                    // whole, and comes back whole — three characters, the
                    // form EvalKey decodes. A lone ESC (or ESC before any
                    // other character) stays a single keystroke.
                    if (In.Peek() < 0) { PushStr(""); return true; }
                    char k0 = (char)In.Read();
                    if (k0 == '\x1b' && (In.Peek() == 'O' || In.Peek() == '['))
                    {
                        char k1 = (char)In.Read();
                        PushStr(In.Peek() < 0
                            ? new string(new[] { k0, k1 })
                            : new string(new[] { k0, k1, (char)In.Read() }));
                    }
                    else PushStr(k0.ToString());
                    return true;
                }
                if (!Console.KeyAvailable) { PushStr(""); return true; }
                ConsoleKeyInfo k = Console.ReadKey(intercept: true);
                PushStr(k.Key switch
                {
                    ConsoleKey.UpArrow => "\x1bOA",
                    ConsoleKey.DownArrow => "\x1bOB",
                    ConsoleKey.RightArrow => "\x1bOC",
                    ConsoleKey.LeftArrow => "\x1bOD",
                    ConsoleKey.F1 => "\x1bOP",
                    ConsoleKey.F2 => "\x1bOQ",
                    ConsoleKey.F3 => "\x1bOR",
                    ConsoleKey.F4 => "\x1bOS",
                    _ => k.KeyChar == '\0' ? "" : k.KeyChar.ToString(),
                });
                return true;
            }
            case "ARGS":                        // ( -- [args] ) program arguments
            {
                var vals = new List<Value>(progArgs.Length);
                foreach (string a in progArgs) vals.Add(Value.OfStr(a));
                Push(NewValueList(vals, line));
                return true;
            }

            /* ---- combinators ---- */
            case "CALL":
                CallQuot(PopFunc(line, w));
                return true;
            case "IFTE":
            {
                Value fe = PopFunc(line, w), te = PopFunc(line, w);
                bool c = PopBool(line, w);
                CallQuot(c ? te : fe);
                return true;
            }
            case "MAP":                         // result has the input's kind
            {
                Value f = PopFunc(line, w);
                Value l = PopSeq(line, w);
                var res = new List<Value>(SeqLen(l));
                foreach (Value item in SeqValues(l, line, w))
                {
                    Push(item);
                    int d0 = Stk.Count - 1;
                    CallQuot(f);
                    if (Stk.Count != d0 + 1)
                        throw Die(line, "MAP quotation must leave exactly one value");
                    res.Add(Pop(line));
                }
                if (l.T == VType.Arr) Push(Value.OfArr(res.ToArray())); else Push(NewValueList(res, line));
                return true;
            }
            case "FILTER":
            {
                Value f = PopFunc(line, w);
                Value l = PopSeq(line, w);
                var res = new List<Value>();
                foreach (Value item in SeqValues(l, line, w))
                {
                    Push(item);
                    int d0 = Stk.Count - 1;
                    CallQuot(f);
                    if (Stk.Count != d0 + 1)
                        throw Die(line, "FILTER quotation must leave exactly one value");
                    if (PopBool(line, w)) res.Add(item);
                }
                if (l.T == VType.Arr) Push(Value.OfArr(res.ToArray()));
                else Push(NewValueList(res, line));
                return true;
            }
            case "FOLD":                        // ( seq acc f -- result )
            {
                Value f = PopFunc(line, w);
                Value acc = Pop(line);
                Value l = PopSeq(line, w);
                Push(acc);
                foreach (Value item in SeqValues(l, line, w))
                {
                    Push(item);
                    CallQuot(f);
                }
                return true;
            }
            case "EACH":
            {
                Value f = PopFunc(line, w);
                Value l = PopSeq(line, w);
                foreach (Value item in SeqValues(l, line, w))
                {
                    Push(item);
                    CallQuot(f);
                }
                return true;
            }
            case "TIMES":
            {
                Value f = PopFunc(line, w);
                int n = (int)PopNum(line, w);
                for (int k = 0; k < n; k++)
                    CallQuot(f);
                return true;
            }
            case "RANGE":                       // ( a b -- [a..b] )
            {
                double b = PopNum(line, w), a = PopNum(line, w);
                var res = new List<Value>();
                for (double x = a; x <= b; x += 1)
                    res.Add(Value.OfNum(x));
                Push(NewValueList(res, line));
                return true;
            }
            case "LENGTH": PushNum(SeqLen(PopSeq(line, w))); return true;
            case "REVERSE":
            {
                Value l = PopSeq(line, w);
                int n = SeqLen(l);
                if (l.T == VType.Arr)
                {
                    var res = new Value[n];
                    for (int k = 0; k < n; k++) res[k] = l.Elems![n - 1 - k];
                    Push(Value.OfArr(res));
                }
                else Push(Value.OfList(l.List!.Reverse()));   // one walk, prepending
                return true;
            }
            case "SORT":                        // ascending; result has the input's kind
            {
                Value l = PopSeq(line, w);
                var vals = new Value[SeqLen(l)];
                bool nums = true, strs = true;
                int k = 0;
                foreach (Value v in SeqValues(l, line, w))
                {
                    vals[k++] = v;
                    nums &= v.T == VType.Num;
                    strs &= v.T == VType.Str;
                }
                if (!nums && !strs)
                    throw Die(line, "SORT expects all NUMBERs or all STRINGs");
                if (nums) Array.Sort(vals, (a, b) => a.Num.CompareTo(b.Num));
                else Array.Sort(vals, (a, b) => string.CompareOrdinal(a.Str, b.Str));
                if (l.T == VType.Arr) Push(Value.OfArr(vals));
                else Push(NewValueList(vals, line));
                return true;
            }
            case "CONCAT":
            {
                Value b = PopSeq(line, w), a = PopSeq(line, w);
                if (a.T != b.T)
                    throw Die(line, "CONCAT expects two LISTs or two ARRAYs");
                if (a.T == VType.Arr)
                {
                    var res = new Value[a.Elems!.Length + b.Elems!.Length];
                    a.Elems.CopyTo(res, 0);
                    b.Elems.CopyTo(res, a.Elems.Length);
                    Push(Value.OfArr(res));
                }
                else Push(Value.OfList(Cell.Concat(a.List!, b.List!)));   // b's cells shared, a's rebuilt in front
                return true;
            }

            /* ---- list / array primitives ---- */
            case "ISEMPTY": PushBool(SeqLen(PopSeq(line, w)) == 0); return true;
            case "FIRST":
            {
                Value l = PopSeq(line, w);
                if (SeqLen(l) == 0) throw Die(line, "FIRST of empty sequence");
                Push(l.T == VType.Arr ? l.Elems![0] : ItemValue(l.List!.Head!, line, w));
                return true;
            }
            case "NTH":                         // ( seq k -- v ), 1-based
            {
                int k = (int)PopNum(line, w);
                Value l = PopSeq(line, w);
                if (k < 1 || k > SeqLen(l))
                    throw Die(line, $"NTH: index {k} out of range 1..{SeqLen(l)}");
                Push(SeqItem(l, k - 1, line, w));
                return true;
            }
            case "SETNTH":                      // ( seq k v -- seq' ), functional
            {
                Value nv = Pop(line);
                int k = (int)PopNum(line, w);
                Value l = PopSeq(line, w);
                int n = SeqLen(l);
                if (k < 1 || k > n)
                    throw Die(line, $"SETNTH: index {k} out of range 1..{n}");
                if (l.T == VType.Arr)
                {
                    var res = (Value[])l.Elems!.Clone();
                    res[k - 1] = nv;
                    Push(Value.OfArr(res));
                }
                else Push(Value.OfList(l.List!.SetAt(k - 1, QItem.OfValue(nv))));   // first k cells rebuilt, the rest shared
                return true;
            }
            case "DIM":                         // ( n init -- arr )
            {
                Value init = Pop(line);
                int n = (int)PopNum(line, w);
                if (n < 0) throw Die(line, "DIM: negative size");
                var res = new Value[n];
                Array.Fill(res, init);
                Push(Value.OfArr(res));
                return true;
            }
            case "TOARRAY":
            {
                Value l = PopSeq(line, w);
                if (l.T == VType.Arr) { Push(l); return true; }
                var res = new Value[SeqLen(l)];
                int k = 0;
                foreach (Value v in SeqValues(l, line, w)) res[k++] = v;
                Push(Value.OfArr(res));
                return true;
            }
            case "TOLIST":
            {
                Value l = PopSeq(line, w);
                if (l.T == VType.Quot) { Push(l); return true; }
                Push(NewValueList(l.Elems!, line));
                return true;
            }
            case "REST":
            {
                Value l = PopListVal(line, w);
                if (SeqLen(l) == 0) throw Die(line, "REST of empty list");
                Push(Value.OfList(l.List!.Tail!));             // the tail cell itself: nothing copied
                return true;
            }
            case "PREPEND":                     // ( v [l] -- [v ...l] )
            {
                Value l = PopListVal(line, w);
                Value v = Pop(line);
                Push(Value.OfList(new Cell(QItem.OfValue(v), l.List!)));   // one cell, the rest shared
                return true;
            }

            /* ---- list words that were library Defs ----
               Each was a recursion in seq.shoddy or random.shoddy that
               built its answer with Prepend on the way out, a frame per
               element; as builtins they are one pass each. */
            case "TAKEN":                       // ( xs n -- ys ), the first n; all of xs when n reaches its length
            {
                int n = CountOf(PopNum(line, w));
                Value l = PopListVal(line, w);
                Push(Value.OfList(l.List!.Take(n)));
                return true;
            }
            case "DROPN":                       // ( xs n -- ys ), xs after its first n; empty past the end
            {
                int n = CountOf(PopNum(line, w));
                Value l = PopListVal(line, w);
                Push(Value.OfList(l.List!.Drop(n)));
                return true;
            }
            case "DROPAT":                      // ( xs k -- ys ), xs without its k-th item, 1-based
            {
                int k = (int)PopNum(line, w);
                Value l = PopListVal(line, w);
                int n = l.List!.Length;
                if (k < 1 || k > n) throw Die(line, $"DROPAT: index {k} out of range 1..{n}");
                Push(Value.OfList(l.List.RemoveAt(k - 1)));
                return true;
            }
            case "ZIPWITH":                     // ( xs ys f -- zs ), f over the pairs, to the shorter length
            {
                Value f = PopFunc(line, w);
                Value ys = PopSeq(line, w), xs = PopSeq(line, w);
                int n = Math.Min(SeqLen(xs), SeqLen(ys));
                var res = new List<Value>(n);
                using IEnumerator<Value> ex = SeqValues(xs, line, w).GetEnumerator();
                using IEnumerator<Value> ey = SeqValues(ys, line, w).GetEnumerator();
                for (int k = 0; k < n; k++)
                {
                    ex.MoveNext();
                    ey.MoveNext();
                    Push(ex.Current);
                    Push(ey.Current);
                    int d0 = Stk.Count - 2;
                    CallQuot(f);
                    if (Stk.Count != d0 + 1)
                        throw Die(line, "ZIPWITH quotation must leave exactly one value");
                    res.Add(Pop(line));
                }
                Push(NewValueList(res, line));
                return true;
            }
            case "SHUFFLE":                     // ( xs -- ys ), a uniformly random permutation
            {
                Value l = PopListVal(line, w);
                Push(NewValueList(Draw(l, l.List!.Length, line, w), line));
                return true;
            }
            case "SAMPLE":                      // ( xs n -- ys ), n distinct draws without replacement
            {
                int n = CountOf(PopNum(line, w));
                Value l = PopListVal(line, w);
                Push(NewValueList(Draw(l, n, line, w), line));
                return true;
            }

            /* ---- timing (no window required) ----
               TICKS is for measuring (frame pacing, deltas) and is the only
               clock animation may use; CLOCK is for stamping (logs, file
               names) and jumps whenever the OS adjusts system time. */
            case "TICKS":                       // ( -- n ) monotonic ms, fractional
                PushNum(Ticker.Now);
                return true;
            case "SLEEP":                       // ( ms -- ) yield the calling thread
            {
                double ms = PopNum(line, w);
                if (ms > 0) Thread.Sleep((int)Math.Min(ms, int.MaxValue));
                return true;
            }
            case "CLOCK":                       // ( -- arr ) wall clock, 7 fields
            {
                DateTime t = DateTime.Now;
                Push(Value.OfArr(new[]
                {
                    Value.OfNum(t.Year), Value.OfNum(t.Month), Value.OfNum(t.Day),
                    Value.OfNum(t.Hour), Value.OfNum(t.Minute), Value.OfNum(t.Second),
                    Value.OfNum(t.Millisecond),
                }));
                return true;
            }

            /* ---- scribblers ----
               Every word leaves exactly one value (surface calls have no
               arity check, and a word leaving two strands one per call
               site); mutators return the scribbler so Let sc = ... reads
               functionally even though the handle mutates in place. */
            case "SCRIBBLEROPEN":               // ( width height -- scribbler )
            {
                int hgt = (int)PopNum(line, w), wid = (int)PopNum(line, w);
                Func<int, int, ScribblerHandle>? create = ScribblerRegistry.CreateScribbler;
                if (create == null)
                    throw Die(line, "ScribblerOpen: this host has no window. Run scribbler programs with `mill run`");
                if (wid < 1 || hgt < 1)
                    throw Die(line, $"ScribblerOpen: size must be at least 1x1, got {wid}x{hgt}");
                ScribblerHandle h = create(wid, hgt);    // blocks until the window exists
                h.Width = wid; h.Height = hgt;
                if (h.Pixels.Length != wid * hgt * 4) h.Pixels = new byte[wid * hgt * 4];
                Interlocked.Increment(ref ScribblerRegistry.OpenCount);
                Push(Value.OfScribbler(h));
                return true;
            }
            case "TRYSCRIBBLEROPEN":            // ( width height -- Result )
            {
                // SCRIBBLEROPEN with its two deaths reported rather than
                // fatal — no window backend, and a size below 1x1 — and
                // answering a SLOT NUMBER instead of the scribbler itself.
                //
                // The slot is the whole point. A SCRIBBLER is its own Value
                // kind, so a reckoner seed cannot keep one in the named
                // resource table the way it keeps a file handle; it can keep
                // an integer. SCRIBBLEROF turns the integer back into the
                // window and SCRIBBLERSHUT lets it go, so the seed holds a
                // number and the ordinary drawing words do the work.
                //
                // Window creation itself is left to throw: it is marshalled
                // to the main thread and rethrown here, and a failure at
                // that point is a broken display rather than a mistyped
                // argument. The two things a CALLER can get wrong are the
                // ones reported.
                int shgt = (int)PopNum(line, w), swid = (int)PopNum(line, w);
                Func<int, int, ScribblerHandle>? make = ScribblerRegistry.CreateScribbler;
                if (make == null)
                {
                    PushErrAt("CANNOT OPEN A WINDOW. THIS HOST HAS NO WINDOW, SO RUN THE PROGRAM WITH `mill run`");
                    return true;
                }
                if (swid < 1 || shgt < 1)
                {
                    PushErrAt($"CANNOT OPEN A WINDOW ({swid}x{shgt} IS SMALLER THAN 1x1)");
                    return true;
                }
                int sslot = Array.IndexOf(scribs, null);
                if (sslot < 0)
                {
                    PushErrAt("CANNOT OPEN A WINDOW (TOO MANY OPEN SCRIBBLERS)");
                    return true;
                }
                ScribblerHandle sh = make(swid, shgt);   // blocks until it exists
                sh.Width = swid; sh.Height = shgt;
                if (sh.Pixels.Length != swid * shgt * 4) sh.Pixels = new byte[swid * shgt * 4];
                Interlocked.Increment(ref ScribblerRegistry.OpenCount);
                scribs[sslot] = Value.OfScribbler(sh);
                Push(Value.OfRec(Prelude.Ok, new[] { Value.OfNum(sslot + 1) }));
                return true;
            }
            case "SCRIBBLEROF":                 // ( n -- scribbler )
            {
                // The window a slot names. Dies on a slot that is not open,
                // and that is right: a seed only ever asks for a slot its
                // own binding is holding, so reaching here with a bad one is
                // a fault in the seed rather than a mistake at a prompt.
                Push(scribs[ScribSlot(PopNum(line, w), line, w)]!);
                return true;
            }
            case "SCRIBBLERSHUT":               // ( n -- ok )
            {
                // Close the window a slot names and free the slot. Answers a
                // Boolean because it is what a resource closer answers, and
                // False for a slot that was already let go — closing twice
                // is the ordinary shape of a double CLOSE and must not end
                // the session.
                int k = (int)PopNum(line, w);
                if (k < 1 || k > scribs.Length || scribs[k - 1] == null)
                {
                    PushBool(false);
                    return true;
                }
                ScribblerHandle done = scribs[k - 1]!.Scribbler!;
                scribs[k - 1] = null;
                if (done.MarkClosed()) ScribblerRegistry.NoteClosed();
                PushBool(true);
                return true;
            }
            case "SCRIBBLERPIXEL":              // ( scribbler x y r g b -- scribbler )
            {
                byte b = Chan(PopNum(line, w)), g = Chan(PopNum(line, w)), r = Chan(PopNum(line, w));
                int y = (int)PopNum(line, w), x = (int)PopNum(line, w);
                Value v = PopScrib(line, w);
                v.Scribbler!.SetPixelClamped(x, y, r, g, b);
                Push(v);
                return true;
            }
            case "SCRIBBLERFILL":               // ( scribbler r g b -- scribbler )
            {
                byte b = Chan(PopNum(line, w)), g = Chan(PopNum(line, w)), r = Chan(PopNum(line, w));
                Value v = PopScrib(line, w);
                byte[] px = v.Scribbler!.Pixels;
                for (int i = 0; i < px.Length; i += 4)
                {
                    px[i] = r; px[i + 1] = g; px[i + 2] = b; px[i + 3] = 255;
                }
                Push(v);
                return true;
            }
            case "SCRIBBLERTEXT":               // ( scribbler x y scale r g b text -- scribbler )
            {
                string text = PopStr(line, w);
                byte b = Chan(PopNum(line, w)), g = Chan(PopNum(line, w)), r = Chan(PopNum(line, w));
                int scale = (int)PopNum(line, w);
                int y = (int)PopNum(line, w), x = (int)PopNum(line, w);
                Value v = PopScrib(line, w);
                Font8x8.DrawText(v.Scribbler!, text, x, y, scale, r, g, b);
                Push(v);
                return true;
            }
            case "SCRIBBLERGETPIXEL":           // ( scribbler x y -- arr ) r,g,b; OOB reads 0,0,0
            {
                int y = (int)PopNum(line, w), x = (int)PopNum(line, w);
                ScribblerHandle h = PopScrib(line, w).Scribbler!;
                double r = 0, g = 0, b = 0;
                if (x >= 0 && y >= 0 && x < h.Width && y < h.Height)
                {
                    int i = (y * h.Width + x) * 4;
                    r = h.Pixels[i]; g = h.Pixels[i + 1]; b = h.Pixels[i + 2];
                }
                Push(Value.OfArr(new[] { Value.OfNum(r), Value.OfNum(g), Value.OfNum(b) }));
                return true;
            }
            case "SCRIBBLERWIDTH":              // ( scribbler -- n )
                PushNum(PopScrib(line, w).Scribbler!.Width);
                return true;
            case "SCRIBBLERHEIGHT":             // ( scribbler -- n )
                PushNum(PopScrib(line, w).Scribbler!.Height);
                return true;
            case "SCRIBBLERBLIT":               // ( scribbler -- scribbler )
            {
                Value v = PopScrib(line, w);
                ScribblerHandle h = v.Scribbler!;
                h.OnBlit?.Invoke(h.Pixels, h.Width, h.Height);   // headless: no-op
                Push(v);
                return true;
            }
            case "SCRIBBLERCLOSE":              // ( scribbler -- scribbler ) idempotent
            {
                Value v = PopScrib(line, w);
                ScribblerHandle h = v.Scribbler!;
                if (h.MarkClosed())             // exactly once, against window teardown too
                {
                    ScribblerRegistry.NoteClosed();
                    h.OnClose?.Invoke();        // mill: destroy the window (bookkeeping done here)
                    h.Signal.Release();         // teardown release — wake any waiter
                }
                Push(v);
                return true;
            }
            case "SCRIBBLERTITLE":              // ( scribbler title -- scribbler )
            {
                string title = PopStr(line, w);
                Value v = PopScrib(line, w);
                v.Scribbler!.Title = title;
                v.Scribbler.OnSetTitle?.Invoke(title);
                Push(v);
                return true;
            }
            case "SCRIBBLERSAVE":               // ( scribbler path -- scribbler )
            {
                // The picture as it stands, straight from the pixel buffer —
                // no window is consulted, so this works headless and under
                // --no-window, which is the point of it. Nothing blits first:
                // saving and showing are separate requests, and a program
                // that wants both says both.
                // The path goes through PopPath like every other: this is
                // the word the whole boundary used to leak through, since
                // it hands its path straight to Png.Write and a host's
                // root disciplined nothing.
                string path = PopPath(line, w);
                Value v = PopScrib(line, w);
                ScribblerHandle h = v.Scribbler!;
                try
                {
                    Png.Write(path, h.Pixels, h.Width, h.Height);
                }
                catch (Exception e) when (e is not ShoddyError)
                {
                    throw Die(line, $"ScribblerSave: cannot write '{path}'");
                }
                Push(v);
                return true;
            }
            case "SCRIBBLERPLACE":              // ( scribbler x y -- scribbler )
            {
                // Desktop pixels of the window's top-left corner. Recorded on
                // the handle as well as posted, so a headless handle answers
                // for where it was asked to go — and a window that has not
                // been created yet is not a special case for the caller.
                // A window manager is free to ignore it; nothing here checks.
                int py = (int)PopNum(line, w), px = (int)PopNum(line, w);
                Value v = PopScrib(line, w);
                v.Scribbler!.PlaceX = px;
                v.Scribbler.PlaceY = py;
                v.Scribbler.OnPlace?.Invoke(px, py);
                Push(v);
                return true;
            }
            case "SCRIBBLERPOLL":               // ( scribbler -- arr ) kind 0 = queue empty
            {
                ScribblerHandle h = PopScrib(line, w).Scribbler!;
                Push(EventArray(h.TryTake(out ScribblerEvent ev) ? ev : null));
                return true;
            }
            case "SCRIBBLERWAIT":               // ( scribbler -- arr ) zero CPU while waiting
            {
                ScribblerHandle h = PopScrib(line, w).Scribbler!;
                while (true)
                {
                    if (h.TryTake(out ScribblerEvent ev)) { Push(EventArray(ev)); return true; }
                    if (h.Closed)               // teardown wake with an empty queue
                    {
                        Push(EventArray(new ScribblerEvent
                        {
                            Type = ScribblerEvent.Kind.Quit, At = Ticker.Now,
                        }));
                        return true;
                    }
                    if (h.OnBlit == null)       // headless: nothing will ever wake it
                        throw Die(line, "ScribblerWait: this scribbler has no window, so nothing could end the wait");
                    h.Signal.Wait();
                }
            }
            case "SCRIBBLERSETINTERVAL":        // ( scribbler ms -- scribbler ) 0 = off
            {
                int ms = (int)PopNum(line, w);
                Value v = PopScrib(line, w);
                v.Scribbler!.OnSetInterval?.Invoke(Math.Max(ms, 0));   // headless: no-op
                Push(v);
                return true;
            }

            /* ---- the buzzer (no window required) ----
               All seven words are zero-result and fire-and-forget: the
               runtime validates — bad arguments are program bugs and
               raise even in silence — then calls through BuzzerRegistry,
               where null means headless and the word does nothing.
               Nothing ever blocks or waits on sound. */
            case "SOUND":                       // ( freq ms -- ) anonymous pool
            {
                double ms = PopNum(line, w), freq = PopNum(line, w);
                if (freq <= 0)
                    throw Die(line, $"Sound: frequency must be positive, got {Format.Num(freq)}");
                if (ms < 0)
                    throw Die(line, $"Sound: duration must be at least 0 ms, got {Format.Num(ms)}");
                if (ms > 0) BuzzerRegistry.Sound?.Invoke(freq, ms);    // 0 ms: legal no-op
                return true;
            }
            case "NOTEON":                      // ( ch freq -- ) hold until NOTEOFF
            {
                double freq = PopNum(line, w);
                int ch = PopBuzzerChannel(line, w, "NoteOn");
                if (freq <= 0)
                    throw Die(line, $"NoteOn: frequency must be positive, got {Format.Num(freq)}");
                buzzQueueEnd[ch] = 0;           // a held note flushes the channel's queue
                BuzzerRegistry.NoteOn?.Invoke(ch, freq);
                return true;
            }
            case "NOTEOFF":                     // ( ch -- ) nothing held: no-op
            {
                // Pop before the ?.Invoke — a null-conditional never
                // evaluates its arguments, and validation must run in
                // silence too.
                int ch = PopBuzzerChannel(line, w, "NoteOff");
                BuzzerRegistry.NoteOff?.Invoke(ch);
                return true;
            }
            case "SOUNDQUEUE":                  // ( ch freq ms -- ) back-to-back; freq 0 = rest
            {
                double ms = PopNum(line, w), freq = PopNum(line, w);
                int ch = PopBuzzerChannel(line, w, "SoundQueue");
                if (freq < 0)
                    throw Die(line, $"SoundQueue: frequency must be positive (or 0 for a rest), got {Format.Num(freq)}");
                if (ms < 0)
                    throw Die(line, $"SoundQueue: duration must be at least 0 ms, got {Format.Num(ms)}");
                // The cap is queued-ahead TIME, tracked here so it raises
                // headless too: the seam has no drain feedback, so pending
                // notes cannot be counted — but the drain instant is exact,
                // because playback is back-to-back from the moment of
                // queueing. Blocking would violate "sound never blocks";
                // dropping notes would corrupt the music; loud is right.
                double now = Ticker.Now;
                double end = Math.Max(buzzQueueEnd[ch], now) + ms;
                if (end - now > BuzzerQueueCapMs)
                    throw Die(line, $"SoundQueue: more than {BuzzerQueueCapMs / 60_000} minutes queued ahead on channel {ch}. Queue a long score a part at a time from Tick events");
                buzzQueueEnd[ch] = end;
                BuzzerRegistry.Queue?.Invoke(ch, freq, ms);
                return true;
            }
            case "SOUNDQUEUED":                 // ( ch -- ms )
            {
                // How far ahead this channel is already queued, in
                // milliseconds, and 0 once it has drained. The cap above is
                // the only sound fault that CANNOT be pre-flighted from
                // Shoddy without it: a caller can measure the score it is
                // about to queue, and had no way at all to measure what was
                // already in front of it. The message on that abort tells
                // you to "feed long scores incrementally", which is the one
                // thing this makes possible.
                int qch = PopBuzzerChannel(line, w, "SoundQueued");
                PushNum(Math.Max(0, buzzQueueEnd[qch] - Ticker.Now));
                return true;
            }
            case "SOUNDSTOP":                   // ( ch -- ) release held note, flush queue
            {
                int ch = PopBuzzerChannel(line, w, "SoundStop");
                buzzQueueEnd[ch] = 0;
                BuzzerRegistry.Stop?.Invoke(ch);
                return true;
            }
            case "SOUNDGAIN":                   // ( ch vol -- ) 0..1, sticky per channel
            {
                double vol = PopNum(line, w);
                int ch = PopBuzzerChannel(line, w, "SoundGain");
                if (vol < 0 || vol > 1)
                    throw Die(line, $"SoundGain: volume must be 0..1, got {Format.Num(vol)}");
                BuzzerRegistry.Gain?.Invoke(ch, vol);
                return true;
            }
            case "SOUNDWAVE":                   // ( ch wave -- ) 0 square, 1 triangle, 2 sine; sticky
            {
                double wv = PopNum(line, w);
                int ch = PopBuzzerChannel(line, w, "SoundWave");
                if (wv != 0 && wv != 1 && wv != 2)
                    throw Die(line, $"SoundWave: wave must be 0 (square), 1 (triangle) or 2 (sine), got {Format.Num(wv)}");
                BuzzerRegistry.Wave?.Invoke(ch, (int)wv);
                return true;
            }
        }
        return BytesBuiltin(w, line);
    }

    /// <summary>The Bytes words: a row of bytes, held packed. A change
    /// gives a new value, and positions count from 1.
    ///
    /// THEY HAVE A SWITCH OF THEIR OWN, reached when the one above knows
    /// no such word. That method is entered on every builtin call a
    /// program makes, so its size is paid by every program. With these
    /// seventeen cases of slice 1 inside it the bytes bench ran 100,000
    /// calls of the old BoolBitAnd about twelve percent slower, though it
    /// called none of them. Out here they cost a program that uses no Bytes
    /// nothing, and a Bytes word pays one missed lookup.</summary>
    bool BytesBuiltin(string w, int line)
    {
        switch (w)
        {
            case "BYTESNEW":                    // ( n v -- b ), n bytes of v
            {
                double v = PopNum(line, w), n = PopNum(line, w);
                if (!IsWhole(n)) throw Die(line, $"{w}: length {Format.Num(n)} is not a whole number");
                if (n < 0 || n > Blob.MaxLength)
                    throw Die(line, $"{w}: length {Format.Num(n)} is outside 0 to {Blob.MaxLength}");
                Push(Value.OfBytes(Blob.Filled((int)n, ByteOf(v, line, w))));
                return true;
            }
            case "BYTESOF":                     // ( seq -- b ), the inverse of BYTESARRAY
            {
                Value a = PopSeq(line, w);
                var made = new Blob.Builder(WithinLimit(SeqLen(a), line, w));
                foreach (Value v in SeqValues(a, line, w))
                {
                    if (v.T != VType.Num)
                        throw Die(line, $"{w} expects a NUMBER, got {Value.TypeName(v.T)}");
                    made.Add(ByteOf(v.Num, line, w));
                }
                Push(Value.OfBytes(made.Done()));
                return true;
            }
            case "BYTESARRAY":                  // ( b -- arr )
            {
                Blob b = PopBytes(line, w);
                var res = new Value[b.Length];
                for (int i = 0; i < res.Length; i++) res[i] = ByteNums[b.At(i)];
                Push(Value.OfArr(res)); return true;
            }
            case "BYTESLEN": PushNum(PopBytes(line, w).Length); return true;
            case "BYTEAT":                      // ( b k -- n ), 1-based
            {
                double k = PopNum(line, w);
                Blob b = PopBytes(line, w);
                Push(ByteNums[b.At(IndexIn(k, b, line, w))]); return true;
            }
            case "BYTESSET":                    // ( b k v -- b' ), one block copied
            {
                double v = PopNum(line, w), k = PopNum(line, w);
                Blob b = PopBytes(line, w);
                int at = IndexIn(k, b, line, w);
                Push(Value.OfBytes(b.Set(at, ByteOf(v, line, w)))); return true;
            }
            case "BYTESFILL":                   // ( b start len v -- b' )
            {
                double v = PopNum(line, w), len = PopNum(line, w), start = PopNum(line, w);
                Blob b = PopBytes(line, w);
                byte fill = ByteOf(v, line, w);
                int at = RangeIn(start, len, b, line, w);
                Push(Value.OfBytes(b.Fill(at, (int)len, fill))); return true;
            }
            case "BYTESPUT":                    // ( b start src -- b' ), the length of b is kept
            {
                Blob src = PopBytes(line, w);
                double start = PopNum(line, w);
                Blob b = PopBytes(line, w);
                int at = RangeIn(start, src.Length, b, line, w);
                Push(Value.OfBytes(b.Put(at, src))); return true;
            }
            case "BYTESPART":                   // ( b start len -- b' )
            {
                double len = PopNum(line, w), start = PopNum(line, w);
                Blob b = PopBytes(line, w);
                int at = RangeIn(start, len, b, line, w);
                Push(Value.OfBytes(b.Part(at, (int)len))); return true;
            }
            case "BYTESJOIN":                   // ( a b -- ab )
            {
                Blob b = PopBytes(line, w), a = PopBytes(line, w);
                WithinLimit((long)a.Length + b.Length, line, w);
                Push(Value.OfBytes(Blob.Join(a, b))); return true;
            }
            case "BYTESOFTEXT":                 // ( s -- b ), one byte for each character
            {
                // The string that READFILE and the socket words give carries
                // one byte in each character. A character above 255 is not
                // a byte, and keeping its low eight bits would hide that.
                string s = PopStr(line, w);
                var made = new Blob.Builder(WithinLimit(s.Length, line, w));
                for (int i = 0; i < s.Length; i++)
                {
                    if (s[i] > 255)
                        throw Die(line, $"{w}: character {i + 1} has code {(int)s[i]}, which is above 255");
                    made.Add((byte)s[i]);
                }
                Push(Value.OfBytes(made.Done())); return true;
            }
            case "BYTESTEXT": PushStr(PopBytes(line, w).ToLatin1()); return true;   // ( b -- s )
            case "BYTESLOOKUP":                 // ( b table -- b' ), byte v becomes table(v + 1)
            {
                Blob table = PopBytes(line, w), b = PopBytes(line, w);
                TableIs(table, 256, line, w);
                Push(Value.OfBytes(b.Lookup(table.ToArray()))); return true;
            }
            case "BYTESSPREAD":                 // ( b table n -- b' ), byte v becomes n bytes
            {
                double n = PopNum(line, w);
                Blob table = PopBytes(line, w), b = PopBytes(line, w);
                if (!IsWhole(n)) throw Die(line, $"{w}: count {Format.Num(n)} is not a whole number");
                if (n < 1 || n > 256) throw Die(line, $"{w}: count {Format.Num(n)} is outside 1 to 256");
                TableIs(table, 256 * (long)n, line, w);
                WithinLimit((long)b.Length * (long)n, line, w);
                Push(Value.OfBytes(b.Spread(table.ToArray(), (int)n))); return true;
            }
            case "BYTESPICK":                   // ( b order -- b' ), byte i is b(order(i))
            {
                Value order = PopSeq(line, w);
                Blob b = PopBytes(line, w);
                var made = new Blob.Builder(WithinLimit(SeqLen(order), line, w));
                foreach (Value v in SeqValues(order, line, w))
                {
                    if (v.T != VType.Num)
                        throw Die(line, $"{w} expects a NUMBER, got {Value.TypeName(v.T)}");
                    made.Add(b.At(IndexIn(v.Num, b, line, w)));
                }
                Push(Value.OfBytes(made.Done())); return true;
            }
            case "BYTESTURN":                   // ( b k -- b' ), start at byte k + 1 and wrap round
            {
                double k = PopNum(line, w);
                Blob b = PopBytes(line, w);
                if (!IsWhole(k)) throw Die(line, $"{w}: distance {Format.Num(k)} is not a whole number");
                if (b.Length == 0) { Push(Value.OfBytes(b)); return true; }
                // Taken modulo the length as Wrap does, so -1 brings the
                // last byte to the front. The remainder of two whole
                // numbers is exact, however large k is.
                double r = k % b.Length;
                if (r < 0) r += b.Length;
                Push(Value.OfBytes(b.Turn((int)r))); return true;
            }
            case "BYTESAND":
            case "BYTESOR":
            case "BYTESXOR":                    // ( a b -- c ), byte by byte
            {
                Blob b = PopBytes(line, w), a = PopBytes(line, w);
                if (a.Length != b.Length)
                    throw Die(line, $"{w}: a value of {a.Length} bytes and a value of {b.Length} bytes are not the same length");
                Push(Value.OfBytes(Blob.Combine(a, b,
                    w == "BYTESAND" ? Blob.BitOp.And : w == "BYTESOR" ? Blob.BitOp.Or : Blob.BitOp.Xor)));
                return true;
            }

            /* ---- numbers by kind ---- */
            case "BYTESNUM":                    // ( b k kind -- n )
            {
                NumKind kind = PopKind(line, w);
                double k = PopNum(line, w);
                Blob b = PopBytes(line, w);
                int at = RangeIn(k, kind.Size, b, line, w);
                PushNum(KindRead(b, at, kind, line, w)); return true;
            }
            case "BYTESPUTNUM":                 // ( b k kind x -- b' )
            {
                double x = PopNum(line, w);
                NumKind kind = PopKind(line, w);
                double k = PopNum(line, w);
                Blob b = PopBytes(line, w);
                int at = RangeIn(k, kind.Size, b, line, w);
                KindHolds(x, kind, line, w);
                Span<byte> raw = stackalloc byte[8];
                KindWrite(raw, kind, x);
                Push(Value.OfBytes(b.Put(at, Blob.From(raw[..kind.Size])))); return true;
            }
            case "BYTESNUMS":                   // ( b kind -- arr ), one number after another
            {
                NumKind kind = PopKind(line, w);
                Blob b = PopBytes(line, w);
                if (b.Length % kind.Size != 0)
                    throw Die(line, $"{w}: a value of {b.Length} bytes is not a whole number of {kind.Name}, which are {kind.Size} bytes each");
                var res = new Value[b.Length / kind.Size];
                for (int i = 0; i < res.Length; i++)
                    res[i] = Value.OfNum(KindRead(b, i * kind.Size, kind, line, w));
                Push(Value.OfArr(res)); return true;
            }
            case "BYTESOFNUMS":                 // ( xs kind -- b ), the inverse of BYTESNUMS
            {
                NumKind kind = PopKind(line, w);
                Value xs = PopSeq(line, w);
                var made = new Blob.Builder(WithinLimit((long)SeqLen(xs) * kind.Size, line, w));
                Span<byte> raw = stackalloc byte[8];
                foreach (Value v in SeqValues(xs, line, w))
                {
                    if (v.T != VType.Num)
                        throw Die(line, $"{w} expects a NUMBER, got {Value.TypeName(v.T)}");
                    KindHolds(v.Num, kind, line, w);
                    KindWrite(raw, kind, v.Num);
                    for (int i = 0; i < kind.Size; i++) made.Add(raw[i]);
                }
                Push(Value.OfBytes(made.Done())); return true;
            }

            /* ---- finding and splitting ---- */
            case "BYTESFIND":                   // ( b part from -- k ), 0 when it is not there
            {
                double from = PopNum(line, w);
                Blob part = PopBytes(line, w), b = PopBytes(line, w);
                if (part.Length == 0) throw Die(line, $"{w}: the bytes to look for are empty");
                if (!IsWhole(from)) throw Die(line, $"{w}: start {Format.Num(from)} is not a whole number");
                if (from < 1 || from > (double)b.Length + 1)
                    throw Die(line, $"{w}: start {Format.Num(from)} is outside 1 to {b.Length + 1}");
                PushNum(b.IndexOf(part, (int)from - 1) + 1); return true;
            }
            case "BYTESSTARTS":                 // ( b part -- bool )
            {
                Blob part = PopBytes(line, w), b = PopBytes(line, w);
                if (part.Length == 0) throw Die(line, $"{w}: the bytes to look for are empty");
                PushBool(part.Length <= b.Length && b.MatchesAt(0, part)); return true;
            }
            case "BYTESSPLIT":                  // ( b sep -- parts ), every piece, empties kept
            {
                Blob sep = PopBytes(line, w), b = PopBytes(line, w);
                if (sep.Length == 0) throw Die(line, $"{w}: the bytes to look for are empty");
                var pieces = new List<Value>();
                int at = 0;
                for (int hit; (hit = b.IndexOf(sep, at)) >= 0; at = hit + sep.Length)
                    pieces.Add(Value.OfBytes(b.Part(at, hit - at)));
                pieces.Add(Value.OfBytes(b.Part(at, b.Length - at)));
                Push(NewValueList(pieces, line)); return true;
            }

            /* ---- text forms ---- */
            case "BYTESHEX":                    // ( b -- s ), upper case, no spaces
                PushStr(Convert.ToHexString(PopBytes(line, w).ToArray())); return true;
            case "BYTESFROMHEX":                // ( s -- Result )
                Push(BytesFromHexText(PopStr(line, w), Blob.MaxLength)); return true;
            case "BYTESBASE64":                 // ( b -- s ), the standard alphabet, padded
                PushStr(Convert.ToBase64String(PopBytes(line, w).ToArray())); return true;
            case "BYTESFROMBASE64":             // ( s -- Result )
                Push(BytesFromBase64Text(PopStr(line, w), Blob.MaxLength)); return true;
            case "BYTESDUMP":                   // ( b -- s ), sixteen bytes to a row
            {
                Blob b = PopBytes(line, w);
                if (b.Length > DumpLimit)
                    throw Die(line, $"{w}: a value of {b.Length} bytes is longer than the limit of {DumpLimit}");
                var text = new StringBuilder(b.Length / 16 * 77 + 77);
                for (int at = 0; at < b.Length; at += 16)
                {
                    if (at > 0) text.Append('\n');
                    int n = Math.Min(16, b.Length - at);
                    text.Append((at + 1).ToString(Inv).PadLeft(9)).Append("  ");
                    for (int k = 0; k < n; k++)
                    {
                        if (k > 0) text.Append(' ');
                        text.Append(b.At(at + k).ToString("X2", Inv));
                    }
                    text.Append(' ', 47 - (n * 3 - 1)).Append("  ");
                    for (int k = 0; k < n; k++)
                    {
                        byte v = b.At(at + k);
                        text.Append(v < 32 || v > 126 ? '.' : (char)v);
                    }
                }
                PushStr(text.ToString()); return true;
            }
            case "BYTESOFUTF8":                 // ( s -- b ), any text as UTF-8
            {
                // Shoddy text holds a character above U+FFFF as a pair of
                // codes. Half of a pair alone is no character at all, and
                // .NET would write a replacement for it without a word.
                string s = PopStr(line, w);
                long length = 0;
                for (int i = 0; i < s.Length; i++)
                {
                    char c = s[i];
                    if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { length += 4; i++; continue; }
                    if (char.IsSurrogate(c))
                        throw Die(line, $"{w}: character {i + 1} has code {(int)c}, which is half of a pair");
                    length += c < 0x80 ? 1 : c < 0x800 ? 2 : 3;
                }
                WithinLimit(length, line, w);
                Push(Value.OfBytes(Blob.FromArray(Encoding.UTF8.GetBytes(s)))); return true;
            }
            case "BYTESASUTF8":                 // ( b -- Result ), the text, or Err at the first bad byte
            {
                // .NET's transcoder with replacement off stops at the first
                // bad sequence and says how many bytes came before it. No
                // exception is thrown, and a byte order mark is a character
                // like any other.
                byte[] raw = PopBytes(line, w).ToArray();
                var text = new char[raw.Length];
                System.Buffers.OperationStatus done = System.Text.Unicode.Utf8.ToUtf16(raw, text,
                    out int read, out int written, replaceInvalidSequences: false, isFinalBlock: true);
                Push(done == System.Buffers.OperationStatus.Done
                    ? OkOf(Value.OfStr(new string(text, 0, written)))
                    : ErrOf($"BYTESASUTF8: THE BYTES FROM POSITION {read + 1} ARE NOT GOOD UTF-8", read + 1));
                return true;
            }

            /* ---- checksums ---- */
            case "BYTESSUM": PushNum(PopBytes(line, w).Sum()); return true;           // ( b -- n ), modulo 256
            case "BYTESXORALL": PushNum(PopBytes(line, w).XorAll()); return true;     // ( b -- n )
            case "BYTESCRC":                    // ( b width poly init reflectIn reflectOut xorOut -- n )
            {
                double xorOut = PopNum(line, w);
                bool reflectOut = PopBool(line, w), reflectIn = PopBool(line, w);
                double init = PopNum(line, w), poly = PopNum(line, w), width = PopNum(line, w);
                Blob b = PopBytes(line, w);
                if (width != 8 && width != 16 && width != 32)
                    throw Die(line, $"{w}: width {Format.Num(width)} is not 8, 16 or 32");
                int bits = (int)width;
                ulong p = CrcSetting(poly, "poly", bits, line, w);
                ulong start = CrcSetting(init, "init", bits, line, w);
                ulong last = CrcSetting(xorOut, "xorOut", bits, line, w);
                PushNum(b.Crc(bits, p, start, reflectIn, reflectOut, last)); return true;
            }
            case "READBYTES":                   // ( path -- b ) whole file
            {
                string path = PopPath(line, w);
                Blob? read;
                long size;
                try { read = ReadBlob(path, out size); }
                catch (Exception e) when (e is not ShoddyError) { throw Die(line, $"{w}: cannot open '{path}'"); }
                if (read is null)
                    throw Die(line, $"{w}: '{path}' is {size} bytes, and the limit is {Blob.MaxLength}");
                Push(Value.OfBytes(read));
                return true;
            }
            case "TRYREADBYTES":                // ( path -- Result )
            {
                // READBYTES with the failure reported, in TRYREADFILE's
                // shape and with its phrases: Ok(bytes) or Err(why, 0).
                string? path = PopPathOr(line, w, out string bytesAsked);
                if (path is null)
                {
                    PushErrAt($"CANNOT READ '{bytesAsked}' (OUTSIDE THE FILE ROOT)");
                    return true;
                }
                Blob? read;
                try { read = ReadBlob(path, out _); }
                catch (Exception e) when (e is not ShoddyError)
                {
                    PushErrAt($"CANNOT READ '{bytesAsked}' ({ReadWhy(e, path)})");
                    return true;
                }
                if (read is null) PushErrAt($"CANNOT READ '{bytesAsked}' (TOO LONG)");
                else Push(Value.OfRec(Prelude.Ok, new[] { Value.OfBytes(read) }));
                return true;
            }
            case "WRITEBYTES":
            case "APPENDBYTES":                 // ( path b -- )
            {
                Blob b = PopBytes(line, w);
                string path = PopPath(line, w);
                try
                {
                    using var f = new FileStream(path,
                        w == "WRITEBYTES" ? FileMode.Create : FileMode.Append, FileAccess.Write);
                    b.WriteTo(f);
                }
                catch (Exception e) when (e is not ShoddyError)
                {
                    throw Die(line, $"{w}: cannot open '{path}'");
                }
                return true;
            }
            case "TRYWRITEBYTES":               // ( path b -- ok )
            {
                Blob b = PopBytes(line, w);
                string? path = PopPathOr(line, w, out _);
                if (path is null) { PushBool(false); return true; }
                try
                {
                    using var f = new FileStream(path, FileMode.Create, FileAccess.Write);
                    b.WriteTo(f);
                    PushBool(true);
                }
                catch (Exception e) when (e is not ShoddyError)
                {
                    PushBool(false);
                }
                return true;
            }
        }
        return false;
    }

    // ---- buzzer bookkeeping ---------------------------------------------

    // Per-channel Ticker instant the queue drains, indexed 1..8. The
    // SOUNDQUEUE cap; NOTEON and SOUNDSTOP reset it (both flush the queue).
    const double BuzzerQueueCapMs = 5 * 60_000;
    readonly double[] buzzQueueEnd = new double[9];

    int PopBuzzerChannel(int line, string w, string who)
    {
        double c = PopNum(line, w);
        if (c < 1 || c > 8 || c != Math.Floor(c))
            throw Die(line, $"{who}: channel must be 1..8, got {Format.Num(c)}");
        return (int)c;
    }

    Value PopScrib(int line, string who)
    {
        Value v = Pop(line);
        if (v.T != VType.Scribbler)
            throw Die(line, $"{who} expects a SCRIBBLER, got {Value.TypeName(v.T)}");
        return v;
    }

    static byte Chan(double d) => (byte)Math.Clamp((int)d, 0, 255);

    /// <summary>The 8-element event array SCRIBBLERPOLL and SCRIBBLERWAIT
    /// return: kind, x, y, button, key, keyChar, mods, at. Null means the
    /// queue was empty — kind 0 (None) with every field zeroed. A flat
    /// Array, not a record: a builtin cannot reach a TypeDef, so decoding
    /// into the sum type is machines/scribbler.shoddy's job.</summary>
    static Value EventArray(ScribblerEvent? e) => Value.OfArr(new[]
    {
        Value.OfNum(e == null ? 0 : (int)e.Type),
        Value.OfNum(e?.X ?? 0),
        Value.OfNum(e?.Y ?? 0),
        Value.OfNum(e?.Button ?? 0),
        Value.OfNum(e?.Key ?? 0),
        Value.OfStr(e?.KeyChar ?? ""),
        Value.OfNum(e == null ? 0 : (int)e.Mods),
        Value.OfNum(e?.At ?? 0),
    });

    /// <summary>The full builtin vocabulary — used by the compiler to
    /// resolve words at weave time. Must match the two switches above:
    /// Builtin, and BytesBuiltin, which it falls through to.</summary>
    public static readonly HashSet<string> BuiltinWords = new()
    {
        "DUP", "DROP", "SWAP", "OVER", "ROT", "NIP", "TUCK", "DEPTH",
        "+", "-", "*", "/", "MOD", "WRAP", "NEGATE", "ABS", "SGN", "MIN", "MAX", "SQR",
        "FLOOR", "CEIL", "ROUND", "FIX", "^", "SIN", "COS", "TAN", "ATN", "ATN2",
        "ASIN", "ACOS", "TANH", "EXP", "LOG", "LOG10", "PI", "RND", "SEED",
        "ERF", "GAMMAP", "BETAI",
        "BITAND", "BITOR", "BITXOR", "BITCOUNT",
        "ERROR", "ASSERT", "INSTR",
        "=", "<>", "<", ">", "<=", ">=",
        "AND", "OR", "NOT", "TRUE", "FALSE",
        "&", "LEN", "STR", "VAL", "ISNUMERIC", "VALOR", "LEFT", "RIGHT", "MID", "CHR", "ASC",
        "CODES", "FROMCODES", "CODEAT", "INSTRFROM",
        "UPPER", "LOWER", "JOIN", "SPLIT",
        "BYTESNEW", "BYTESOF", "BYTESARRAY", "BYTESLEN", "BYTEAT",
        "BYTESSET", "BYTESFILL", "BYTESPUT", "BYTESPART", "BYTESJOIN",
        "BYTESOFTEXT", "BYTESTEXT",
        "BYTESLOOKUP", "BYTESSPREAD", "BYTESPICK", "BYTESTURN",
        "BYTESAND", "BYTESOR", "BYTESXOR",
        "BYTESNUM", "BYTESPUTNUM", "BYTESNUMS", "BYTESOFNUMS",
        "BYTESFIND", "BYTESSTARTS", "BYTESSPLIT",
        "BYTESHEX", "BYTESFROMHEX", "BYTESBASE64", "BYTESFROMBASE64", "BYTESDUMP",
        "BYTESOFUTF8", "BYTESASUTF8",
        "BYTESSUM", "BYTESXORALL", "BYTESCRC",
        "READBYTES", "TRYREADBYTES", "WRITEBYTES", "TRYWRITEBYTES", "APPENDBYTES",
        "PRINT", "READFILE", "TRYREADFILE", "TRYREADLINES", "WRITEFILE", "APPENDFILE",
        "TRYWRITEFILE", "FILEEXISTS",
        "DELETEFILE", "TRYDELETEFILE",
        "BOPEN", "TRYBOPEN", "BCLOSE", "SEEK", "BPOS", "BSIZE",
        "PUTNUM", "GETNUM", "PUTBOOL", "GETBOOL", "PUTSTR", "GETSTR",
        "TCPCONNECT", "TRYTCPCONNECT", "TRYTCPREQUEST", "NETALLOWED",
        "TCPLISTEN", "TCPACCEPT", "TCPSEND", "TCPRECV",
        "TCPEOF", "TCPPOLL", "TCPPEER", "TCPCLOSE", "TCPSECURE",
        "INPUT", "INPUTLINE", "INKEY", "ARGS",
        "CALL", "IFTE", "MAP", "FILTER", "FOLD", "EACH", "TIMES", "RANGE",
        "LENGTH", "REVERSE", "CONCAT", "SORT",
        "ISEMPTY", "FIRST", "NTH", "SETNTH", "DIM", "TOARRAY", "TOLIST",
        "REST", "PREPEND", "TAKEN", "DROPN", "DROPAT", "ZIPWITH", "SHUFFLE", "SAMPLE",
        "TICKS", "SLEEP", "CLOCK",
        "SCRIBBLEROPEN", "TRYSCRIBBLEROPEN", "SCRIBBLEROF", "SCRIBBLERSHUT",
        "SCRIBBLERPIXEL", "SCRIBBLERFILL", "SCRIBBLERTEXT",
        "SCRIBBLERGETPIXEL", "SCRIBBLERWIDTH", "SCRIBBLERHEIGHT",
        "SCRIBBLERBLIT", "SCRIBBLERCLOSE", "SCRIBBLERTITLE", "SCRIBBLERPOLL",
        "SCRIBBLERWAIT", "SCRIBBLERSETINTERVAL", "SCRIBBLERSAVE", "SCRIBBLERPLACE",
        "SOUND", "NOTEON", "NOTEOFF", "SOUNDQUEUE", "SOUNDQUEUED",
        "SOUNDSTOP", "SOUNDGAIN", "SOUNDWAVE",
    };

    // ---- special functions ----------------------------------------------
    // erf, the regularized lower incomplete gamma P(a,x), and the
    // regularized incomplete beta I_x(a,b) are not in the BCL. These are
    // the classic implementations — Lanczos log-gamma, power series and
    // modified-Lentz continued fractions — accurate to ~1e-14 relative
    // over the ranges the stats machine uses.

    /// <summary>ln Γ(x) for x &gt; 0 (Lanczos, g=5, n=6).</summary>
    static double GammLn(double x)
    {
        double y = x, tmp = x + 5.5;
        tmp -= (x + 0.5) * Math.Log(tmp);
        double ser = 1.000000000190015;
        ser += 76.18009172947146 / ++y;
        ser += -86.50532032941677 / ++y;
        ser += 24.01409824083091 / ++y;
        ser += -1.231739572450155 / ++y;
        ser += 0.1208650973866179e-2 / ++y;
        ser += -0.5395239384953e-5 / ++y;
        return -tmp + Math.Log(2.5066282746310005 * ser / x);
    }

    /// <summary>Regularized lower incomplete gamma P(a, x), a &gt; 0, x ≥ 0.
    /// Series for x &lt; a+1, continued fraction for the complement above.</summary>
    static double GammaP(double a, double x)
    {
        if (x == 0) return 0;
        if (x < a + 1)                          // series converges fast here
        {
            double ap = a, sum = 1 / a, del = sum;
            for (int k = 0; k < 500; k++)
            {
                ap += 1;
                del *= x / ap;
                sum += del;
                if (Math.Abs(del) < Math.Abs(sum) * 1e-16) break;
            }
            return sum * Math.Exp(-x + a * Math.Log(x) - GammLn(a));
        }
        else                                    // Lentz continued fraction for Q(a,x)
        {
            double b = x + 1 - a, c = 1 / 1e-300, d = 1 / b, h = d;
            for (int k = 1; k <= 500; k++)
            {
                double an = -k * (k - a);
                b += 2;
                d = an * d + b; if (Math.Abs(d) < 1e-300) d = 1e-300;
                c = b + an / c; if (Math.Abs(c) < 1e-300) c = 1e-300;
                d = 1 / d;
                double del = d * c;
                h *= del;
                if (Math.Abs(del - 1) < 1e-16) break;
            }
            return 1 - Math.Exp(-x + a * Math.Log(x) - GammLn(a)) * h;
        }
    }

    /// <summary>Continued fraction for the incomplete beta (modified Lentz);
    /// only valid on the fast-converging side, which BetaI arranges.</summary>
    static double BetaCf(double a, double b, double x)
    {
        double qab = a + b, qap = a + 1, qam = a - 1;
        double c = 1, d = 1 - qab * x / qap;
        if (Math.Abs(d) < 1e-300) d = 1e-300;
        d = 1 / d;
        double h = d;
        for (int m = 1; m <= 500; m++)
        {
            int m2 = 2 * m;
            double aa = m * (b - m) * x / ((qam + m2) * (a + m2));
            d = 1 + aa * d; if (Math.Abs(d) < 1e-300) d = 1e-300;
            c = 1 + aa / c; if (Math.Abs(c) < 1e-300) c = 1e-300;
            d = 1 / d;
            h *= d * c;
            aa = -(a + m) * (qab + m) * x / ((a + m2) * (qap + m2));
            d = 1 + aa * d; if (Math.Abs(d) < 1e-300) d = 1e-300;
            c = 1 + aa / c; if (Math.Abs(c) < 1e-300) c = 1e-300;
            d = 1 / d;
            double del = d * c;
            h *= del;
            if (Math.Abs(del - 1) < 1e-16) break;
        }
        return h;
    }

    /// <summary>Regularized incomplete beta I_x(a, b), a,b &gt; 0, x in [0,1].</summary>
    static double BetaI(double a, double b, double x)
    {
        if (x == 0) return 0;
        if (x == 1) return 1;
        double bt = Math.Exp(GammLn(a + b) - GammLn(a) - GammLn(b)
                             + a * Math.Log(x) + b * Math.Log(1 - x));
        if (x < (a + 1) / (a + b + 2))
            return bt * BetaCf(a, b, x) / a;
        return 1 - bt * BetaCf(b, a, 1 - x) / b;    // symmetry: faster side
    }

    /// <summary>The whole string as one number — sign, digits, decimal
    /// point, exponent, whitespace either side — or false. VAL, ISNUMERIC
    /// and VALOR all answer through this, which is what keeps the quickref
    /// promise "IsNumeric(s) is true iff Val(s) would succeed" one fact.
    ///
    /// This was C strtod's longest-prefix parse until the geo build showed
    /// what that costs: "1.2.3" read as 1.2 with the stray full stop
    /// silently dropped, and a mistyped coordinate parsed to a real place
    /// hundreds of miles away. A trailing remainder is a refusal now, not
    /// a discard.</summary>
    public static bool Strtod(string s, out double v)
    {
        v = 0;
        int i0 = 0;
        while (i0 < s.Length && char.IsWhiteSpace(s[i0])) i0++;
        int j = i0;
        if (j < s.Length && (s[j] == '+' || s[j] == '-')) j++;
        int digits = 0;
        while (j < s.Length && char.IsAsciiDigit(s[j])) { j++; digits++; }
        if (j < s.Length && s[j] == '.')
        {
            j++;
            while (j < s.Length && char.IsAsciiDigit(s[j])) { j++; digits++; }
        }
        if (digits == 0) return false;
        int end = j;
        if (j < s.Length && (s[j] == 'e' || s[j] == 'E'))
        {
            int m = j + 1;
            if (m < s.Length && (s[m] == '+' || s[m] == '-')) m++;
            int ed = 0;
            while (m < s.Length && char.IsAsciiDigit(s[m])) { m++; ed++; }
            if (ed > 0) end = m;
        }
        for (int k = end; k < s.Length; k++)
            if (!char.IsWhiteSpace(s[k])) return false;
        return double.TryParse(s[i0..end], NumberStyles.Float, Inv, out v);
    }
}
