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
    // The full path of the file in each slot of files, so that a path
    // already open is refused on every platform alike.
    readonly string?[] filePaths = new string?[16];

    // ---- handles ----
    // A handle number is never used twice in a run, and each knows its
    // kind. A number names a slot in files or socks while its handle is
    // open; once closed, the number is kept so that a later use of it
    // stops with "handle N is closed" and can never reach a file or a
    // socket opened since in the same slot. A socket is a listener or a
    // connection, and a word that takes one stops when given the other.
    enum HandleKind { File, Listener, Connection }
    readonly Dictionary<int, (HandleKind Kind, int Slot)> liveHandles = new();
    readonly HashSet<int> closedHandles = new();
    int nextHandle = 1;
    // The windows this program holds open, one slot each. Every window
    // takes a slot, from SCRIBBLEROPEN or TRYSCRIBBLEROPEN, so the limit
    // of ScribblerHandle.MaxOpen is one count for both. A slot is free
    // when it is empty or its window is closed, by the program or by the
    // user, so a window the user shut gives its slot back.
    //
    // The slot number is also how a reckoner seed reaches a window: a
    // SCRIBBLER is its own Value kind, so unlike a file or a socket it
    // cannot be carried by a number, and a resource held in reckoner's
    // named table is found again by an integer the binding carries.
    // SCRIBBLEROF and SCRIBBLERSHUT exist for that and nothing else.
    readonly Value?[] scribs = new Value?[ScribblerHandle.MaxOpen];
    readonly Socket?[] socks = new Socket?[16];   // TCP: connected sockets and listeners share the table
    // What this run may reach, fixed when the engine is made: see Grants.
    // The launcher or the host gives them, and nothing else changes them.
    readonly Grants grants;
    readonly bool netOK;
    readonly bool fileOK;
    // True when a capability other than the network is withheld, so the
    // check at the top of Builtin costs nothing when none is. The network
    // words check for themselves (RequireNet), because `mill run`
    // withholds the network by default.
    readonly bool withheld;
    // Null unless the host gave a file root, in which case NO file word
    // may reach outside that directory — see FileRoot, and PopPath below,
    // which is the one door every path in this file goes through.
    readonly FileRoot? fileRoot;
    readonly int connectTimeoutMs = 10_000;       // TCPCONNECT: bounded handshake wait
    const int SendPollMicros = 5_000_000;         // TCPSEND: bounded wait for a full send buffer to drain
    // TRYTCPREQUEST: the one deadline for the whole conversation.
    readonly int netDeadlineMs = 30_000;
    // The bytes a text receive took that begin a character whose other
    // bytes have not arrived, kept for the next receive on the slot.
    readonly byte[]?[] partial = new byte[]?[16];

    /// <summary>The stack every launcher gives a Shoddy program: `mill
    /// run` and `mill dap`, a woven program's own Main, the hosting
    /// surface's RunWovenAsync and the perch's launch all start the
    /// program on a thread of this size. It is reserved address space,
    /// committed only as recursion deepens, so an ordinary program pays
    /// nothing for it; a non-tail recursion millions deep returns instead
    /// of killing the process at the twenty thousand frames a 1 MB thread
    /// allowed. Calls deeper than MaxCallDepth, or than this stack holds,
    /// stop the program with a message (Deepen).</summary>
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
    const int TlsHandshakeTimeoutMs = 10_000;     // TCPSECURE: a handshake is a connect
    readonly int tlsReadTimeoutMs = 30_000;       // TCPRECV secured: a slow API is normal, a hung one must still die
    Xoshiro rnd = new();   // reassigned by SEED for reproducible runs

    /// <summary>The items Shuffle and Sample have moved, counted so that
    /// a test can prove the work is linear in the length.</summary>
    public long ItemsMoved { get; private set; }
    readonly TextWriter O;
    readonly TextReader In;
    /// <summary>The reader behind InKey, made on its first use. Once it
    /// reads input that is not the live console, Input and InputLine read
    /// through it too, so no character is read twice or lost.</summary>
    KeyReader? keys;

    /// <summary>True when In is the live console, which a person types at.</summary>
    bool LiveConsole => ReferenceEquals(In, Console.In) && !Console.IsInputRedirected;

    /// <summary>Where Input and InputLine read their lines.</summary>
    TextReader Lines => keys is { Live: false } ? keys : In;

    /// <summary>A line of input, stopping the program when the input is
    /// not valid UTF-8.</summary>
    string? LineOfInput(int line, string w)
    {
        try { return Lines.ReadLine(); }
        catch (DecoderFallbackException) { throw Die(line, $"{w}: the input is not valid UTF-8 text"); }
    }

    /// <summary>For a launcher whose process is the program: the console
    /// reads and writes UTF-8, with no byte order mark, and input that is
    /// not valid UTF-8 stops the word that reads it.</summary>
    public static void Utf8Console()
    {
        try { Console.OutputEncoding = new UTF8Encoding(false); } catch (IOException) { }
        try { Console.InputEncoding = Text.Utf8; } catch (IOException) { }
    }

    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    readonly string[] progArgs;

    /// <summary>An engine writing to <paramref name="output"/> and reading
    /// <paramref name="input"/> (the console when null), with the
    /// program's own arguments, and the grants given, or
    /// <see cref="Grants.Process"/> when none are.</summary>
    public Engine(TextWriter? output = null, TextReader? input = null, string[]? args = null,
                  Grants? grants = null)
    {
        O = output ?? Console.Out;
        In = input ?? Console.In;
        progArgs = args ?? Array.Empty<string>();
        this.grants = grants ?? Grants.Process;
        netOK = this.grants.Has("net");
        fileOK = this.grants.Has("file");
        withheld = Grants.Names.Any(c => c != "net" && !this.grants.Has(c));
        fileRoot = this.grants.Root;
        if (OwnsProcess) owner = this;
    }

    /// <summary>The grants this engine was made with.</summary>
    public Grants Granted => grants;

    /// <summary>Whether a server's certificate is accepted: the system
    /// trusts it, or the only fault is its chain and the chain builds to
    /// a root the grants add. A name that does not match is never
    /// accepted, and nothing turns the check off.</summary>
    bool CertificateOk(X509Certificate? cert, SslPolicyErrors errors)
    {
        if (errors == SslPolicyErrors.None) return true;
        if (errors != SslPolicyErrors.RemoteCertificateChainErrors || cert == null
            || grants.TrustedRoots.Count == 0)
            return false;
        using var leaf = X509CertificateLoader.LoadCertificate(cert.GetRawCertData());
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        foreach (X509Certificate2 root in grants.TrustedRoots)
            chain.ChainPolicy.CustomTrustStore.Add(root);
        return chain.Build(leaf);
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
    string PopPath(int line, string w, out string asked)
    {
        asked = PopStr(line, w);
        if (fileRoot is null) return asked;
        return fileRoot.Contain(asked)
            ?? throw Die(line, $"{w}: '{asked}' is outside the file root");
    }

    /// <summary>PopPath for the guarded words, which report rather than
    /// stop: null when files are not granted or the path escapes the
    /// root, with what was asked for and the reason handed back so the
    /// refusal can name them. Each caller answers in its own shape — a
    /// Result, a Boolean — which is why this cannot be one helper with
    /// the refusal built in.</summary>
    string? PopPathOr(int line, string w, out string asked, out string why)
    {
        asked = PopStr(line, w);
        if (!fileOK) { why = Grants.Reason("file"); return null; }
        why = "OUTSIDE THE FILE ROOT";
        return fileRoot is null ? asked : fileRoot.Contain(asked);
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

    // ---- whole numbers, positions, counts and finite answers ----------
    // Every argument that must be a whole number comes through here. A
    // fraction stops the program, and nothing is ever cut or rounded to
    // fit. Milliseconds and frequencies are not whole numbers and do not
    // come through here.

    /// <summary>A whole number from an argument, or a stop that names the
    /// word and shows the value.</summary>
    static double WholeArg(double d, int line, string w)
    {
        if (!IsWhole(d)) throw Die(line, $"{w} needs a whole number, got {Format.Num(d)}");
        return d;
    }

    /// <summary>A whole number as an int. A value past the ends of an int
    /// is held at the end, so the range check that follows refuses it.</summary>
    static int IntArg(double d, int line, string w)
    {
        WholeArg(d, line, w);
        return d >= int.MaxValue ? int.MaxValue : d <= int.MinValue ? int.MinValue : (int)d;
    }

    int PopInt(int line, string w) => IntArg(PopNum(line, w), line, w);

    /// <summary>A position, counted from 1.</summary>
    static int PosArg(double d, int line, string w)
    {
        int k = IntArg(d, line, w);
        if (d < 1) throw Die(line, $"{w}: position {Format.Num(d)} is below 1");
        return k;
    }

    /// <summary>A count: whole, and not negative.</summary>
    static int CountArg(double d, int line, string w)
    {
        int n = IntArg(d, line, w);
        if (d < 0) throw Die(line, $"{w}: count {Format.Num(d)} is negative");
        return n;
    }

    /// <summary>A colour channel: whole, from 0 to 255.</summary>
    byte PopChannel(int line, string w)
    {
        double d = WholeArg(PopNum(line, w), line, w);
        if (d < 0 || d > 255) throw Die(line, $"{w}: {Format.Num(d)} is outside 0 to 255");
        return (byte)d;
    }

    static ShoddyError TooLarge(int line, string w) => Die(line, $"{w}: the result is too large");

    /// <summary>A Number is always finite. An answer that is infinite or
    /// not a number stops the program, and the message names the word.</summary>
    void PushFinite(double r, int line, string w)
    {
        if (!double.IsFinite(r)) throw Die(line, $"the answer of {w} is not a finite number");
        PushNum(r);
    }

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
    public void CallQuot(Value f, int line = 0)
    {
        if (f.Body != null)
        {
            Deepen(line);
            f.Body();
            if (next != null) Land();
            depth--;
            return;
        }
        for (Cell c = f.List!; c.Length > 0; c = c.Tail!)
        {
            QItem it = c.Head!;
            if (it.Lit != null) Push(it.Lit);
            else it.Act!();
        }
    }

    // ---- jumps ---------------------------------------------------------
    // A call in tail position is a jump. The body that makes it hands
    // over the function to run next and returns, with the arguments left
    // on the value stack. The nearest caller that waits for a result, the
    // entry of a Def or CallQuot, then runs what was handed over, and
    // whatever that hands over in turn. So a loop written as tail calls
    // uses no stack, whether a call goes to a Def, into a compiled
    // machine, or through CALL or IFTE.

    // What runs next: an Action<Engine> for the body of a Def, an Action
    // for the body of a quotation, null when nothing was handed over.
    object? next;

    /// <summary>Has a body handed over a function to run next?</summary>
    public bool Jumping => next != null;

    /// <summary>A tail call by name: the body of the Def, or the entry
    /// of a machine's word, runs next.</summary>
    public void JumpTo(Action<Engine> def) => next = def;

    /// <summary>Run what was handed over, until nothing is.</summary>
    public void Land()
    {
        while (next != null)
        {
            object n = next;
            next = null;
            if (n is Action<Engine> def) def(this);
            else ((Action)n)();
        }
    }

    /// <summary>CALL in tail position.</summary>
    public void JumpCall(int line) => JumpInto(PopFunc(line, "CALL"), line);

    /// <summary>IFTE in tail position.</summary>
    public void JumpIfte(int line)
    {
        Value fe = PopFunc(line, "IFTE"), te = PopFunc(line, "IFTE");
        bool c = PopBool(line, "IFTE");
        JumpInto(c ? te : fe, line);
    }

    void JumpInto(Value f, int line)
    {
        if (f.Body != null) next = f.Body;
        else CallQuot(f, line);     // a list of items: each is pushed or run here
    }

    /// <summary>How many calls may be waiting for a result at once. A
    /// jump is not a call and does not count.</summary>
    public const int MaxCallDepth = 2_500_000;

    int depth;

    /// <summary>Set by a launcher whose process is the program: `mill
    /// run` and a woven program's own Main. There, calls that went too
    /// deep end the process with the message and exit code of any other
    /// stop, at once. Unwinding millions of frames takes .NET minutes,
    /// and nothing is left to run after them. A host that runs a program
    /// inside its own process leaves this off and gets the stop as a
    /// ShoddyError, as it gets every other.</summary>
    public static bool OwnsProcess;

    /// <summary>The entry of each Def and each quotation makes this check
    /// as it starts, and calls <see cref="Rise"/> as it ends. A run of
    /// ordinary calls deeper than the limit, or one that has used the
    /// stack, stops the program here, while there is still room to say
    /// so. <paramref name="file"/> is the file of the Def entered, when
    /// that is not the program's own file.</summary>
    public void Deepen(int line, string? file = null)
    {
        if (depth >= MaxCallDepth ||
            !System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            ShoddyError deep = Die(line, "the calls went too deep");
            if (file != null) deep = deep.In(file);
            if (OwnsProcess && Sink == null)
            {
                O.Flush();
                Console.Out.Flush();
                string at = line <= 0 ? "" : file == null ? $" (line {line})" : $" ({file}:{line})";
                Console.Error.WriteLine("ERROR" + at + ": " + deep.Message);
                CloseAll();
                Environment.Exit(1);
            }
            throw deep;
        }
        depth++;
    }

    /// <summary>A call that <see cref="Deepen"/> counted has ended.</summary>
    public void Rise() => depth--;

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

    /// <summary>Selection without replacement, as the spec states it: the
    /// items go into an array of m, and for each place i from 0 the item
    /// at i + Floor(Rnd * (m - i)) is swapped into place i. Shuffle fills
    /// every place and Sample the first n, so a sample is the start of the
    /// shuffle the same seed gives. Each item is moved a fixed number of
    /// times, so the work is linear.</summary>
    List<Value> Draw(Value l, int n, int line, string who)
    {
        var a = new List<Value>(SeqValues(l, line, who));
        int m = a.Count, k = Math.Min(n, m);
        ItemsMoved += m;
        for (int i = 0; i < k; i++)
        {
            int j = i + (int)Math.Floor(rnd.NextDouble() * (m - i));
            (a[i], a[j]) = (a[j], a[i]);
            ItemsMoved += 2;
        }
        if (k < m) a.RemoveRange(k, m - k);
        return a;
    }

    /// <summary>Build a new list (quotation-kind sequence) of values.</summary>
    static Value NewValueList(IReadOnlyList<Value> vals, int line) =>
        Value.OfList(Cell.FromValues(vals));

    /// <summary>A quotation literal: its items as the weave built them, a
    /// new identity, and the whole body as one closure. Each evaluation of
    /// a Fn or a section is a function of its own, so two of them are never
    /// equal, whatever they captured, and each equals itself.</summary>
    public void PushCQuot(QItem[] items, Action? body) =>
        Push(Value.OfCQuot(new object(), Cell.FromItems(items), body));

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
            case VType.Image:                   // the same kind, size and pixels
                return a.Image!.SameAs(b.Image!);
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

    /// <summary>The reason a guarded write reports, from the same kind of
    /// closed set as <see cref="ReadWhy"/>.</summary>
    static string WriteWhy(Exception e, string path) =>
        Directory.Exists(path) ? "IS A DIRECTORY"
        : e is DirectoryNotFoundException ? "NO SUCH FOLDER"
        : e is UnauthorizedAccessException ? "ACCESS DENIED"
        : "UNWRITABLE";

    // ---- binary random-access files ----

    /// <summary>A new handle number for a slot of the given kind.</summary>
    int Issue(HandleKind kind, int slot)
    {
        int h = nextHandle++;
        liveHandles[h] = (kind, slot);
        return h;
    }

    /// <summary>The slot an open handle of this kind names, or a stop that
    /// says why it names none: the wrong kind, closed, or never given.</summary>
    int SlotOf(double hd, HandleKind kind, int line, string w) => SlotWhere(hd, line, w, kind, kind);

    /// <summary>The slot of an open socket, a listener or a connection.</summary>
    int SockSlotOf(double hd, int line, string w) =>
        SlotWhere(hd, line, w, HandleKind.Listener, HandleKind.Connection);

    int SlotWhere(double hd, int line, string w, HandleKind a, HandleKind b)
    {
        int h = IntArg(hd, line, w);
        if (liveHandles.TryGetValue(h, out var e))
        {
            string want = a == b ? Noun(a) : "socket handle";
            if (e.Kind != a && e.Kind != b)
                throw Die(line, $"{w} needs a {want}, got a {Noun(e.Kind)}");
            return e.Slot;
        }
        if (closedHandles.Contains(h)) throw Die(line, $"{w}: handle {h} is closed");
        throw a == HandleKind.File
            ? Die(line, $"{w}: {h} is not an open file handle")
            : Die(line, $"{w}: {h} is not an open socket handle");
    }

    static string Noun(HandleKind k) => k switch
    {
        HandleKind.File => "file handle",
        HandleKind.Listener => "listener",
        _ => "connection",
    };

    /// <summary>A handle closed: its number is never used again.</summary>
    void Retire(int h)
    {
        liveHandles.Remove(h);
        closedHandles.Add(h);
    }

    /// <summary>The handle number of a file slot, open or not.</summary>
    FileStream BinHandle(double h, int line, string w) => files[SlotOf(h, HandleKind.File, line, w)]!;

    /// <summary>A file the program may only read stops a word that writes.</summary>
    FileStream BinWritable(double h, int line, string w)
    {
        FileStream f = BinHandle(h, line, w);
        if (!f.CanWrite) throw Die(line, $"{w}: the file is read-only");
        return f;
    }

    /// <summary>Two spellings of one file name the same file where the
    /// volume compares names without case, as macOS and Windows do.</summary>
    static readonly StringComparer PathNames =
        OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    /// <summary>Whether the program already has this file open.</summary>
    bool IsOpen(string path)
    {
        string full = Path.GetFullPath(path);
        foreach (string? p in filePaths)
            if (p != null && PathNames.Equals(p, full)) return true;
        return false;
    }

    /// <summary>Open a file for BOpen or TryBOpen: for reading and writing,
    /// or for reading only when the program may read it and not write it.</summary>
    static FileStream OpenBinary(string path, FileMode mode)
    {
        try
        {
            return new FileStream(path, mode, FileAccess.ReadWrite, FileShare.None);
        }
        catch (UnauthorizedAccessException) when (File.Exists(path))
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        }
    }

    /// <summary>Close every handle the run still has open, writing out what
    /// was written to it. A run calls this when it ends, however it ends.
    /// It may be called more than once.</summary>
    public void CloseAll()
    {
        lock (liveHandles)
        {
            for (int k = 0; k < files.Length; k++)
            {
                FileStream? f = files[k];
                if (f == null) continue;
                try { f.Dispose(); } catch (Exception) { }
                files[k] = null;
                filePaths[k] = null;
            }
            for (int k = 0; k < socks.Length; k++)
            {
                if (tls[k] is SslStream sec) { try { sec.Dispose(); } catch (Exception) { } tls[k] = null; }
                if (socks[k] is Socket sk)
                {
                    try { sk.Shutdown(SocketShutdown.Both); } catch (Exception) { }
                    try { sk.Dispose(); } catch (Exception) { }
                    socks[k] = null;
                }
                tlsEof[k] = false;
                partial[k] = null;
            }
            foreach (int h in liveHandles.Keys) closedHandles.Add(h);
            liveHandles.Clear();
        }
    }

    /// <summary>The engine of the run whose process this is, closed when the
    /// process ends by a signal from its host. Set by <see cref="CloseOnExit"/>.</summary>
    static Engine? owner;

    /// <summary>For a launcher whose process is the program: close every
    /// handle of the run when the process is told to end.</summary>
    public static void CloseOnExit()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) => owner?.CloseAll();
        Console.CancelKeyPress += (_, _) => owner?.CloseAll();
    }

    // ---- TCP/IP sockets ----

    // A slot of socks holds either a listener (from TCPLISTEN) or a
    // connection (from TCPCONNECT, TRYTCPCONNECT or TCPACCEPT). Both are
    // raw Sockets in one table, and the handle's kind tells them apart.

    int SockSlot(int line, string w)
    {
        int slot = Array.IndexOf(socks, null);
        if (slot < 0) throw Die(line, $"{w}: too many open sockets");
        return slot;
    }

    void RequireNet(int line, string w)
    {
        if (!netOK) throw Die(line, grants.Refusal(w, "net"));
    }

    /// <summary>An Err carrying one sentence and no position, for the
    /// guarded words whose failure has nowhere in anything to point at.</summary>
    void PushErrAt(string why) =>
        Push(Value.OfRec(Prelude.Err, new[] { Value.OfStr(why), Value.OfNum(0) }));

    /// <summary>The slot a scribbler number names, or death. Only a seed
    /// holding its own binding reaches this.</summary>
    /// <summary>The first free window slot, or -1 when all are in use.</summary>
    int FreeScribSlot()
    {
        for (int i = 0; i < scribs.Length; i++)
            if (scribs[i] is not { } v || v.Scribbler!.Closed) return i;
        return -1;
    }

    /// <summary>Why a window cannot be opened at this size, or null when
    /// it can. Window and Try forms share the reasons.</summary>
    static string? WindowSizeFault(int wid, int hgt, bool forTry) =>
        wid < 1 || hgt < 1
            ? forTry ? $"{wid}x{hgt} IS SMALLER THAN 1x1" : $"size must be at least 1x1, got {wid}x{hgt}"
        : wid > ScribblerHandle.MaxSide || hgt > ScribblerHandle.MaxSide
            ? forTry ? $"{wid}x{hgt} IS LARGER THAN {ScribblerHandle.MaxSide}x{ScribblerHandle.MaxSide}"
                     : $"size must be at most {ScribblerHandle.MaxSide}x{ScribblerHandle.MaxSide}, got {wid}x{hgt}"
        : null;

    /// <summary>Make the window, fill in its buffer and count it open.
    /// Null when there is no display.</summary>
    static ScribblerHandle? MakeWindow(Func<int, int, ScribblerHandle> make, int wid, int hgt)
    {
        ScribblerHandle h;
        try
        {
            h = make(wid, hgt);                 // blocks until the window exists
        }
        catch (NoDisplayException)
        {
            return null;
        }
        h.Width = wid; h.Height = hgt;
        if (h.Pixels.Length != wid * hgt * 4) h.Pixels = new byte[wid * hgt * 4];
        Interlocked.Increment(ref ScribblerRegistry.OpenCount);
        return h;
    }

    int ScribSlot(double n, int line, string w)
    {
        int k = IntArg(n, line, w);
        if (k < 1 || k > scribs.Length || scribs[k - 1] == null)
            throw Die(line, $"{w}: {k} is not an open scribbler");
        return k - 1;
    }

    /// <summary>ConnectAsync(...).Wait(...) and AuthenticateAsClientAsync
    /// both surface their real fault inside an AggregateException, so the
    /// phrase would be UNREACHABLE for everything without this. Nested
    /// aggregates unwrap too — Flatten then take the first, since a single
    /// awaited task has exactly one.</summary>
    static Exception Unwrap(Exception e) =>
        e is AggregateException ag && ag.Flatten().InnerExceptions.Count > 0
            ? ag.Flatten().InnerExceptions[0]
            : e;

    /// <summary>TRYTCPCONNECT's and TRYTCPREQUEST's Err, in the shape
    /// TRYREADFILE and TRYBOPEN already established: one sentence naming
    /// what could not be reached and a reason from a closed set. At is 0:
    /// a failure to connect has no position in anything.</summary>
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
        // A plain word whose capability is not granted stops here, before
        // it touches anything. A guarded word answers for itself.
        if (withheld && Grants.CapabilityOf(w) is string cap && !grants.Has(cap)
            && !Grants.Guarded.Contains(w))
            throw Die(line, grants.Refusal(w, cap));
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
            case "+": { double b = PopNum(line, w), a = PopNum(line, w); PushFinite(a + b, line, w); return true; }
            case "-": { double b = PopNum(line, w), a = PopNum(line, w); PushFinite(a - b, line, w); return true; }
            case "*": { double b = PopNum(line, w), a = PopNum(line, w); PushFinite(a * b, line, w); return true; }
            case "/":
            {
                double b = PopNum(line, w), a = PopNum(line, w);
                if (b == 0) throw Die(line, "division by zero");
                PushFinite(a / b, line, w); return true;
            }
            case "MOD":
            {
                double b = PopNum(line, w), a = PopNum(line, w);
                if (b == 0) throw Die(line, "MOD: division by zero");
                PushNum(a % b); return true;    // C fmod semantics
            }
            case "WRAP":
            {
                // Floored modulo: the answer carries the divisor's sign, so
                // Wrap(-10, 360) is 350, not -10, for angles and indexes.
                // The remainder is exact. Adding the divisor to a tiny
                // negative remainder can round up to the divisor itself,
                // which is outside the range, so that case takes the
                // nearest Number inside it.
                double b = PopNum(line, w), a = PopNum(line, w);
                if (b == 0) throw Die(line, "WRAP: division by zero");
                double r = a % b;
                if (r != 0 && (r < 0) != (b < 0)) r += b;
                if (r == b) r = b > 0 ? Math.BitDecrement(b) : Math.BitIncrement(b);
                PushNum(r); return true;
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
            case "ROUND":                       // half-up: the nearest whole number, and a half goes up
            {
                double a = PopNum(line, w), f = Math.Floor(a);
                PushNum(a - f >= 0.5 ? f + 1 : f);   // a - f is exact, so no sum rounds the wrong way
                return true;
            }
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
            case "EXP": PushFinite(Math.Exp(PopNum(line, w)), line, w); return true;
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
            case "SEED": rnd = new Xoshiro(PopNum(line, w)); return true;   // ( n -- ) reproducible RND, any Number

            /* ---- special functions (stats CDFs; not in System.Math) ---- */
            case "ERF":                         // ( x -- erf(x) ), odd, from -1 to 1
            {
                double x = PopNum(line, w);
                double p = Math.Abs(x) > 6 ? 1 : GammaP(0.5, x * x, line, w);   // erf(|x|) = P(1/2, x^2); 1 to the last bit past 6
                PushNum(x >= 0 ? p : -p);
                return true;
            }
            case "GAMMAP":                      // ( a x -- P(a,x) ), regularized lower incomplete gamma
            {
                double x = PopNum(line, w), a = PopNum(line, w);
                if (a <= 0) throw Die(line, "GAMMAP: A must be positive");
                if (x < 0) throw Die(line, "GAMMAP: X must be non-negative");
                PushNum(GammaP(a, x, line, w));
                return true;
            }
            case "BETAI":                       // ( a b x -- I_x(a,b) ), regularized incomplete beta
            {
                double x = PopNum(line, w), bb = PopNum(line, w), aa = PopNum(line, w);
                if (aa <= 0 || bb <= 0) throw Die(line, "BETAI: A and B must be positive");
                if (x < 0 || x > 1) throw Die(line, "BETAI: X outside [0, 1]");
                PushNum(BetaI(aa, bb, x, line, w));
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
                string subs = PopStr(line, w);
                Value sv = PopStrVal(line, w);
                string s = sv.Str!;
                if (subs.Length == 0) { PushNum(0); return true; }
                int at = s.IndexOf(subs, StringComparison.Ordinal);
                PushNum(at < 0 ? 0 : Text.Index(s, at, sv.CpLength) + 1);
                return true;
            }
            case "INSTRFROM":                   // ( s sub from -- pos ), 0 if absent
            {
                double from = PopNum(line, w);
                string subs = PopStr(line, w);
                Value sv = PopStrVal(line, w);
                string s = sv.Str!;
                int count = sv.CpLength;
                if (from < 1 || from != Math.Floor(from))
                    throw Die(line, "INSTRFROM: start must be a whole number, at least 1");
                // A start past the end is an ordinary answer — nothing occurs
                // there — but IndexOf throws on it, so the guard is the answer
                // and not tidiness. Ordinal to match INSTR above, without which
                // InstrFrom(s, sub, 1) would disagree with Instr(s, sub).
                if (subs.Length == 0 || from > count) { PushNum(0); return true; }
                int at = s.IndexOf(subs, Text.Offset(s, (int)from - 1, count), StringComparison.Ordinal);
                PushNum(at < 0 ? 0 : Text.Index(s, at, count) + 1);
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
                    c = Text.Compare(a.Str!, b.Str!);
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
                if ((long)a.StrLength + b.StrLength > Value.MaxStrLength) throw TooLarge(line, w);
                if (a.StrLength + b.StrLength <= Value.RopeThreshold) PushStr(a.Str + b.Str);
                else Push(Value.OfRope(a, b));
                return true;
            }
            case "LEN": PushNum(PopStrVal(line, w).CpLength); return true;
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
            // Every position and count below is in characters, that is code
            // points. Text.Sub and Text.Offset index a string with no
            // character above U+FFFF exactly as its units are.
            case "LEFT":
            {
                int n = CountArg(PopNum(line, w), line, w);
                Value sv = PopStrVal(line, w);
                int count = sv.CpLength;
                n = Math.Min(n, count);
                PushStr(Text.Sub(sv.Str!, 0, n, count)); return true;
            }
            case "RIGHT":
            {
                int n = CountArg(PopNum(line, w), line, w);
                Value sv = PopStrVal(line, w);
                int count = sv.CpLength;
                n = Math.Min(n, count);
                PushStr(Text.Sub(sv.Str!, count - n, n, count)); return true;
            }
            case "MID":                         // ( s start len -- s' ), 1-based
            {
                int n = CountArg(PopNum(line, w), line, w);
                int start = PosArg(PopNum(line, w), line, w);
                Value sv = PopStrVal(line, w);
                int count = sv.CpLength;
                if (start > count) { PushStr(""); return true; }   // a run past the end is empty
                if ((long)start - 1 + n > count) n = count - (start - 1);
                PushStr(Text.Sub(sv.Str!, start - 1, n, count)); return true;
            }
            case "CHR":                         // ( n -- s ), one code point; 0 is the NUL character
            {
                double c = PopNum(line, w);
                if (!Text.IsCodePoint(c))
                    throw Die(line, $"CHR: {Format.Num(c)} is not a Unicode code point");
                PushStr(Text.Of((int)c));
                return true;
            }
            case "ASC":
            {
                string s = PopStr(line, w);
                if (s.Length == 0) throw Die(line, "ASC of empty string");
                PushNum(Text.At(s, 0)); return true;
            }
            case "CODES":                       // ( s -- arr ), total
            {
                Value sv = PopStrVal(line, w);
                string s = sv.Str!;
                var res = new Value[sv.CpLength];
                int k = 0;
                for (int i = 0; i < s.Length; k++)
                {
                    int cp = Text.At(s, i);
                    res[k] = Value.OfNum(cp);
                    i += cp > 0xFFFF ? 2 : 1;
                }
                Push(Value.OfArr(res)); return true;
            }
            case "CODEAT":                      // ( s k -- n ), 1-based
            {
                double k = PopNum(line, w);
                Value sv = PopStrVal(line, w);
                string s = sv.Str!;
                int count = sv.CpLength;
                // Two bounds, two messages. Below 1 is a counting mistake;
                // past the end is a length mistake, and carries the length so
                // the caller can see the off-by-one. MID clamps here instead,
                // which is what puts the abort a word away from the mistake.
                if (k < 1 || k != Math.Floor(k))
                    throw Die(line, "CODEAT: position must be a whole number, at least 1");
                if (k > count)
                    throw Die(line, $"CODEAT: position {Format.Num(k)} is past the end of a {count}-character string");
                PushNum(Text.At(s, Text.Offset(s, (int)k - 1, count))); return true;
            }
            case "FROMCODES":                   // ( seq -- s ), the inverse of CODES
            {
                Value a = PopSeq(line, w);
                var sb = new StringBuilder(SeqLen(a));
                foreach (Value v in SeqValues(a, line, w))
                {
                    if (v.T != VType.Num)
                        throw Die(line, $"{w} expects a NUMBER, got {Value.TypeName(v.T)}");
                    // Checked before the cast, never after: a cast of a double
                    // truncates and wraps silently.
                    if (v.Num != Math.Floor(v.Num))
                        throw Die(line, $"FROMCODES: code {Format.Num(v.Num)} is not a whole number");
                    if (!Text.IsCodePoint(v.Num))
                        throw Die(line, $"FROMCODES: {Format.Num(v.Num)} is not a Unicode code point");
                    sb.Append(Text.Of((int)v.Num));     // 0 appends the NUL character
                }
                PushStr(sb.ToString()); return true;
            }
            case "UPPER":
            case "LOWER":
            {
                // Unicode's simple case mapping, one code point at a time,
                // the same under every locale.
                PushStr(Text.Case(PopStr(line, w), w == "UPPER")); return true;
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
            {
                Value v = Pop(line);
                // A pipe whose reader has gone refuses the write, and the
                // program stops rather than run on writing to nothing.
                try { Printer.PrintValue(O, v); O.Write('\n'); }
                catch (IOException) { throw Die(line, "PRINT: the output is closed"); }
                return true;
            }
            case "WRITE":                       // ( v -- ) the value with no newline, for a prompt or a partial line
            {
                Value v = Pop(line);
                try { Printer.PrintValue(O, v); O.Flush(); }
                catch (IOException) { throw Die(line, "WRITE: the output is closed"); }
                return true;
            }
            case "READFILE":                    // ( path -- s ) whole file, as UTF-8
            {
                string path = PopPath(line, w, out string asked);
                byte[] buf;
                try { buf = File.ReadAllBytes(path); }
                catch (Exception) { throw Die(line, $"READFILE: cannot open '{asked}'"); }
                PushStr(Text.DecodeFile(buf) ?? throw Die(line, $"READFILE: not valid UTF-8: {asked}"));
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
                string? path = PopPathOr(line, w, out string readAsked, out string readWhy);
                if (path is null)
                {
                    Push(Value.OfRec(Prelude.Err, new[]
                    {
                        Value.OfStr($"CANNOT READ '{readAsked}' ({readWhy})"),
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
                string? text = Text.DecodeFile(buf);
                if (text is null) { PushErrAt($"CANNOT READ '{readAsked}' (NOT VALID UTF-8)"); return true; }
                Push(Value.OfRec(Prelude.Ok, new[] { Value.OfStr(text) }));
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
                // shape.) Same decoding as READFILE (UTF-8, a byte order
                // mark at the start passed over), the same file-root guard,
                // and the same Err phrases as TRYREADFILE. A line ends at \n, \r\n
                // or a bare \r; a final newline closes the last line rather
                // than opening an empty one; an empty file is Ok of an empty
                // list. ReadLines in file.shoddy is the aborting form, defined
                // over this one.
                string? path = PopPathOr(line, w, out string linesAsked, out string linesWhy);
                if (path is null)
                {
                    Push(Value.OfRec(Prelude.Err, new[]
                    {
                        Value.OfStr($"CANNOT READ '{linesAsked}' ({linesWhy})"),
                        Value.OfNum(0),
                    }));
                    return true;
                }
                byte[] raw;
                try { raw = File.ReadAllBytes(path); }
                catch (Exception e) when (e is not ShoddyError)
                {
                    Push(Value.OfRec(Prelude.Err, new[]
                    {
                        Value.OfStr($"CANNOT READ '{linesAsked}' ({ReadWhy(e, path)})"),
                        Value.OfNum(0),
                    }));
                    return true;
                }
                string? whole = Text.DecodeFile(raw);
                if (whole is null) { PushErrAt($"CANNOT READ '{linesAsked}' (NOT VALID UTF-8)"); return true; }
                var lines = new List<Value>();
                foreach (string text in Text.Lines(whole)) lines.Add(Value.OfStr(text));
                Push(Value.OfRec(Prelude.Ok, new[] { NewValueList(lines, line) }));
                return true;
            }
            case "WRITEFILE":
            case "APPENDFILE":
            {
                string s = PopStr(line, w);     // ( path s -- )
                string path = PopPath(line, w, out string asked);
                try
                {
                    using var f = new FileStream(path,
                        w == "WRITEFILE" ? FileMode.Create : FileMode.Append, FileAccess.Write);
                    f.Write(Text.Utf8.GetBytes(s));
                }
                catch (Exception e) when (e is not ShoddyError)
                {
                    throw Die(line, $"{w}: cannot open '{asked}'");
                }
                return true;
            }
            case "TRYAPPENDFILE":               // ( path s -- Result )
            case "TRYAPPENDLINE":
            {
                // APPENDFILE with the failure reported rather than fatal, and
                // its line twin. The file is opened to add to and is never
                // read back and written whole, so a file that cannot be
                // written is left exactly as it was. TRYAPPENDLINE puts a
                // line end first when the file's last byte is not one, so the
                // new line starts on a line of its own. Ok carries the count
                // of bytes added.
                string s = PopStr(line, w);
                string? path = PopPathOr(line, w, out string appendAsked, out string appendWhy);
                bool asLine = w == "TRYAPPENDLINE";
                if (asLine && s.AsSpan().IndexOfAny('\n', '\r') >= 0)
                    throw Die(line, $"{w}: the line holds a line end");
                if (path is null) { PushErrAt($"CANNOT WRITE '{appendAsked}' ({appendWhy})"); return true; }
                try
                {
                    using var f = new FileStream(path, FileMode.OpenOrCreate,
                        asLine ? FileAccess.ReadWrite : FileAccess.Write);
                    bool needsEnd = false;
                    if (asLine && f.Length > 0)
                    {
                        f.Position = f.Length - 1;
                        needsEnd = f.ReadByte() != '\n';
                    }
                    f.Position = f.Length;
                    byte[] body = Text.Utf8.GetBytes((needsEnd ? "\n" : "") + s + (asLine ? "\n" : ""));
                    f.Write(body);
                    f.Flush();
                    Push(Value.OfRec(Prelude.Ok, new[] { Value.OfNum(body.Length) }));
                }
                catch (Exception e) when (e is not ShoddyError)
                {
                    PushErrAt($"CANNOT WRITE '{appendAsked}' ({WriteWhy(e, path)})");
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
                string? path = PopPathOr(line, w, out _, out _);
                if (path is null) { PushBool(false); return true; }
                try
                {
                    using var f = new FileStream(path, FileMode.Create, FileAccess.Write);
                    f.Write(Text.Utf8.GetBytes(s));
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
                string? probe = PopPathOr(line, w, out _, out _);
                PushBool(probe != null && File.Exists(probe));
                return true;
            }
            case "DELETEFILE":                  // ( path -- )
            {
                string path = PopPath(line, w, out string asked);
                try
                {
                    if (!File.Exists(path)) throw new IOException();
                    File.Delete(path);
                }
                catch (Exception e) when (e is not ShoddyError)
                {
                    throw Die(line, $"DELETEFILE: cannot delete '{asked}'");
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
                string? path = PopPathOr(line, w, out _, out _);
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
             * 1-based bytes, GET/PUT advance. NUMBER = 8-byte little-endian
             * double (BYTESOFNUM), BOOLEAN = 1 byte, strings = fixed zero-padded fields. */
            case "BOPEN":                       // ( path -- handle )
            {
                string path = PopPath(line, w, out string asked);
                if (IsOpen(path)) throw Die(line, $"BOPEN: '{asked}' is already open");
                int slot = Array.IndexOf(files, null);
                if (slot < 0) throw Die(line, "BOPEN: too many open files");
                try
                {
                    files[slot] = OpenBinary(path, FileMode.OpenOrCreate);
                }
                catch (Exception e) when (e is not ShoddyError)
                {
                    throw Die(line, $"BOPEN: cannot open '{asked}'");
                }
                filePaths[slot] = Path.GetFullPath(path);
                PushNum(Issue(HandleKind.File, slot));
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
                string? path = PopPathOr(line, w, out string openAsked, out string openWhy);
                if (path is null)
                {
                    Push(Value.OfRec(Prelude.Err, new[]
                    {
                        Value.OfStr($"CANNOT OPEN '{openAsked}' ({openWhy})"),
                        Value.OfNum(0),
                    }));
                    return true;
                }
                if (IsOpen(path)) { PushErrAt($"CANNOT OPEN '{openAsked}' (ALREADY OPEN)"); return true; }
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
                    // A path this program already has open was refused
                    // above, the same on every platform. FileShare.None
                    // keeps another process out where the system can.
                    files[slot] = OpenBinary(path, FileMode.Open);
                }
                catch (Exception e) when (e is not ShoddyError)
                {
                    Push(Value.OfRec(Prelude.Err, new[]
                    {
                        Value.OfStr($"CANNOT OPEN '{openAsked}' ({ReadWhy(e, path)})"),
                        Value.OfNum(0),
                    }));
                    return true;
                }
                filePaths[slot] = Path.GetFullPath(path);
                Push(Value.OfRec(Prelude.Ok, new[] { Value.OfNum(Issue(HandleKind.File, slot)) }));
                return true;
            }
            case "BCLOSE":                      // ( h -- )
            {
                double h = PopNum(line, w);
                int slot = SlotOf(h, HandleKind.File, line, w);
                FileStream f = files[slot]!;
                files[slot] = null;
                filePaths[slot] = null;
                Retire((int)h);
                try { f.Dispose(); }
                catch (IOException) { throw Die(line, "BCLOSE: the system refused the write"); }
                return true;
            }
            case "SEEK":                        // ( h pos -- ), 1-based bytes
            {
                double pos = WholeArg(PopNum(line, w), line, w);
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
            case "PUTSTR":                      // ( h s len -- ), fixed field
            {
                int len = PopInt(line, w);
                string s = PopStr(line, w);
                FileStream f = BinWritable(PopNum(line, w), line, w);
                if (len < 1) throw Die(line, "PUTSTR: field length must be at least 1");
                byte[] sb = Text.Utf8.GetBytes(s);
                if (sb.Length > len)
                    throw Die(line, $"PUTSTR: string of {sb.Length} bytes exceeds the {len}-byte field");
                var field = new byte[len];
                sb.CopyTo(field, 0);
                try { f.Write(field); f.Flush(); }
                catch (IOException) { throw Die(line, "PUTSTR: the system refused the write"); }
                return true;
            }
            case "GETSTR":                      // ( h len -- s ), strips padding
            {
                int len = PopInt(line, w);
                FileStream f = BinHandle(PopNum(line, w), line, w);
                if (len < 1) throw Die(line, "GETSTR: field length must be at least 1");
                var buf = new byte[len];
                int got;
                try { got = f.ReadAtLeast(buf, len, false); }
                catch (IOException) { throw Die(line, "GETSTR: the system refused the read"); }
                if (got != len) throw Die(line, "GETSTR: read past end of file");
                // Only the padding PUTSTR wrote is taken off: the zero bytes
                // at the end. A NUL before other characters is kept.
                int end = len;
                while (end > 0 && buf[end - 1] == 0) end--;
                PushStr(Text.Decode(buf.AsSpan(0, end)) ?? throw Die(line, "GETSTR: the field is not valid UTF-8"));
                return true;
            }
            /* ---- TCP/IP sockets ----------------------------------------
             * Handles are NUMBERs, like file handles, and each knows its
             * kind: a listener or a connection. Text crosses as UTF-8, and
             * a receive keeps the bytes of a character that has not all
             * arrived until the rest come; the Bytes words carry raw bytes.
             * Every readiness op on a plain socket is NON-BLOCKING: TCPRECV
             * yields "" when no data has arrived, TCPACCEPT yields 0 when
             * no client is waiting, so a program polls (optionally around
             * Sleep) and never freezes a scribbler window or a debug
             * session. TCPRECV returns "" for both "nothing yet" and "peer
             * closed"; TCPEOF tells them apart, and TRYTCPRECV answers Err
             * for the second. The whole family is gated behind --allow-net. */
            case "TCPCONNECT":                  // ( host port -- h )
            {
                RequireNet(line, w);
                int port = PopInt(line, w);
                string host = PopStr(line, w);
                int slot = SockSlot(line, w);
                Socket sk = new(SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    // Bounded handshake: a dead host must not hang the run.
                    if (!sk.ConnectAsync(host, port).Wait(connectTimeoutMs))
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
                PushNum(Issue(HandleKind.Connection, slot));
                return true;
            }
            case "NETALLOWED":                  // ( -- bool )
                // Whether the network capability is on, ASKED rather than
                // discovered by dying. Every plain TCP word begins with
                // RequireNet, which aborts, and the Try words answer Err
                // with NET IS NOT GRANTED. Without this a bridged word could
                // not tell "no network" from "no answer" before it tried,
                // and a seed may not end the run. It is
                // deliberately NOT gated itself: the question has to stay
                // askable when the answer is no.
                PushBool(netOK);
                return true;
            case "TRYTCPCONNECT":               // ( host port -- Result )
            {
                // TCPCONNECT with every failure REPORTED rather than fatal.
                // The reasons are a closed set of Shoddy's own, never the
                // platform's socket text, for the reason TryReadFile's are.
                //
                // The handle it carries is still a handle, and R3.5(b) still
                // keeps it off a session's stack. This exists so a WORD can
                // connect, ask and close inside its own body, which is what
                // a request/response bridge needs and all it needs.
                int cport = PopInt(line, w);
                string chost = PopStr(line, w);
                if (!netOK)
                {
                    PushConnErr(chost, cport, Grants.Reason("net"));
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
                    if (!csk.ConnectAsync(chost, cport).Wait(connectTimeoutMs))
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
                    PushConnErr(chost, cport, NetWhy(e));
                    return true;
                }
                socks[cslot] = csk;
                Push(Value.OfRec(Prelude.Ok, new[] { Value.OfNum(Issue(HandleKind.Connection, cslot)) }));
                return true;
            }
            case "TRYTCPREQUEST":               // ( host port secure msg -- Result )
            {
                // THE WHOLE CONVERSATION, GUARDED, AS ONE WORD: connect,
                // optionally secure, send, read to end of reply, close.
                // Ok(reply) or Err(why, 0), and no socket is ever visible.
                //
                // WHY A WHOLE OPERATION RATHER THAN GUARDED PARTS. The
                // request/response shape needs five steps, so a bridge
                // built from guarded pieces would be a socket that has to
                // be closed on each of a dozen error paths, and a leak on
                // the one that was missed. Doing it here means the socket
                // cannot outlive the word: every exit runs through the
                // same close.
                //
                // IT CANNOT HANG. One deadline covers the whole
                // conversation, and each step gets what is left of it, so
                // a peer that sends part of a reply and then nothing ends
                // at the deadline with TIMED OUT. A reply is never Ok in
                // part, and one larger than NetCap is TOO LARGE.
                string msg = PopStr(line, w);
                bool secure = PopBool(line, w);
                int rport = PopInt(line, w);
                string rhost = PopStr(line, w);
                if (!netOK)
                {
                    PushConnErr(rhost, rport, Grants.Reason("net"));
                    return true;
                }
                long deadline = Environment.TickCount64 + netDeadlineMs;
                int Left() => (int)Math.Max(1, deadline - Environment.TickCount64);
                Socket rsk = new(SocketType.Stream, ProtocolType.Tcp);
                SslStream? rss = null;
                try
                {
                    if (!rsk.ConnectAsync(rhost, rport).Wait(Left()))
                    {
                        PushConnErr(rhost, rport, "TIMED OUT");
                        return true;
                    }
                    if (secure)
                    {
                        rss = new SslStream(new NetworkStream(rsk, ownsSocket: false), false,
                            (sender, cert, chain, errors) => CertificateOk(cert, errors));
                        if (!rss.AuthenticateAsClientAsync(rhost).Wait(Left()))
                        {
                            PushConnErr(rhost, rport, "TLS HANDSHAKE TIMED OUT");
                            return true;
                        }
                    }
                    byte[] outb = Text.Utf8.GetBytes(msg);
                    rsk.SendTimeout = Left();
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
                    var buf = new byte[65536];
                    while (true)
                    {
                        if (Environment.TickCount64 >= deadline)
                        {
                            PushConnErr(rhost, rport, "TIMED OUT");
                            return true;
                        }
                        rsk.ReceiveTimeout = Left();
                        int n = rss != null ? rss.Read(buf, 0, buf.Length)
                                            : rsk.Receive(buf, 0, buf.Length, SocketFlags.None);
                        if (n <= 0) break;
                        got.Write(buf, 0, n);
                        if (got.Length > NetCap)
                        {
                            PushConnErr(rhost, rport, "TOO LARGE");
                            return true;
                        }
                    }
                    string? reply = Text.Decode(got.GetBuffer().AsSpan(0, (int)got.Length));
                    if (reply == null) PushConnErr(rhost, rport, "NOT VALID UTF-8");
                    else Push(Value.OfRec(Prelude.Ok, new[] { Value.OfStr(reply) }));
                }
                catch (Exception e) when (e is not ShoddyError)
                {
                    PushConnErr(rhost, rport, NetWhy(e));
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
                int port = PopInt(line, w);
                string host = PopStr(line, w);
                int slot = SockSlot(line, w);
                if (!IPAddress.TryParse(host, out IPAddress? ip))
                    throw Die(line, $"TCPLISTEN: '{host}' is not an IP address (try \"127.0.0.1\")");
                // The address of every interface, 0.0.0.0 or ::, listens on
                // IPv4 and IPv6 both, through one dual-mode socket, or on
                // IPv4 alone where the system has no IPv6.
                bool any = ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any);
                Socket sk = (any ? OpenListener(IPAddress.IPv6Any, port, true) : OpenListener(ip, port, false))
                            ?? (any ? OpenListener(IPAddress.Any, port, false) : null)
                            ?? throw Die(line, $"TCPLISTEN: cannot bind {host}:{port}");
                socks[slot] = sk;
                PushNum(Issue(HandleKind.Listener, slot));
                return true;
            }
            case "TCPACCEPT":                   // ( h -- connH ), 0 when none pending
            {
                RequireNet(line, w);
                Socket srv = socks[SlotOf(PopNum(line, w), HandleKind.Listener, line, w)]!;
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
                PushNum(Issue(HandleKind.Connection, slot));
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
                int kh = PopInt(line, w);
                int k = SlotOf(kh, HandleKind.Connection, line, w);
                Socket sk = socks[k]!;
                if (tls[k] != null) throw Die(line, "TCPSECURE: already secured");
                SslStream? ss = null;
                try
                {
                    sk.Blocking = true;         // SslStream cannot drive a non-blocking socket
                    ss = new SslStream(new NetworkStream(sk, ownsSocket: false), false,
                        (sender, cert, chain, errors) => CertificateOk(cert, errors));
                    if (!ss.AuthenticateAsClientAsync(host).Wait(TlsHandshakeTimeoutMs))
                        throw new TimeoutException("handshake timed out");
                    ss.ReadTimeout = tlsReadTimeoutMs;
                }
                catch (Exception e) when (e is not ShoddyError)
                {
                    // A connection whose handshake failed has no useful
                    // half-open state to offer a language with no catchable
                    // errors, so the handle dies with it.
                    ss?.Dispose();
                    sk.Dispose();
                    socks[k] = null;
                    tls[k] = null;
                    tlsEof[k] = false;
                    partial[k] = null;
                    Retire(kh);
                    throw Die(line, $"TCPSECURE: handshake with '{host}' failed ({NetWhy(e)})");
                }
                tls[k] = ss;
                tlsEof[k] = false;
                return true;
            }
            case "TCPSEND":                     // ( h s -- )
            {
                // The string word. TCPSENDBYTES, in BytesBuiltin, is the
                // same send for a Bytes value; SendAll is the shared half.
                RequireNet(line, w);
                string s = PopStr(line, w);
                int sh = PopInt(line, w);
                SendAll(sh, Text.Utf8.GetBytes(s), line, w);
                return true;
            }
            case "TRYTCPSEND":                  // ( h s -- Result )
            {
                // TCPSEND with a failure of the connection reported:
                // Ok(bytes sent) or Err(why, 0). A handle that is closed or
                // of the wrong kind is a mistake in the program and stops.
                string s = PopStr(line, w);
                int sh = PopInt(line, w);
                if (!netOK)
                {
                    PushErrAt($"CANNOT SEND ({Grants.Reason("net")})");
                    return true;
                }
                byte[] data = Text.Utf8.GetBytes(s);
                string? why = SendCore(sh, data, line, w);
                if (why != null) PushErrAt($"CANNOT SEND ({why})");
                else Push(Value.OfRec(Prelude.Ok, new[] { Value.OfNum(data.Length) }));
                return true;
            }
            case "TCPRECV":                     // ( h max -- s ), "" when nothing pending
            {
                // The string word. TCPRECVBYTES, in BytesBuiltin, is the
                // same read giving Bytes; RecvCore is the shared half.
                RequireNet(line, w);
                int max = PopInt(line, w);
                int rh = SlotOf(PopInt(line, w), HandleKind.Connection, line, w);
                CountOf(max, line, w);
                string? why = RecvText(rh, max, out string text, out bool _);
                if (why != null) throw Die(line, NetSaid(w, why, "secure read timed out"));
                PushStr(text);
                return true;
            }
            case "TRYTCPRECV":                  // ( h max -- Result )
            {
                // TCPRECV with a failure of the connection reported:
                // Ok(text), Ok("") when nothing has arrived, or Err(why, 0).
                // A peer that has closed is an Err too, so a guarded loop
                // needs no TCPEOF. A handle that is closed or of the wrong
                // kind, and a count out of range, are mistakes in the
                // program and stop it.
                int max = PopInt(line, w);
                int hd = PopInt(line, w);
                if (!netOK)
                {
                    PushErrAt($"CANNOT RECEIVE ({Grants.Reason("net")})");
                    return true;
                }
                int rh = SlotOf(hd, HandleKind.Connection, line, w);
                CountOf(max, line, w);
                string? why = RecvText(rh, max, out string text, out bool closed);
                if (why == null && closed) why = "CLOSED BY THE PEER";
                if (why != null) PushErrAt($"CANNOT RECEIVE ({why})");
                else Push(Value.OfRec(Prelude.Ok, new[] { Value.OfStr(text) }));
                return true;
            }
            case "TCPEOF":                      // ( h -- bool ), has the peer closed?
            {
                RequireNet(line, w);
                int eh = SlotOf(PopInt(line, w), HandleKind.Connection, line, w);
                Socket sk = socks[eh]!;
                if (tls[eh] != null)
                {
                    // Poll cannot see through the records, so the flag a
                    // zero-length secure read left behind is the only truth.
                    PushBool(tlsEof[eh]);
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
                int ph = SockSlotOf(PopInt(line, w), line, w);
                Socket sk = socks[ph]!;
                // It cannot answer honestly on a secured handle, so it
                // refuses rather than lies. Read the socket instead: a
                // secured TCPRECV blocks until there is an answer.
                if (tls[ph] != null)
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
                Socket sk = socks[SlotOf(PopNum(line, w), HandleKind.Connection, line, w)]!;
                string who;
                // A client that reached a dual-mode listener over IPv4 is
                // shown by its IPv4 address.
                try
                {
                    who = sk.RemoteEndPoint is IPEndPoint ep
                        ? (ep.Address.IsIPv4MappedToIPv6 ? new IPEndPoint(ep.Address.MapToIPv4(), ep.Port) : ep).ToString()
                        : "";
                }
                catch (SocketException) { who = ""; }
                PushStr(who);
                return true;
            }
            case "TCPCLOSE":                    // ( h -- )
            {
                RequireNet(line, w);
                int kh = PopInt(line, w);
                int k = SockSlotOf(kh, line, w);
                Socket sk = socks[k]!;
                // The stream first: disposing it sends the TLS close-notify
                // the peer is entitled to before the socket goes away.
                if (tls[k] is SslStream sec)
                {
                    try { sec.Dispose(); } catch (Exception e) when (e is not ShoddyError) { }
                    tls[k] = null;
                }
                tlsEof[k] = false;
                partial[k] = null;
                try { sk.Shutdown(SocketShutdown.Both); } catch (SocketException) { }
                sk.Dispose();
                socks[k] = null;
                Retire(kh);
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
                PushStr(LineOfInput(line, w) ?? "");
                return true;
            }
            case "INPUTLINE":                   // ( prompt -- InputText )
            {
                // Like INPUT, but says whether the read hit end of stream.
                // INPUT collapses EOF and a blank line into "", so a program
                // reading a redirected script can either reprompt on a blank
                // line or terminate at EOF, never both. The answer is the
                // language's own InputText record, InEnded and InText, so that
                // every call has a type the checker knows.
                if (ReferenceEquals(In, Console.In) && !Console.IsInputRedirected
                    && Volatile.Read(ref ScribblerRegistry.OpenCount) > 0)
                    throw Die(line, "InputLine: cannot read the console while a scribbler window is open" +
                                    ". Read keystrokes with ScribblerWait or ScribblerPoll.");
                O.Write(PopStr(line, w));
                O.Flush();
                string? got = LineOfInput(line, w);
                Push(Value.OfRec(Prelude.InputText, new[]
                {
                    Value.OfBool(got == null),
                    Value.OfStr(got ?? ""),
                }));
                return true;
            }
            case "INKEY":                       // ( -- s ) one key, "" if none
            {
                // Never waits and never echoes: "" when no key is ready,
                // so a game loop can poll it between frames. Every source
                // gives the values of the spec's key table through one
                // decoder (Keys.cs): arrows and F1-F4 as their VT100
                // application-mode sequences, which vt100.shoddy's EvalKey
                // classifies, a key the table lacks as one unknown value,
                // and Chr(4) at the end of the input, every time.
                if (LiveConsole && Volatile.Read(ref ScribblerRegistry.OpenCount) > 0)
                    throw Die(line, "InKey: cannot read the console while a scribbler window is open" +
                                    ". Read keystrokes with ScribblerWait or ScribblerPoll.");
                keys ??= new KeyReader(LiveConsole ? null : In);
                try { PushStr(keys.NextKey()); }
                catch (DecoderFallbackException) { throw Die(line, $"{w}: the input is not valid UTF-8 text"); }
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
                CallQuot(PopFunc(line, w), line);
                return true;
            case "IFTE":
            {
                Value fe = PopFunc(line, w), te = PopFunc(line, w);
                bool c = PopBool(line, w);
                CallQuot(c ? te : fe, line);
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
                    CallQuot(f, line);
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
                    CallQuot(f, line);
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
                    CallQuot(f, line);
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
                    CallQuot(f, line);
                }
                return true;
            }
            case "TIMES":
            {
                Value f = PopFunc(line, w);
                int n = CountArg(PopNum(line, w), line, w);
                for (int k = 0; k < n; k++)
                    CallQuot(f, line);
                return true;
            }
            case "RANGE":                       // ( a b -- [a..b] )
            {
                // Every item must be a Number that counts exactly, and the
                // list must fit: past 2 ^ 53 adding 1 changes nothing, so the
                // walk would never end.
                double b = PopNum(line, w), a = PopNum(line, w);
                const double Exact = 9007199254740992.0;   // 2 ^ 53
                if (Math.Abs(a) > Exact || Math.Abs(b) > Exact) throw TooLarge(line, w);
                double count = b < a ? 0 : Math.Floor(b - a) + 1;
                if (count > Array.MaxLength) throw TooLarge(line, w);
                Cell c = Cell.Empty;
                try
                {
                    for (double x = a + (count - 1); x >= a && count > 0; x -= 1)
                        c = new Cell(QItem.OfValue(Value.OfNum(x)), c);
                }
                catch (OutOfMemoryException) { throw TooLarge(line, w); }
                Push(Value.OfList(c));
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
                else Array.Sort(vals, (a, b) => Text.Compare(a.Str!, b.Str!));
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
                int k = PopInt(line, w);
                Value l = PopSeq(line, w);
                if (k < 1 || k > SeqLen(l))
                    throw Die(line, $"NTH: index {k} out of range 1..{SeqLen(l)}");
                Push(SeqItem(l, k - 1, line, w));
                return true;
            }
            case "SETNTH":                      // ( seq k v -- seq' ), functional
            {
                Value nv = Pop(line);
                int k = PopInt(line, w);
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
                double nd = WholeArg(PopNum(line, w), line, w);
                if (nd < 0) throw Die(line, "DIM: negative size");
                if (nd > Array.MaxLength) throw TooLarge(line, w);
                int n = (int)nd;
                Value[] res;
                try { res = new Value[n]; }
                catch (OutOfMemoryException) { throw TooLarge(line, w); }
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
                int n = CountArg(PopNum(line, w), line, w);
                Value l = PopListVal(line, w);
                Push(Value.OfList(l.List!.Take(n)));
                return true;
            }
            case "DROPN":                       // ( xs n -- ys ), xs after its first n; empty past the end
            {
                int n = CountArg(PopNum(line, w), line, w);
                Value l = PopListVal(line, w);
                Push(Value.OfList(l.List!.Drop(n)));
                return true;
            }
            case "DROPAT":                      // ( xs k -- ys ), xs without its k-th item, 1-based
            {
                int k = PopInt(line, w);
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
                    CallQuot(f, line);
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
                int n = CountArg(PopNum(line, w), line, w);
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
            case "CLOCK":                       // ( -- arr ) local wall clock, 7 fields
            case "CLOCKUTC":                    // ( -- arr ) the same, in UTC
            {
                DateTime t = w == "CLOCK" ? DateTime.Now : DateTime.UtcNow;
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
                int hgt = PopInt(line, w), wid = PopInt(line, w);
                Func<int, int, ScribblerHandle>? create = ScribblerRegistry.CreateScribbler;
                if (create == null)
                    throw Die(line, "ScribblerOpen: this host has no window. Run scribbler programs with `mill run`");
                if (WindowSizeFault(wid, hgt, false) is { } fault)
                    throw Die(line, $"ScribblerOpen: {fault}");
                int slot = FreeScribSlot();
                if (slot < 0)
                    throw Die(line, $"ScribblerOpen: all {ScribblerHandle.MaxOpen} windows are open. Close one before opening another");
                ScribblerHandle h = MakeWindow(create, wid, hgt)
                    ?? throw Die(line, "ScribblerOpen: there is no display to open a window on");
                Value made = Value.OfScribbler(h);
                scribs[slot] = made;
                Push(made);
                return true;
            }
            case "TRYSCRIBBLEROPEN":            // ( width height -- Result )
            {
                // SCRIBBLEROPEN with its stops reported rather than fatal,
                // each with its own reason, and answering a SLOT NUMBER
                // instead of the scribbler itself.
                //
                // The slot is the whole point. A SCRIBBLER is its own Value
                // kind, so a reckoner seed cannot keep one in the named
                // resource table the way it keeps a file handle; it can keep
                // an integer. SCRIBBLEROF turns the integer back into the
                // window and SCRIBBLERSHUT lets it go, so the seed holds a
                // number and the ordinary drawing words do the work.
                //
                // A missing display is reported too. Any other failure to
                // make the window is left to throw: it is marshalled to the
                // main thread and rethrown here, and it is a broken window
                // system rather than anything a caller could choose.
                int shgt = PopInt(line, w), swid = PopInt(line, w);
                if (!grants.Has("scribbler"))
                {
                    PushErrAt($"CANNOT OPEN A WINDOW ({Grants.Reason("scribbler")})");
                    return true;
                }
                Func<int, int, ScribblerHandle>? make = ScribblerRegistry.CreateScribbler;
                if (make == null)
                {
                    PushErrAt("CANNOT OPEN A WINDOW. THIS HOST HAS NO WINDOW, SO RUN THE PROGRAM WITH `mill run`");
                    return true;
                }
                if (WindowSizeFault(swid, shgt, true) is { } sfault)
                {
                    PushErrAt($"CANNOT OPEN A WINDOW ({sfault})");
                    return true;
                }
                int sslot = FreeScribSlot();
                if (sslot < 0)
                {
                    PushErrAt($"CANNOT OPEN A WINDOW (ALL {ScribblerHandle.MaxOpen} WINDOWS ARE OPEN)");
                    return true;
                }
                ScribblerHandle? sh = MakeWindow(make, swid, shgt);
                if (sh == null)
                {
                    PushErrAt("CANNOT OPEN A WINDOW (THERE IS NO DISPLAY)");
                    return true;
                }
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
                // Close the window a slot names and free the slot: the same
                // close as SCRIBBLERCLOSE, so the window leaves the screen
                // and a waiter wakes. Answers a Boolean because it is what a
                // resource closer answers, and False for a slot that was
                // already let go, by this word or by the user — closing
                // twice is the ordinary shape of a double CLOSE and must not
                // end the session.
                int k = PopInt(line, w);
                if (k < 1 || k > scribs.Length || scribs[k - 1] == null)
                {
                    PushBool(false);
                    return true;
                }
                ScribblerHandle done = scribs[k - 1]!.Scribbler!;
                scribs[k - 1] = null;
                bool wasOpen = !done.Closed;
                done.CloseByProgram();
                PushBool(wasOpen);
                return true;
            }
            case "SCRIBBLERPIXEL":              // ( scribbler x y r g b -- scribbler )
            {
                byte b = PopChannel(line, w), g = PopChannel(line, w), r = PopChannel(line, w);
                int y = PopInt(line, w), x = PopInt(line, w);
                Value v = PopScrib(line, w);
                v.Scribbler!.SetPixelClamped(x, y, r, g, b);
                Push(v);
                return true;
            }
            case "SCRIBBLERFILL":               // ( scribbler r g b -- scribbler )
            {
                byte b = PopChannel(line, w), g = PopChannel(line, w), r = PopChannel(line, w);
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
                byte b = PopChannel(line, w), g = PopChannel(line, w), r = PopChannel(line, w);
                int scale = PopInt(line, w);
                int y = PopInt(line, w), x = PopInt(line, w);
                Value v = PopScrib(line, w);
                Font8x8.DrawText(v.Scribbler!, text, x, y, scale, r, g, b);
                Push(v);
                return true;
            }
            case "SCRIBBLERGETPIXEL":           // ( scribbler x y -- arr ) r,g,b; OOB reads 0,0,0
            {
                int y = PopInt(line, w), x = PopInt(line, w);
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
                // The host is handed a copy: the frame it shows is the
                // picture as it was at this blit, whole, however the
                // program draws on before the host gets to it.
                Value v = PopScrib(line, w);
                ScribblerHandle h = v.Scribbler!;
                h.OnBlit?.Invoke((byte[])h.Pixels.Clone(), h.Width, h.Height);   // headless: no-op
                Push(v);
                return true;
            }
            case "SCRIBBLERCLOSE":              // ( scribbler -- scribbler ) idempotent
            {
                Value v = PopScrib(line, w);
                v.Scribbler!.CloseByProgram();  // exactly once, against window teardown too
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
                string path = PopPath(line, w, out string asked);
                Value v = PopScrib(line, w);
                ScribblerHandle h = v.Scribbler!;
                try
                {
                    Png.Write(path, h.Pixels, h.Width, h.Height);
                }
                catch (Exception e) when (e is not ShoddyError)
                {
                    throw Die(line, $"ScribblerSave: cannot write '{asked}'");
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
                int py = PopInt(line, w), px = PopInt(line, w);
                Value v = PopScrib(line, w);
                v.Scribbler!.PlaceX = px;
                v.Scribbler.PlaceY = py;
                v.Scribbler.OnPlace?.Invoke(px, py);
                Push(v);
                return true;
            }
            case "SCRIBBLERPOLL":               // ( scribbler -- ScribblerRaw ) kind 0 = queue empty
            {
                ScribblerHandle h = PopScrib(line, w).Scribbler!;
                Push(EventRecord(h.TryTake(out ScribblerEvent ev) ? ev : null));
                return true;
            }
            case "SCRIBBLERWAIT":               // ( scribbler -- ScribblerRaw ) zero CPU while waiting
            {
                ScribblerHandle h = PopScrib(line, w).Scribbler!;
                while (true)
                {
                    if (h.TryTake(out ScribblerEvent ev)) { Push(EventRecord(ev)); return true; }
                    if (h.Closed)               // teardown wake with an empty queue
                    {
                        Push(EventRecord(new ScribblerEvent
                        {
                            Type = ScribblerEvent.Kind.Quit, At = Ticker.Now,
                        }));
                        return true;
                    }
                    if (h.OnBlit == null)       // headless: nothing will ever wake it
                        throw Die(line, "ScribblerWait: this scribbler has no window, so nothing could end the wait");
                    if (h.Hidden && h.IntervalMs == 0)
                        throw Die(line, "ScribblerWait: the window is hidden by --no-window and no timer is set, so no event can arrive");
                    h.Signal.Wait();
                }
            }
            case "SCRIBBLERSETINTERVAL":        // ( scribbler ms -- scribbler ) 0 = off
            {
                // Milliseconds take a fraction. The timer counts whole
                // milliseconds, so the interval is the nearest one, and
                // never under 1: a rate too fast to keep is ticks 1 ms
                // apart, not ticks turned off.
                double msd = PopNum(line, w);
                if (msd < 0)
                    throw Die(line, $"ScribblerSetInterval: the interval must be 0 or more, got {Format.Num(msd)}");
                int ms = msd == 0 ? 0 : msd >= int.MaxValue ? int.MaxValue : Math.Max(1, (int)Math.Round(msd));
                Value v = PopScrib(line, w);
                if (!v.Scribbler!.Canvas) v.Scribbler.IntervalMs = ms;
                v.Scribbler.OnSetInterval?.Invoke(ms);   // headless: no-op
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
                if (freq < SoundMinHz || freq > SoundMaxHz)
                    throw Die(line, $"Sound: frequency must be from 1 to 20000 Hz, got {Format.Num(freq)}");
                if (ms < 0 || ms > SoundMaxMs)
                    throw Die(line, $"Sound: duration must be from 0 to 300000 ms, got {Format.Num(ms)}");
                if (ms > 0) BuzzerRegistry.Sound?.Invoke(freq, ms);    // 0 ms: legal no-op
                return true;
            }
            case "NOTEON":                      // ( ch freq -- ) hold until NOTEOFF
            {
                double freq = PopNum(line, w);
                int ch = PopBuzzerChannel(line, w, "NoteOn");
                if (freq < SoundMinHz || freq > SoundMaxHz)
                    throw Die(line, $"NoteOn: frequency must be from 1 to 20000 Hz, got {Format.Num(freq)}");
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
                if (freq != 0 && (freq < SoundMinHz || freq > SoundMaxHz))
                    throw Die(line, $"SoundQueue: frequency must be 0 for a rest, or from 1 to 20000 Hz, got {Format.Num(freq)}");
                if (ms < 0 || ms > SoundMaxMs)
                    throw Die(line, $"SoundQueue: duration must be from 0 to 300000 ms, got {Format.Num(ms)}");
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
                if (ms > 0) BuzzerRegistry.Queue?.Invoke(ch, freq, ms);  // 0 ms: nothing queued, a held note goes on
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
            case "BYTESOFTEXT":                 // ( s -- b ), the text as UTF-8
            {
                byte[] enc = Text.Utf8.GetBytes(PopStr(line, w));
                var made = new Blob.Builder(WithinLimit(enc.Length, line, w));
                foreach (byte x in enc) made.Add(x);
                Push(Value.OfBytes(made.Done())); return true;
            }
            case "BYTESTEXT":                   // ( b -- s ), the bytes read as UTF-8
            {
                string? s = Text.Decode(PopBytes(line, w).ToArray());
                if (s == null) throw Die(line, "BYTESTEXT: not valid UTF-8");
                PushStr(s); return true;
            }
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

            case "READBYTES":                   // ( path -- b ) whole file
            {
                string path = PopPath(line, w, out string asked);
                Blob? read;
                long size;
                try { read = ReadBlob(path, out size); }
                catch (Exception e) when (e is not ShoddyError) { throw Die(line, $"{w}: cannot open '{asked}'"); }
                if (read is null)
                    throw Die(line, $"{w}: '{asked}' is {size} bytes, and the limit is {Blob.MaxLength}");
                Push(Value.OfBytes(read));
                return true;
            }
            case "TRYREADBYTES":                // ( path -- Result )
            {
                // READBYTES with the failure reported, in TRYREADFILE's
                // shape and with its phrases: Ok(bytes) or Err(why, 0).
                string? path = PopPathOr(line, w, out string bytesAsked, out string bytesWhy);
                if (path is null)
                {
                    PushErrAt($"CANNOT READ '{bytesAsked}' ({bytesWhy})");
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
                string path = PopPath(line, w, out string asked);
                try
                {
                    using var f = new FileStream(path,
                        w == "WRITEBYTES" ? FileMode.Create : FileMode.Append, FileAccess.Write);
                    b.WriteTo(f);
                }
                catch (Exception e) when (e is not ShoddyError)
                {
                    throw Die(line, $"{w}: cannot open '{asked}'");
                }
                return true;
            }
            case "TRYWRITEBYTES":               // ( path b -- ok )
            {
                Blob b = PopBytes(line, w);
                string? path = PopPathOr(line, w, out _, out _);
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

            // ---- the socket twins ----
            // TCPSEND and TCPRECV for a Bytes value: the same socket, the
            // same stops under the word's own name, and no byte passes
            // through a string on its way to or from the wire.
            case "TCPSENDBYTES":                // ( h b -- )
            {
                RequireNet(line, w);
                Blob b = PopBytes(line, w);
                int sh = PopInt(line, w);
                SendAll(sh, b.ToArray(), line, w);
                return true;
            }
            case "TCPRECVBYTES":                // ( h max -- b ), empty when nothing pending
            {
                RequireNet(line, w);
                int max = PopInt(line, w);
                int rh = SlotOf(PopInt(line, w), HandleKind.Connection, line, w);
                CountOf(max, line, w);
                byte[] buf = RecvCore(rh, max, out int n, out bool _, out string? why);
                if (why != null) throw Die(line, NetSaid(w, why, "secure read timed out"));
                Push(Value.OfBytes(n == 0 ? Blob.Empty : Blob.From(buf.AsSpan(0, n))));
                return true;
            }
            // ---- the handle table: a run of bytes at the position ----
            case "BREAD":                       // ( h n -- b ), exactly n bytes, advancing n
            {
                double n = PopNum(line, w);
                FileStream f = BinHandle(PopNum(line, w), line, w);
                if (!IsWhole(n)) throw Die(line, $"BREAD: byte count {Format.Num(n)} is not a whole number");
                if (n < 1) throw Die(line, "BREAD: byte count must be at least 1");
                if (n > Blob.MaxLength) throw Die(line, $"BREAD: byte count {Format.Num(n)} is outside 1 to {Blob.MaxLength}");
                Blob got;
                try
                {
                    if (f.Length - f.Position < n) throw Die(line, "BREAD: read past end of file");
                    got = Blob.ReadFrom(f, (int)n);
                }
                catch (IOException) { throw Die(line, "BREAD: the system refused the read"); }
                Push(Value.OfBytes(got));
                return true;
            }
            case "BWRITE":                      // ( h b -- ), every byte, advancing by the length
            {
                Blob b = PopBytes(line, w);
                FileStream f = BinWritable(PopNum(line, w), line, w);
                // Flushed at once, so a write the system refuses stops the
                // program here and not at some later word.
                try { b.WriteTo(f); f.Flush(); }
                catch (IOException) { throw Die(line, "BWRITE: the system refused the write"); }
                return true;
            }
            // ---- a Number as eight bytes: the IEEE double, lowest byte first ----
            case "BYTESOFNUM":                  // ( x -- b )
            {
                Span<byte> eight = stackalloc byte[8];
                BinaryPrimitives.WriteDoubleLittleEndian(eight, PopNum(line, w));
                Push(Value.OfBytes(Blob.From(eight)));
                return true;
            }
            case "NUMOFBYTES":                  // ( b -- x )
            {
                Blob b = PopBytes(line, w);
                if (b.Length != 8) throw Die(line, $"NUMOFBYTES: a Number is 8 bytes, got {b.Length}");
                Span<byte> eight = stackalloc byte[8];
                b.CopyTo(0, eight);
                double got = BinaryPrimitives.ReadDoubleLittleEndian(eight);
                if (!double.IsFinite(got))
                    throw Die(line, "NUMOFBYTES: the bytes hold a value that is not a finite number");
                PushNum(got);
                return true;
            }
        }
        return ImageBuiltin(w, line);
    }

    // ---- sockets: the halves the string words and the Bytes words share ----

    /// <summary>The largest count one receive may ask for, and the largest
    /// reply TryTcpRequest takes: 16 MiB.</summary>
    const int NetCap = 16 * 1024 * 1024;

    /// <summary>A receive's byte count: at least 1, and at most NetCap.</summary>
    static void CountOf(int max, int line, string w)
    {
        if (max < 1) throw Die(line, $"{w}: byte count must be at least 1");
        if (max > NetCap) throw Die(line, $"{w}: byte count {max} is above the limit of {NetCap}");
    }

    /// <summary>Every byte of data to a connection, secured or plain. The
    /// answer is null when all were sent, or the reason they were not, from
    /// the closed set NetWhy gives. TCPSEND, TCPSENDBYTES and TRYTCPSEND
    /// differ only in where the bytes came from and what they make of a
    /// failure.</summary>
    string? SendCore(int shandle, byte[] data, int line, string w)
    {
        int sh = SlotOf(shandle, HandleKind.Connection, line, w);
        Socket sk = socks[sh]!;
        try
        {
            if (tls[sh] is SslStream sec)
            {
                // Blocking, and naturally bounded by TCP itself.
                sec.Write(data, 0, data.Length);
                sec.Flush();
                return null;
            }
            int sent = 0;
            while (sent < data.Length)
            {
                int n = sk.Send(data, sent, data.Length - sent, SocketFlags.None, out SocketError err);
                if (n > 0) { sent += n; continue; }
                if (err == SocketError.WouldBlock)
                {
                    // Send buffer full: wait (bounded) for it to drain
                    // rather than spin or drop bytes.
                    if (!sk.Poll(SendPollMicros, SelectMode.SelectWrite)) return "TIMED OUT";
                    continue;
                }
                return NetWhyOf(err);
            }
            return null;
        }
        catch (Exception e) when (e is not ShoddyError)
        {
            return NetWhy(e);
        }
    }

    /// <summary>The whole of a send, or a stop that gives the reason.</summary>
    void SendAll(int shandle, byte[] data, int line, string w)
    {
        string? why = SendCore(shandle, data, line, w);
        if (why != null) throw Die(line, NetSaid(w, why, "send timed out"));
    }

    /// <summary>Up to max bytes from the connection in slot rh: first the
    /// bytes a text receive kept back, then what has arrived. n is the
    /// count. Nothing pending on a plain socket gives n = 0; closed is
    /// true when the peer has closed and nothing more came; why is null,
    /// or the reason the read failed. A secured read blocks until data,
    /// the peer closing or the read timeout.</summary>
    byte[] RecvCore(int rh, int max, out int n, out bool closed, out string? why)
    {
        Socket sk = socks[rh]!;
        byte[]? held = partial[rh];
        partial[rh] = null;
        int have = held?.Length ?? 0;
        closed = false;
        why = null;
        var buf = new byte[Math.Max(max, have)];
        held?.CopyTo(buf, 0);
        if (have >= max)
        {
            if (have > max) partial[rh] = held![max..];
            n = max;
            return buf;
        }
        int got = 0;
        try
        {
            if (tls[rh] is SslStream sec)
            {
                got = sec.Read(buf, have, max - have);
                if (got == 0) { tlsEof[rh] = true; closed = true; }
            }
            else
            {
                got = sk.Receive(buf, have, max - have, SocketFlags.None, out SocketError err);
                if (err == SocketError.WouldBlock) got = 0;
                else if (err != SocketError.Success) { got = 0; why = NetWhyOf(err); }
                else if (got == 0) closed = true;
            }
        }
        catch (SocketException e) when (e.SocketErrorCode == SocketError.WouldBlock)
        {
            got = 0;                            // no data available right now
        }
        catch (Exception e) when (e is not ShoddyError)
        {
            got = 0;
            why = NetWhy(e);
        }
        n = have + got;
        return buf;
    }

    /// <summary>A receive as UTF-8 text. The bytes of a character that has
    /// not all arrived are kept for the next receive on the connection, so
    /// a receive may take up to three bytes more than max to finish one.
    /// The answer is null, or the reason: a failure of the read, or NOT
    /// VALID UTF-8, which is also the reason when the peer closes part way
    /// through a character.</summary>
    string? RecvText(int rh, int max, out string text, out bool closed)
    {
        int have = partial[rh]?.Length ?? 0;
        byte[] buf = RecvCore(rh, Math.Max(max, have + 1), out int n, out closed, out string? why);
        text = "";
        if (why != null) return why;
        int whole = Text.WholeChars(buf.AsSpan(0, n));
        if (closed && whole < n) return "NOT VALID UTF-8";
        string? s = Text.Decode(buf.AsSpan(0, whole));
        if (s == null) return "NOT VALID UTF-8";
        if (whole < n) partial[rh] = buf[whole..n];
        closed = closed && n == 0;
        text = s;
        return null;
    }

    /// <summary>Why a network operation failed, as a reason from Shoddy's
    /// closed set, never the platform's socket or TLS text, which varies by
    /// system and by locale. ConnectAsync and AuthenticateAsClientAsync
    /// carry their real fault inside an AggregateException, and a stream
    /// carries a socket's inside an IOException.</summary>
    static string NetWhy(Exception e)
    {
        e = Unwrap(e);
        if (e is AuthenticationException) return "TLS HANDSHAKE FAILED (WRONG HOST NAME, OR AN UNTRUSTED CERTIFICATE)";
        if (e is TimeoutException) return "TIMED OUT";
        if (e is SocketException se) return NetWhyOf(se.SocketErrorCode);
        if (e is IOException io)
            return io.InnerException is SocketException ie
                ? (ie.SocketErrorCode == SocketError.WouldBlock ? "TIMED OUT" : NetWhyOf(ie.SocketErrorCode))
                : "CLOSED BY THE PEER";
        return "UNREACHABLE";
    }

    static string NetWhyOf(SocketError err) => err switch
    {
        SocketError.TimedOut => "TIMED OUT",
        SocketError.ConnectionRefused => "REFUSED",
        SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain => "NO SUCH HOST",
        SocketError.ConnectionReset or SocketError.ConnectionAborted => "RESET BY THE PEER",
        SocketError.Shutdown or SocketError.NotConnected or SocketError.Disconnecting => "CLOSED BY THE PEER",
        SocketError.NetworkUnreachable or SocketError.HostUnreachable
            or SocketError.NetworkDown or SocketError.HostDown => "UNREACHABLE",
        _ => "THE CONNECTION BROKE PART WAY THROUGH",
    };

    /// <summary>The stop a plain socket word gives for a reason.</summary>
    static string NetSaid(string w, string why, string timedOut) => why switch
    {
        "TIMED OUT" => $"{w}: {timedOut}",
        "RESET BY THE PEER" => $"{w}: the connection was reset by the peer",
        "CLOSED BY THE PEER" => $"{w}: the peer closed the connection",
        "NOT VALID UTF-8" => $"{w}: the peer sent bytes that are not valid UTF-8",
        "UNREACHABLE" => $"{w}: the network is unreachable",
        _ => $"{w}: the connection broke part way through",
    };

    /// <summary>A listening socket on the address, or null when it cannot
    /// bind. A dual-mode socket on :: takes IPv4 and IPv6 clients both.</summary>
    static Socket? OpenListener(IPAddress ip, int port, bool dual)
    {
        Socket sk = new(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            if (dual) sk.DualMode = true;
            sk.Bind(new IPEndPoint(ip, port));
            sk.Listen(16);
            sk.Blocking = false;
            return sk;
        }
        catch (Exception)
        {
            sk.Dispose();
            return null;
        }
    }


    // ---- images -------------------------------------------------------
    // The checks the colour and image words share. A side, a position or
    // a colour that is out of range stops the program and is never cut to
    // fit, and each message names the word and the number at fault. They
    // are here and not in Pixmap.cs because the errors gate reads this file
    // alone.

    Pixmap PopImage(int line, string who)
    {
        Value v = Pop(line);
        if (v.T != VType.Image) throw Die(line, $"{who} expects IMAGE, got {Value.TypeName(v.T)}");
        return v.Image!;
    }

    /// <summary>A number as a colour: a whole number from 0 to 4294967295,
    /// red in the highest byte and alpha in the lowest.</summary>
    static uint ColorOf(double d, int line, string w)
    {
        if (!IsWhole(d)) throw Die(line, $"{w}: colour {Format.Num(d)} is not a whole number");
        if (d < 0 || d > uint.MaxValue)
            throw Die(line, $"{w}: colour {Format.Num(d)} is outside 0 to 4294967295");
        return (uint)d;
    }

    /// <summary>A palette: a list or an array of colours, entry 1 the
    /// colour for index 0.</summary>
    uint[] PaletteOf(Value seq, int line, string w)
    {
        var table = new uint[SeqLen(seq)];
        int k = 0;
        foreach (Value v in SeqValues(seq, line, w))
        {
            if (v.T != VType.Num) throw Die(line, $"{w} expects a NUMBER, got {Value.TypeName(v.T)}");
            table[k++] = ColorOf(v.Num, line, w);
        }
        return table;
    }

    /// <summary>One side of an image: a whole number from 1 to 16,384.</summary>
    static int SideOf(double d, string which, int line, string w)
    {
        if (!IsWhole(d)) throw Die(line, $"{w}: {which} {Format.Num(d)} is not a whole number");
        if (d < 1 || d > Pixmap.MaxSide)
            throw Die(line, $"{w}: {which} {Format.Num(d)} is outside 1 to {Pixmap.MaxSide}");
        return (int)d;
    }

    /// <summary>Both sides of an image, the width first, and its pixel
    /// count under the limit, all checked before any memory is asked for.</summary>
    static (int Width, int Height) SizeOf(double width, double height, int line, string w)
    {
        int wd = SideOf(width, "width", line, w), ht = SideOf(height, "height", line, w);
        if ((long)wd * ht > Pixmap.MaxPixels)
            throw Die(line, $"{w}: {wd} by {ht} is {(long)wd * ht} pixels, above the limit of {Pixmap.MaxPixels}");
        return (wd, ht);
    }

    /// <summary>A position in an image, counted from 0: whole, and inside.</summary>
    static (int X, int Y) PositionIn(double x, double y, Pixmap p, int line, string w)
    {
        if (!IsWhole(x) || !IsWhole(y))
            throw Die(line, $"{w}: position ({Format.Num(x)}, {Format.Num(y)}) is not a whole number");
        if (x < 0 || y < 0 || x >= p.Width || y >= p.Height)
            throw Die(line, $"{w}: position ({Format.Num(x)}, {Format.Num(y)}) is outside an image of {p.Width} by {p.Height}");
        return ((int)x, (int)y);
    }

    /// <summary>The one pixel format a Bytes value and an image pass
    /// through: "index", one byte for one index.</summary>
    static void FormatIs(string format, int line, string w)
    {
        if (format != "index")
            throw Die(line, $"{w}: format \"{format}\" is not known; the one format is \"index\"");
    }

    /// <summary>The colour and image words. A colour is a Number that
    /// packs four parts; an image is a value that never changes once made,
    /// full colour or indexed; a canvas is a scribbler with no window.
    ///
    /// THEY HAVE THE THIRD SWITCH, reached when BytesBuiltin knows no such
    /// word, for the reason BytesBuiltin gives: a case out here costs a
    /// program that draws nothing nothing.</summary>
    bool ImageBuiltin(string w, int line)
    {
        switch (w)
        {
            case "COLOR":                       // ( r g b -- c ), alpha 255
            {
                byte b = PopChannel(line, w), g = PopChannel(line, w), r = PopChannel(line, w);
                PushNum(Pixmap.Pack(r, g, b, 255));
                return true;
            }
            case "COLORA":                      // ( r g b a -- c )
            {
                byte a = PopChannel(line, w), b = PopChannel(line, w);
                byte g = PopChannel(line, w), r = PopChannel(line, w);
                PushNum(Pixmap.Pack(r, g, b, a));
                return true;
            }
            case "REDOF": PushNum(ColorOf(PopNum(line, w), line, w) >> 24); return true;
            case "GREENOF": PushNum((ColorOf(PopNum(line, w), line, w) >> 16) & 255); return true;
            case "BLUEOF": PushNum((ColorOf(PopNum(line, w), line, w) >> 8) & 255); return true;
            case "ALPHAOF": PushNum(ColorOf(PopNum(line, w), line, w) & 255); return true;

            case "IMAGENEW":                    // ( w h c -- img ), full colour, every pixel c
            {
                double c = PopNum(line, w), height = PopNum(line, w), width = PopNum(line, w);
                (int wd, int ht) = SizeOf(width, height, line, w);
                Push(Value.OfImage(Pixmap.Filled(wd, ht, ColorOf(c, line, w))));
                return true;
            }
            case "IMAGEOF":                     // ( sc -- img ), the buffer as it stands, alpha 255
            {
                ScribblerHandle h = PopScrib(line, w).Scribbler!;
                Push(Value.OfImage(Pixmap.OfBuffer(h.Width, h.Height, h.Pixels)));
                return true;
            }
            case "IMAGEFROM":                   // ( w h f -- img ), pixel (x, y) is f(x, y)
            {
                Value f = PopFunc(line, w);
                double height = PopNum(line, w), width = PopNum(line, w);
                (int wd, int ht) = SizeOf(width, height, line, w);
                var colors = new uint[wd * ht];
                int k = 0;
                for (int y = 0; y < ht; y++)
                    for (int x = 0; x < wd; x++)
                    {
                        int d0 = Stk.Count;
                        PushNum(x);
                        PushNum(y);
                        CallQuot(f, line);
                        if (Stk.Count != d0 + 1)
                            throw Die(line, "IMAGEFROM: the function must yield exactly one value");
                        Value v = Pop(line);
                        if (v.T != VType.Num) throw Die(line, $"{w} expects a NUMBER, got {Value.TypeName(v.T)}");
                        colors[k++] = ColorOf(v.Num, line, w);
                    }
                Push(Value.OfImage(Pixmap.FromColors(wd, ht, colors)));
                return true;
            }
            case "IMAGEPART":                   // ( img x y w h -- img' ), the same kind
            {
                double height = PopNum(line, w), width = PopNum(line, w), y = PopNum(line, w), x = PopNum(line, w);
                Pixmap p = PopImage(line, w);
                if (!IsWhole(x) || !IsWhole(y))
                    throw Die(line, $"{w}: position ({Format.Num(x)}, {Format.Num(y)}) is not a whole number");
                (int wd, int ht) = SizeOf(width, height, line, w);
                if (x < 0 || y < 0 || x + wd > p.Width || y + ht > p.Height)
                    throw Die(line, $"{w}: a part of {wd} by {ht} at ({Format.Num(x)}, {Format.Num(y)}) runs past the edge of an image of {p.Width} by {p.Height}");
                Push(Value.OfImage(p.Part((int)x, (int)y, wd, ht)));
                return true;
            }
            case "IMAGEFLIP":                   // ( img across down -- img' ), the same kind
            {
                bool down = PopBool(line, w), across = PopBool(line, w);
                Push(Value.OfImage(PopImage(line, w).Flip(across, down)));
                return true;
            }
            case "IMAGECOLORED":                // ( img palette -- img' ), indexed to full colour
            {
                Value pal = PopSeq(line, w);
                Pixmap p = PopImage(line, w);
                if (!p.Indexed)
                    throw Die(line, "IMAGECOLORED: the image is full colour, and this word colours an indexed one");
                Push(Value.OfImage(p.Colored(PaletteOf(pal, line, w))));
                return true;
            }
            case "IMAGEWIDTH": PushNum(PopImage(line, w).Width); return true;
            case "IMAGEHEIGHT": PushNum(PopImage(line, w).Height); return true;
            case "IMAGECOLOR":                  // ( img x y -- c ), the index of an indexed image
            {
                double y = PopNum(line, w), x = PopNum(line, w);
                Pixmap p = PopImage(line, w);
                (int px, int py) = PositionIn(x, y, p, line, w);
                PushNum(p.At(px, py));
                return true;
            }
            case "IMAGEOFBYTES":                // ( b w h format -- img ), indexed, one byte one index
            {
                string format = PopStr(line, w);
                double height = PopNum(line, w), width = PopNum(line, w);
                Blob b = PopBytes(line, w);
                (int wd, int ht) = SizeOf(width, height, line, w);
                FormatIs(format, line, w);
                long need = (long)wd * ht;
                if (b.Length != need)
                    throw Die(line, $"{w}: {b.Length} bytes cannot make an image of {wd} by {ht}, which needs {need}");
                Push(Value.OfImage(Pixmap.FromIndexes(wd, ht, b.ToArray())));
                return true;
            }
            case "IMAGEBYTES":                  // ( img format -- b ), the indexes row by row
            {
                string format = PopStr(line, w);
                Pixmap p = PopImage(line, w);
                FormatIs(format, line, w);
                if (!p.Indexed)
                    throw Die(line, "IMAGEBYTES: the image is full colour, and only an indexed image has bytes");
                Push(Value.OfBytes(Blob.From(p.Indexes)));
                return true;
            }

            case "SCRIBBLERIMAGE":              // ( sc img x y w h -- sc ), full colour, blended by alpha
            {
                double height = PopNum(line, w), width = PopNum(line, w), y = PopNum(line, w), x = PopNum(line, w);
                Pixmap p = PopImage(line, w);
                Value v = PopScrib(line, w);
                if (p.Indexed)
                    throw Die(line, "SCRIBBLERIMAGE: the image is indexed, and this word draws a full-colour one");
                p.DrawInto(v.Scribbler!, x, y, width, height, null);
                Push(v);
                return true;
            }
            case "SCRIBBLERINDEXED":            // ( sc img x y w h palette -- sc ), index i as entry i + 1
            {
                Value pal = PopSeq(line, w);
                double height = PopNum(line, w), width = PopNum(line, w), y = PopNum(line, w), x = PopNum(line, w);
                Pixmap p = PopImage(line, w);
                Value v = PopScrib(line, w);
                if (!p.Indexed)
                    throw Die(line, "SCRIBBLERINDEXED: the image is full colour, and this word draws an indexed one");
                p.DrawInto(v.Scribbler!, x, y, width, height, PaletteOf(pal, line, w));
                Push(v);
                return true;
            }
            case "SCRIBBLERCANVAS":             // ( w h -- sc ), a scribbler with no window, on every host
            {
                // Not counted as an open window: the INPUT guard exists for
                // a console blocked by a window, and a canvas blocks nothing.
                double height = PopNum(line, w), width = PopNum(line, w);
                (int wd, int ht) = SizeOf(width, height, line, w);
                Push(Value.OfScribbler(new ScribblerHandle
                {
                    Width = wd, Height = ht, Pixels = new byte[wd * ht * 4], Canvas = true,
                }));
                return true;
            }
        }
        return false;
    }

    // ---- buzzer bookkeeping ---------------------------------------------

    // Per-channel Ticker instant the queue drains, indexed 1..8. The
    // SOUNDQUEUE cap; NOTEON and SOUNDSTOP reset it (both flush the queue).
    const double BuzzerQueueCapMs = 5 * 60_000;
    // The range of every sound word: a frequency a speaker can voice and
    // the 44.1 kHz synthesis can carry, and a note no longer than the
    // queue cap.
    const double SoundMinHz = 1, SoundMaxHz = 20_000, SoundMaxMs = 5 * 60_000;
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

    /// <summary>The ScribblerRaw record SCRIBBLERPOLL and SCRIBBLERWAIT
    /// return: EvKind, EvX, EvY, EvButton, EvKey, EvChar, EvMods, EvAt.
    /// Null means the queue was empty — EvKind 0 with every field zeroed. Decoding it into
    /// the ScribblerEvent sum type is machines/scribbler.shoddy's job.</summary>
    public static Value EventRecord(ScribblerEvent? e) => Value.OfRec(Prelude.ScribblerRaw, new[]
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
    /// resolve words at weave time. Must match the three switches above:
    /// Builtin, BytesBuiltin, which it falls through to, and ImageBuiltin
    /// after that.</summary>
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
        "BYTESOFTEXT", "BYTESTEXT", "BYTESOFNUM", "NUMOFBYTES",
        "BYTESLOOKUP", "BYTESSPREAD", "BYTESPICK", "BYTESTURN",
        "BYTESAND", "BYTESOR", "BYTESXOR",
        "READBYTES", "TRYREADBYTES", "WRITEBYTES", "TRYWRITEBYTES", "APPENDBYTES",
        "COLOR", "COLORA", "REDOF", "GREENOF", "BLUEOF", "ALPHAOF",
        "IMAGENEW", "IMAGEOF", "IMAGEFROM", "IMAGEPART", "IMAGEFLIP", "IMAGECOLORED",
        "IMAGEWIDTH", "IMAGEHEIGHT", "IMAGECOLOR", "IMAGEOFBYTES", "IMAGEBYTES",
        "PRINT", "WRITE", "READFILE", "TRYREADFILE", "TRYREADLINES", "WRITEFILE", "APPENDFILE",
        "TRYWRITEFILE", "TRYAPPENDFILE", "TRYAPPENDLINE", "FILEEXISTS",
        "DELETEFILE", "TRYDELETEFILE",
        "BOPEN", "TRYBOPEN", "BCLOSE", "SEEK", "BPOS", "BSIZE",
        "BREAD", "BWRITE", "PUTSTR", "GETSTR",
        "TCPCONNECT", "TRYTCPCONNECT", "TRYTCPREQUEST", "TRYTCPSEND", "TRYTCPRECV", "NETALLOWED",
        "TCPLISTEN", "TCPACCEPT", "TCPSEND", "TCPRECV",
        "TCPSENDBYTES", "TCPRECVBYTES",
        "TCPEOF", "TCPPOLL", "TCPPEER", "TCPCLOSE", "TCPSECURE",
        "INPUT", "INPUTLINE", "INKEY", "ARGS",
        "CALL", "IFTE", "MAP", "FILTER", "FOLD", "EACH", "TIMES", "RANGE",
        "LENGTH", "REVERSE", "CONCAT", "SORT",
        "ISEMPTY", "FIRST", "NTH", "SETNTH", "DIM", "TOARRAY", "TOLIST",
        "REST", "PREPEND", "TAKEN", "DROPN", "DROPAT", "ZIPWITH", "SHUFFLE", "SAMPLE",
        "TICKS", "SLEEP", "CLOCK", "CLOCKUTC",
        "SCRIBBLEROPEN", "TRYSCRIBBLEROPEN", "SCRIBBLEROF", "SCRIBBLERSHUT",
        "SCRIBBLERPIXEL", "SCRIBBLERFILL", "SCRIBBLERTEXT",
        "SCRIBBLERGETPIXEL", "SCRIBBLERWIDTH", "SCRIBBLERHEIGHT",
        "SCRIBBLERBLIT", "SCRIBBLERCLOSE", "SCRIBBLERTITLE", "SCRIBBLERPOLL",
        "SCRIBBLERWAIT", "SCRIBBLERSETINTERVAL", "SCRIBBLERSAVE", "SCRIBBLERPLACE",
        "SCRIBBLERIMAGE", "SCRIBBLERINDEXED", "SCRIBBLERCANVAS",
        "SOUND", "NOTEON", "NOTEOFF", "SOUNDQUEUE", "SOUNDQUEUED",
        "SOUNDSTOP", "SOUNDGAIN", "SOUNDWAVE",
    };

    // ---- special functions ----------------------------------------------
    // erf, the regularized lower incomplete gamma P(a,x), and the
    // regularized incomplete beta I_x(a,b) are not in the BCL. These are
    // a Lanczos log-gamma with nine terms (exact for whole numbers up to
    // 23, where the factorial is exact), a power series and modified-Lentz
    // continued fractions. Each method runs until a term changes nothing,
    // and stops the program if that takes more than MaxTerms terms, so no
    // answer that has not converged is ever returned. The stats page lists
    // the arguments tested, and the answers reach 1e-14, relative.

    const int MaxTerms = 100_000;

    static readonly double[] Lanczos =
    {
        0.99999999999980993, 676.5203681218851, -1259.1392167224028,
        771.32342877765313, -176.61502916214059, 12.507343278686905,
        -0.13857109526572012, 9.9843695780195716e-6, 1.5056327351493116e-7,
    };

    /// <summary>ln Γ(x) for x &gt; 0 (Lanczos, g=7, n=9).</summary>
    static double GammLn(double x)
    {
        if (x == Math.Floor(x) && x <= 23)      // (x - 1)! is exact in a double
        {
            double f = 1;
            for (int k = 2; k < x; k++) f *= k;
            return Math.Log(f);
        }
        if (x < 0.5) return GammLn(x + 1) - Math.Log(x);
        x -= 1;
        double s = Lanczos[0];
        for (int i = 1; i < Lanczos.Length; i++) s += Lanczos[i] / (x + i);
        double t = x + 7.5;
        return 0.91893853320467274178 + (x + 0.5) * Math.Log(t) - t + Math.Log(s);   // ln sqrt(2 pi)
    }

    static ShoddyError NotConverged(int line, string w) =>
        Die(line, $"{w}: the method did not converge for these arguments");

    /// <summary>Each method needs on the order of the square root of its
    /// largest parameter in terms. Past MaxTerms squared it cannot settle
    /// within MaxTerms terms, and there the early terms are so close to 1
    /// that the test for a settled answer can pass by accident, so the
    /// call stops before it starts.</summary>
    static void CheckReach(double largest, int line, string w)
    {
        if (largest > (double)MaxTerms * MaxTerms) throw NotConverged(line, w);
    }

    /// <summary>Regularized lower incomplete gamma P(a, x), a &gt; 0, x ≥ 0.
    /// Series for x &lt; a+1, continued fraction for the complement above.</summary>
    static double GammaP(double a, double x, int line, string w)
    {
        if (x == 0) return 0;
        CheckReach(a, line, w);
        double front = Math.Exp(-x + a * Math.Log(x) - GammLn(a));
        if (x < a + 1)                          // series converges fast here
        {
            double ap = a, sum = 1 / a, del = sum;
            for (int k = 0; ; k++)
            {
                if (k == MaxTerms) throw NotConverged(line, w);
                ap += 1;
                del *= x / ap;
                double next = sum + del;
                if (next == sum) break;
                sum = next;
            }
            return Math.Min(1, sum * front);
        }
        else                                    // Lentz continued fraction for Q(a,x)
        {
            double b = x + 1 - a, c = 1 / 1e-300, d = 1 / b, h = d;
            for (int k = 1; ; k++)
            {
                if (k == MaxTerms) throw NotConverged(line, w);
                double an = -k * (k - a);
                b += 2;
                d = an * d + b; if (Math.Abs(d) < 1e-300) d = 1e-300;
                c = b + an / c; if (Math.Abs(c) < 1e-300) c = 1e-300;
                d = 1 / d;
                double del = d * c;
                h *= del;
                if (Math.Abs(del - 1) <= 2.2e-16) break;
            }
            return Math.Max(0, 1 - front * h);
        }
    }

    /// <summary>Continued fraction for the incomplete beta (modified Lentz);
    /// only valid on the fast-converging side, which BetaI arranges.</summary>
    static double BetaCf(double a, double b, double x, int line, string w)
    {
        double qab = a + b, qap = a + 1, qam = a - 1;
        double c = 1, d = 1 - qab * x / qap;
        if (Math.Abs(d) < 1e-300) d = 1e-300;
        d = 1 / d;
        double h = d;
        for (int m = 1; ; m++)
        {
            if (m == MaxTerms) throw NotConverged(line, w);
            double m2 = 2.0 * m;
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
            if (Math.Abs(del - 1) <= 2.2e-16) break;
        }
        return h;
    }

    /// <summary>Regularized incomplete beta I_x(a, b), a,b &gt; 0, x in [0,1].</summary>
    static double BetaI(double a, double b, double x, int line, string w)
    {
        if (x == 0) return 0;
        if (x == 1) return 1;
        CheckReach(Math.Max(a, b), line, w);
        double bt = Math.Exp(GammLn(a + b) - GammLn(a) - GammLn(b)
                             + a * Math.Log(x) + b * Math.Log(1 - x));
        if (x < (a + 1) / (a + b + 2))
            return bt * BetaCf(a, b, x, line, w) / a;
        return 1 - bt * BetaCf(b, a, 1 - x, line, w) / b;    // symmetry: faster side
    }

    /// <summary>The whole string as one number: the form of a source
    /// literal, finite, with spaces and tabs either side, or false. VAL,
    /// ISNUMERIC and VALOR all answer through this, and the lexer reads
    /// the same form, so "IsNumeric(s) is true exactly when Val(s) would
    /// not stop" is one fact. A trailing remainder is a refusal, never a
    /// discard: "1.2.3" is not 1.2.</summary>
    public static bool Strtod(string s, out double v) => Format.ReadPadded(s, out v);
}
