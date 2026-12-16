// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Shoddy.Runtime;
using Xunit;

namespace Shoddy.Tests.Conformance;

/// <summary>
/// F02 story S9, network failures with true reasons: the engine tests. A
/// criterion here needs a peer the test controls: one that resets, falls
/// silent, sends too much, sends bytes that are not UTF-8 or splits a
/// character. Each test drives the engine's words directly with the
/// network on, and a peer on a thread of its own. The cases in
/// conformance/s09/ prove the rest.
/// </summary>
public class S09Tests
{
    // ---- the engine ----------------------------------------------------

    static void Set(Engine rt, string field, object value) =>
        typeof(Engine).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(rt, value);

    /// <summary>An engine with the network on, as --allow-net gives, that
    /// trusts the tests' own root certificate.</summary>
    static Engine Net() => new(TextWriter.Null, grants: TestCertificate.NetGrants());

    static void PushAll(Engine rt, object[] args)
    {
        foreach (object a in args)
        {
            switch (a)
            {
                case string s: rt.PushStr(s); break;
                case bool b: rt.PushBool(b); break;
                case int i: rt.PushNum(i); break;
                case double d: rt.PushNum(d); break;
                default: throw new ArgumentException(a.GetType().Name);
            }
        }
    }

    static Value Get(Engine rt, string word, params object[] args)
    {
        PushAll(rt, args);
        rt.Builtin(word, 1);
        return rt.Pop(1);
    }

    static void Do(Engine rt, string word, params object[] args)
    {
        PushAll(rt, args);
        rt.Builtin(word, 1);
    }

    static string Stops(Engine rt, string word, params object[] args)
    {
        PushAll(rt, args);
        return Assert.Throws<ShoddyError>(() => rt.Builtin(word, 1)).Message;
    }

    static bool IsOk(Value r) => string.Equals(r.RType!.Name, "OK", StringComparison.OrdinalIgnoreCase);

    static string ErrOf(Value r)
    {
        Assert.False(IsOk(r), "expected Err, got Ok");
        return r.Elems![0].Str!;
    }

    /// <summary>Call a word until its answer is not the one that means
    /// nothing has happened yet, for five seconds at most.</summary>
    static Value Until(Func<Value> call, Func<Value, bool> waiting)
    {
        DateTime end = DateTime.UtcNow.AddSeconds(5);
        Value v = call();
        while (waiting(v) && DateTime.UtcNow < end)
        {
            Thread.Sleep(10);
            v = call();
        }
        return v;
    }

    static bool NothingYet(Value r) => IsOk(r) && r.Elems![0].Str == "";

    static double Accept(Engine rt, double listener) =>
        Until(() => Get(rt, "TCPACCEPT", listener), v => v.Num == 0).Num;

    static double Connect(Engine rt, int port) => Get(rt, "TCPCONNECT", "127.0.0.1", port).Num;

    static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int p = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }

    /// <summary>A client that resets its connection rather than closing it.</summary>
    static void Reset(Socket s)
    {
        s.LingerState = new LingerOption(true, 0);
        s.Close();
    }

    // ---- peers ---------------------------------------------------------

    /// <summary>A server on the loopback that hands each connection it
    /// accepts to serve, on a thread of its own. Disposing it ends the
    /// serving and waits for it.</summary>
    sealed class Peer : IDisposable
    {
        readonly TcpListener listener;
        readonly Task task;
        readonly CancellationTokenSource stop = new();
        public int Port { get; }

        public Peer(Action<Socket, CancellationToken> serve, int clients = 1)
        {
            listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            task = Task.Run(() =>
            {
                for (int i = 0; i < clients && !stop.IsCancellationRequested; i++)
                {
                    try
                    {
                        using Socket s = listener.AcceptSocket();
                        serve(s, stop.Token);
                    }
                    catch (Exception) { /* the test asserts what the engine saw */ }
                }
            });
        }

        public void Dispose()
        {
            stop.Cancel();
            try { listener.Stop(); } catch (Exception) { }
            task.Wait(10000);
        }
    }

    /// <summary>Read from s until n bytes have come or the peer closes.</summary>
    static byte[] ReadBytes(Socket s, int n)
    {
        var got = new MemoryStream();
        var buf = new byte[4096];
        while (got.Length < n)
        {
            int k = s.Receive(buf);
            if (k == 0) break;
            got.Write(buf, 0, k);
        }
        return got.ToArray();
    }

    /// <summary>A peer that answers every connection with these bytes and
    /// then keeps it open, or closes it.</summary>
    static Peer Sends(byte[] bytes, bool close, int clients = 1) => new((s, stop) =>
    {
        s.Send(bytes);
        if (!close) stop.WaitHandle.WaitOne(10000);
    }, clients);

    /// <summary>A server that reads a request, answers it with these bytes
    /// and closes, as a well-behaved server does.</summary>
    static Peer Answers(byte[] reply) => new((s, stop) =>
    {
        s.Receive(new byte[4096]);
        s.Send(reply);
        s.Shutdown(SocketShutdown.Send);
        var rest = new byte[4096];
        try { while (s.Receive(rest) > 0) { } } catch (SocketException) { }
    });

    static X509Certificate2 Certificate()
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using X509Certificate2 cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx, "x"), "x");
    }

    /// <summary>A TLS server with the tests' server certificate, which
    /// only the tests' root makes trusted: it shakes hands, then hands the
    /// stream to serve.</summary>
    static Peer Tls(Action<SslStream, Socket, CancellationToken> serve)
    {
        X509Certificate2 cert = TestCertificate.Server;
        return new Peer((s, stop) =>
        {
            var ssl = new SslStream(new NetworkStream(s, ownsSocket: false), false);
            ssl.AuthenticateAsServer(cert, false, checkCertificateRevocation: false);
            // The client sends one byte once its handshake is done, so what
            // serve does next reaches a client that is reading.
            ssl.ReadExactly(new byte[1]);
            serve(ssl, s, stop);
        });
    }

    /// <summary>A secured connection to a TLS peer, whose certificate
    /// chains to the tests' root.</summary>
    static double Secured(Engine rt, int port)
    {
        double h = Connect(rt, port);
        Do(rt, "TCPSECURE", h, "localhost");
        Do(rt, "TCPSEND", h, "X");
        return h;
    }

    // ---- S9.1 ----------------------------------------------------------

    [Fact]
    public void S9_1_AWordGivenTheOtherKindOfSocketStops()
    {
        using var peer = new Peer((s, stop) => stop.WaitHandle.WaitOne(10000));
        var rt = Net();
        double listener = Get(rt, "TCPLISTEN", "127.0.0.1", 0).Num;
        double conn = Connect(rt, peer.Port);
        Assert.Equal("TCPACCEPT needs a listener, got a connection", Stops(rt, "TCPACCEPT", conn));
        Assert.Equal("TCPEOF needs a connection, got a listener", Stops(rt, "TCPEOF", listener));
        Assert.Equal("TCPRECV needs a connection, got a listener", Stops(rt, "TCPRECV", listener, 10));
        Assert.Equal("TCPSEND needs a connection, got a listener", Stops(rt, "TCPSEND", listener, "X"));
        Assert.Equal("TCPSECURE needs a connection, got a listener", Stops(rt, "TCPSECURE", listener, "localhost"));
        Assert.Equal("TRYTCPRECV needs a connection, got a listener", Stops(rt, "TRYTCPRECV", listener, 10));
        Assert.Equal("TRYTCPSEND needs a connection, got a listener", Stops(rt, "TRYTCPSEND", listener, "X"));
        rt.CloseAll();
    }

    // ---- S9.2 ----------------------------------------------------------

    [Fact]
    public void S9_2_APeerThatResetsIsAnErrAndTheServerGoesOn()
    {
        var rt = Net();
        int port = FreePort();
        double listener = Get(rt, "TCPLISTEN", "127.0.0.1", port).Num;

        // A client that resets while the server waits to read.
        var rude = new Socket(SocketType.Stream, ProtocolType.Tcp);
        rude.Connect(IPAddress.Loopback, port);
        double first = Accept(rt, listener);
        Reset(rude);
        Value r = Until(() => Get(rt, "TRYTCPRECV", first, 100), NothingYet);
        Assert.Equal("CANNOT RECEIVE (RESET BY THE PEER)", ErrOf(r));

        // A client that resets while the server writes.
        var rude2 = new Socket(SocketType.Stream, ProtocolType.Tcp);
        rude2.Connect(IPAddress.Loopback, port);
        double second = Accept(rt, listener);
        Reset(rude2);
        Value w = Until(() => Get(rt, "TRYTCPSEND", second, "HELLO"), IsOk);
        Assert.Contains(ErrOf(w), new[] { "CANNOT SEND (RESET BY THE PEER)", "CANNOT SEND (CLOSED BY THE PEER)" });

        // And the server accepts the next client and reads it.
        using var good = new Socket(SocketType.Stream, ProtocolType.Tcp);
        good.Connect(IPAddress.Loopback, port);
        good.Send(Encoding.UTF8.GetBytes("NEXT"));
        double third = Accept(rt, listener);
        Value next = Until(() => Get(rt, "TRYTCPRECV", third, 100), NothingYet);
        Assert.True(IsOk(next));
        Assert.Equal("NEXT", next.Elems![0].Str);
        rt.CloseAll();
    }

    // ---- S9.3 ----------------------------------------------------------

    [Fact]
    public void S9_3_AServerThatFallsSilentPartWayIsTimedOutAtTheOneDeadline()
    {
        using var peer = Sends(Encoding.UTF8.GetBytes("HTTP/1.0 200 OK\r\n"), close: false);
        var rt = Net();
        Set(rt, "netDeadlineMs", 700);
        DateTime start = DateTime.UtcNow;
        Value r = Get(rt, "TRYTCPREQUEST", "127.0.0.1", peer.Port, false, "GET / HTTP/1.0\r\n\r\n");
        Assert.Equal($"CANNOT REACH '127.0.0.1:{peer.Port}' (TIMED OUT)", ErrOf(r));
        Assert.True(DateTime.UtcNow - start < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void S9_3_AServerThatDripsIsTimedOutAtTheOneDeadlineAndNotPerRead()
    {
        using var peer = new Peer((s, stop) =>
        {
            while (!stop.WaitHandle.WaitOne(100)) s.Send(new byte[] { 65 });
        });
        var rt = Net();
        Set(rt, "netDeadlineMs", 700);
        DateTime start = DateTime.UtcNow;
        Value r = Get(rt, "TRYTCPREQUEST", "127.0.0.1", peer.Port, false, "GET");
        Assert.Equal($"CANNOT REACH '127.0.0.1:{peer.Port}' (TIMED OUT)", ErrOf(r));
        Assert.True(DateTime.UtcNow - start < TimeSpan.FromSeconds(5));
    }

    // ---- S9.4 ----------------------------------------------------------

    [Fact]
    public void S9_4_AReplyAboveTheSizeLimitIsTooLarge()
    {
        const int Cap = 16 * 1024 * 1024;
        using var peer = Answers(Enumerable.Repeat((byte)65, Cap + 1).ToArray());
        var rt = Net();
        Value r = Get(rt, "TRYTCPREQUEST", "127.0.0.1", peer.Port, false, "GET");
        Assert.Equal($"CANNOT REACH '127.0.0.1:{peer.Port}' (TOO LARGE)", ErrOf(r));
    }

    [Fact]
    public void S9_4_AReplyAtTheSizeLimitIsWhole()
    {
        const int Cap = 16 * 1024 * 1024;
        using var peer = Answers(Enumerable.Repeat((byte)65, Cap).ToArray());
        var rt = Net();
        Value r = Get(rt, "TRYTCPREQUEST", "127.0.0.1", peer.Port, false, "GET");
        Assert.True(IsOk(r));
        Assert.Equal(Cap, r.Elems![0].Str!.Length);
    }

    // ---- S9.5 ----------------------------------------------------------

    [Fact]
    public void S9_5_ARefusedConnectionAnUnknownHostAndTheNetworkOffEachHaveTheirOwnReason()
    {
        var rt = Net();
        int port = FreePort();
        Assert.Equal($"CANNOT REACH '127.0.0.1:{port}' (REFUSED)",
            ErrOf(Get(rt, "TRYTCPCONNECT", "127.0.0.1", port)));
        Assert.Equal("CANNOT REACH 'no-such-host.invalid:80' (NO SUCH HOST)",
            ErrOf(Get(rt, "TRYTCPCONNECT", "no-such-host.invalid", 80)));
        var off = new Engine(TextWriter.Null);
        Assert.Equal($"CANNOT REACH '127.0.0.1:{port}' (NET IS NOT GRANTED)",
            ErrOf(Get(off, "TRYTCPCONNECT", "127.0.0.1", port)));
        Assert.Equal("CANNOT SEND (NET IS NOT GRANTED)", ErrOf(Get(off, "TRYTCPSEND", 1, "X")));
        Assert.Equal("CANNOT RECEIVE (NET IS NOT GRANTED)", ErrOf(Get(off, "TRYTCPRECV", 1, 10)));
    }

    [Fact]
    public void S9_5_AConnectThatIsNotAnsweredIsTimedOut()
    {
        // 192.0.2.1 is set aside for documentation and nothing answers it,
        // so a connect waits until the engine's limit. A host with no route
        // at all is told at once that the address is unreachable, which is
        // its own true reason.
        var rt = Net();
        Set(rt, "connectTimeoutMs", 500);
        DateTime start = DateTime.UtcNow;
        string why = ErrOf(Get(rt, "TRYTCPCONNECT", "192.0.2.1", 80));
        Assert.Contains(why, new[] { "CANNOT REACH '192.0.2.1:80' (TIMED OUT)", "CANNOT REACH '192.0.2.1:80' (UNREACHABLE)" });
        Assert.True(DateTime.UtcNow - start < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void S9_5_ACertificateThatFailsHasItsOwnReason()
    {
        X509Certificate2 cert = Certificate();
        using var peer = new Peer((s, stop) =>
        {
            var ssl = new SslStream(new NetworkStream(s, ownsSocket: false), false);
            ssl.AuthenticateAsServer(cert, false, checkCertificateRevocation: false);
        });
        var rt = Net();
        Value r = Get(rt, "TRYTCPREQUEST", "localhost", peer.Port, true, "GET");
        Assert.Equal($"CANNOT REACH 'localhost:{peer.Port}' (TLS HANDSHAKE FAILED (WRONG HOST NAME, OR AN UNTRUSTED CERTIFICATE))",
            ErrOf(r));
    }

    // ---- S9.6 ----------------------------------------------------------

    [Fact]
    public void S9_6_ASecuredPeerThatClosesIsClosedByThePeer()
    {
        using var peer = Tls((ssl, s, stop) => ssl.Dispose());
        var rt = Net();
        double h = Secured(rt, peer.Port);
        Assert.Equal("CANNOT RECEIVE (CLOSED BY THE PEER)", ErrOf(Get(rt, "TRYTCPRECV", h, 100)));
        rt.CloseAll();
    }

    [Fact]
    public void S9_6_ASecuredPeerThatResetsIsResetByThePeer()
    {
        using var peer = Tls((ssl, s, stop) => Reset(s));
        var rt = Net();
        double h = Secured(rt, peer.Port);
        Assert.Equal("CANNOT RECEIVE (RESET BY THE PEER)", ErrOf(Get(rt, "TRYTCPRECV", h, 100)));
        rt.CloseAll();
    }

    [Fact]
    public void S9_6_ASecuredPeerThatFallsSilentIsTheOnlyTimeout()
    {
        using var peer = Tls((ssl, s, stop) => stop.WaitHandle.WaitOne(10000));
        var rt = Net();
        Set(rt, "tlsReadTimeoutMs", 300);
        double h = Secured(rt, peer.Port);
        Assert.Equal("CANNOT RECEIVE (TIMED OUT)", ErrOf(Get(rt, "TRYTCPRECV", h, 100)));
        rt.CloseAll();
    }

    [Fact]
    public void S9_6_TheStoppingReadGivesTheSameReasons()
    {
        using var closes = Tls((ssl, s, stop) => ssl.Dispose());
        using var resets = Tls((ssl, s, stop) => Reset(s));
        using var silent = Tls((ssl, s, stop) => stop.WaitHandle.WaitOne(10000));
        var rt = Net();
        Set(rt, "tlsReadTimeoutMs", 300);
        double a = Secured(rt, closes.Port);
        Assert.Equal("", Get(rt, "TCPRECV", a, 100).Str);
        Assert.True(Get(rt, "TCPEOF", a).B);
        double b = Secured(rt, resets.Port);
        Assert.Equal("TCPRECV: the connection was reset by the peer", Stops(rt, "TCPRECV", b, 100));
        double c = Secured(rt, silent.Port);
        Assert.Equal("TCPRECV: secure read timed out", Stops(rt, "TCPRECV", c, 100));
        rt.CloseAll();
    }

    // ---- S9.7 ----------------------------------------------------------

    [Fact]
    public void S9_7_TheAddressOfEveryInterfaceTakesIPv4AndIPv6Clients()
    {
        foreach (string any in new[] { "0.0.0.0", "::" })
        {
            var rt = Net();
            int port = FreePort();
            double listener = Get(rt, "TCPLISTEN", any, port).Num;
            using var v4 = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            v4.Connect(IPAddress.Loopback, port);
            double a = Accept(rt, listener);
            Assert.NotEqual(0, a);
            Assert.StartsWith("127.0.0.1:", Get(rt, "TCPPEER", a).Str);
            if (Socket.OSSupportsIPv6)
            {
                using var v6 = new Socket(AddressFamily.InterNetworkV6, SocketType.Stream, ProtocolType.Tcp);
                v6.Connect(IPAddress.IPv6Loopback, port);
                Assert.NotEqual(0, Accept(rt, listener));
            }
            rt.CloseAll();
        }
    }

    // ---- S9.8 ----------------------------------------------------------

    [Fact]
    public void S9_8_AReceiveAboveTheSizeLimitStopsAndNamesIt()
    {
        using var peer = new Peer((s, stop) => stop.WaitHandle.WaitOne(10000));
        var rt = Net();
        double h = Connect(rt, peer.Port);
        foreach (string word in new[] { "TCPRECV", "TCPRECVBYTES", "TRYTCPRECV" })
            Assert.Equal($"{word}: byte count 16777217 is above the limit of 16777216",
                Stops(rt, word, h, 16777217));
        Assert.Equal("", Get(rt, "TCPRECV", h, 16777216).Str);
        rt.CloseAll();
    }

    // ---- S9.9 ----------------------------------------------------------

    const string Words = "café €5 \U0001F600 ok";

    [Fact]
    public void S9_9_TextGoesAsUtf8AndComesBackWholeWhenACharacterIsSplit()
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(Words);
        int cut = utf8.Length - 5;                  // two bytes into the four of U+1F600
        byte[]? heard = null;
        using var peer = new Peer((s, stop) =>
        {
            heard = ReadBytes(s, utf8.Length);
            s.Send(utf8, 0, cut, SocketFlags.None);
            stop.WaitHandle.WaitOne(300);
            s.Send(utf8, cut, utf8.Length - cut, SocketFlags.None);
            stop.WaitHandle.WaitOne(10000);
        });
        var rt = Net();
        double h = Connect(rt, peer.Port);
        Do(rt, "TCPSEND", h, Words);
        var got = new StringBuilder();
        var pieces = new List<string>();
        DateTime end = DateTime.UtcNow.AddSeconds(5);
        while (got.Length < Words.Length && DateTime.UtcNow < end)
        {
            string piece = Get(rt, "TCPRECV", h, 4096).Str!;
            if (piece != "") pieces.Add(piece);
            got.Append(piece);
            Thread.Sleep(10);
        }
        Assert.Equal(Words, got.ToString());
        Assert.True(pieces.Count >= 2, "the split did not reach the engine as two receives");
        Assert.Equal(utf8, heard);
        rt.CloseAll();
    }

    [Fact]
    public void S9_9_AGuardedReceiveKeepsASplitCharacterToo()
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(Words);
        int cut = utf8.Length - 5;
        using var peer = new Peer((s, stop) =>
        {
            s.Send(utf8, 0, cut, SocketFlags.None);
            stop.WaitHandle.WaitOne(300);
            s.Send(utf8, cut, utf8.Length - cut, SocketFlags.None);
        });
        var rt = Net();
        double h = Connect(rt, peer.Port);
        var got = new StringBuilder();
        DateTime end = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < end)
        {
            Value r = Get(rt, "TRYTCPRECV", h, 4096);
            if (!IsOk(r))
            {
                Assert.Equal("CANNOT RECEIVE (CLOSED BY THE PEER)", ErrOf(r));
                break;
            }
            got.Append(r.Elems![0].Str);
            Thread.Sleep(10);
        }
        Assert.Equal(Words, got.ToString());
        rt.CloseAll();
    }

    [Fact]
    public void S9_9_ARequestCarriesUtf8BothWays()
    {
        using var peer = new Peer((s, stop) =>
        {
            byte[] asked = ReadBytes(s, Encoding.UTF8.GetByteCount(Words));
            s.Send(asked);
        });
        var rt = Net();
        Value r = Get(rt, "TRYTCPREQUEST", "127.0.0.1", peer.Port, false, Words);
        Assert.True(IsOk(r));
        Assert.Equal(Words, r.Elems![0].Str);
    }

    // ---- S9.10 ---------------------------------------------------------

    static readonly byte[] NotUtf8 = { 65, 255, 66 };

    [Fact]
    public void S9_10_BytesThatAreNotUtf8StopATextReceive()
    {
        using var peer = Sends(NotUtf8, close: false);
        var rt = Net();
        double h = Connect(rt, peer.Port);
        string? said = null;
        DateTime end = DateTime.UtcNow.AddSeconds(5);
        while (said == null && DateTime.UtcNow < end)
        {
            try
            {
                Assert.Equal("", Get(rt, "TCPRECV", h, 100).Str);
                Thread.Sleep(10);
            }
            catch (ShoddyError e) { said = e.Message; }
        }
        Assert.Equal("TCPRECV: the peer sent bytes that are not valid UTF-8", said);
        rt.CloseAll();
    }

    [Fact]
    public void S9_10_BytesThatAreNotUtf8AreAnErrToAGuardedReceive()
    {
        using var peer = Sends(NotUtf8, close: false);
        var rt = Net();
        double h = Connect(rt, peer.Port);
        Value r = Until(() => Get(rt, "TRYTCPRECV", h, 100), NothingYet);
        Assert.Equal("CANNOT RECEIVE (NOT VALID UTF-8)", ErrOf(r));
        rt.CloseAll();
    }

    [Fact]
    public void S9_10_ThePeerClosingPartWayThroughACharacterIsAnErr()
    {
        using var peer = Sends(new byte[] { 65, 0xE2, 0x82 }, close: true);
        var rt = Net();
        double h = Connect(rt, peer.Port);
        var got = new StringBuilder();
        Value r = Until(() => Get(rt, "TRYTCPRECV", h, 100), v =>
        {
            if (!IsOk(v)) return false;
            got.Append(v.Elems![0].Str);
            return true;
        });
        Assert.Equal("A", got.ToString());
        Assert.Equal("CANNOT RECEIVE (NOT VALID UTF-8)", ErrOf(r));
        rt.CloseAll();
    }

    [Fact]
    public void S9_10_TheBytesWordsReceiveThemWhole()
    {
        using var peer = Sends(NotUtf8, close: false);
        var rt = Net();
        double h = Connect(rt, peer.Port);
        var got = new List<byte>();
        DateTime end = DateTime.UtcNow.AddSeconds(5);
        while (got.Count < NotUtf8.Length && DateTime.UtcNow < end)
        {
            Value b = Get(rt, "TCPRECVBYTES", h, 100);
            for (int i = 0; i < b.Bytes!.Length; i++) got.Add(b.Bytes.At(i));
            Thread.Sleep(10);
        }
        Assert.Equal(NotUtf8, got.ToArray());
        rt.CloseAll();
    }

    [Fact]
    public void S9_10_ARequestWhoseReplyIsNotUtf8IsAnErr()
    {
        using var peer = Answers(NotUtf8);
        var rt = Net();
        Value r = Get(rt, "TRYTCPREQUEST", "127.0.0.1", peer.Port, false, "GET");
        Assert.Equal($"CANNOT REACH '127.0.0.1:{peer.Port}' (NOT VALID UTF-8)", ErrOf(r));
    }
}
