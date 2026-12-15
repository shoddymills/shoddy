// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using System.Diagnostics;
using System.Reflection;
using System.Text;
using Shoddy.Compiler;
using Shoddy.Devil;
using Shoddy.Runtime;
using Xunit;

namespace Shoddy.Tests.Conformance;

/// <summary>
/// F02 story S8, file words that keep every character and every byte: the
/// engine tests. Each needs what a case cannot give: a file the program
/// may not read or write, a system that refuses a write, a look at a file
/// after the run has ended, or a run of the calculator. The cases in
/// conformance/s08/ prove the rest.
/// </summary>
[Collection("golden")]
public class S08Tests
{
    static string TempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "shoddy-s08", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    static string Lit(string path) => "\"" + BytesPrograms.Esc(path) + "\"";

    static string IncludeMachine(string name) =>
        $"Include {Lit(Path.Combine(RepoRoot.Dir, "machines", name))}\n\n";

    /// <summary>Whether the file can be opened with nothing else holding
    /// it: the run that wrote it has closed its handle.</summary>
    static bool Closed(string path)
    {
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>Take write permission away from a file, as a user can.
    /// False when this process may write it anyway, as root may.</summary>
    static bool MakeReadOnly(string path)
    {
        if (OperatingSystem.IsWindows()) File.SetAttributes(path, FileAttributes.ReadOnly);
        else File.SetUnixFileMode(path, UnixFileMode.UserRead);
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Write);
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    static void MakeWritable(string path)
    {
        if (OperatingSystem.IsWindows()) File.SetAttributes(path, FileAttributes.Normal);
        else File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    static ShoddyError Stops(Engine rt, string word)
    {
        return Assert.Throws<ShoddyError>(() => rt.Builtin(word, 1));
    }

    static double Open(Engine rt, string path)
    {
        rt.PushStr(path);
        rt.Builtin("BOPEN", 1);
        return rt.Pop(1).Num;
    }

    static void PushBytes(Engine rt, int n)
    {
        rt.PushNum(n);
        rt.PushNum(7);
        rt.Builtin("BYTESNEW", 1);
    }

    [Fact]
    public void S8_4_WriteLinesStopsOnALineThatHoldsALineEnd()
    {
        string dir = TempDir();
        string err = BytesPrograms.Fails(IncludeMachine("file.shoddy") + BytesPrograms.Body(
            $"WriteLines({Lit(Path.Combine(dir, "l.txt"))}, {{ \"ONE\" & Chr(10) & \"TWO\" }})"));
        Assert.Contains("WriteLines: a line holds a line end", err);
        Assert.False(File.Exists(Path.Combine(dir, "l.txt")));
    }

    [Fact]
    public void S8_5_TryAppendLineStopsOnALineThatHoldsALineEnd()
    {
        string dir = TempDir();
        string err = BytesPrograms.Fails(BytesPrograms.Body(
            $"Print(TryAppendLine({Lit(Path.Combine(dir, "l.txt"))}, \"ONE\" & Chr(13) & \"TWO\"))"));
        Assert.Contains("TRYAPPENDLINE: the line holds a line end", err);
        Assert.False(File.Exists(Path.Combine(dir, "l.txt")));
    }

    [Fact]
    public void S8_6_AGuardedAppendToAFileThatCannotBeWrittenAnswersErrAndLeavesTheFile()
    {
        string dir = TempDir();
        string path = Path.Combine(dir, "locked.txt");
        File.WriteAllText(path, "KEEP\n");
        if (!MakeReadOnly(path)) return;
        try
        {
            string said = BytesPrograms.RunsSrc(BytesPrograms.J(
                "Def Show(r As Result Of Number)",
                "    Select Case r",
                "        Case Err(why, at)",
                "            Print(why)",
                "        Case Else",
                "            Print(\"WRITTEN\")",
                "",
                "Def Main()",
                $"    Show(TryAppendLine({Lit(path)}, \"MORE\"))",
                $"    Show(TryAppendFile({Lit(path)}, \"MORE\"))"));
            string why = $"CANNOT WRITE '{path}' (ACCESS DENIED)";
            Assert.Equal($"{why}\n{why}\n", said);
            Assert.Equal("KEEP\n", File.ReadAllText(path));
        }
        finally { MakeWritable(path); }
    }

    /// <summary>Run a program under the real mill, in a folder of its own,
    /// with the library the mill carries. The calculator's seeds are
    /// included by name, as a mill program includes them.</summary>
    static string Mill(string dir, string src)
    {
        File.WriteAllText(Path.Combine(dir, "prog.shoddy"), src);
        var psi = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = dir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add(TestHost.MillDll);
        psi.ArgumentList.Add("run");
        psi.ArgumentList.Add("prog.shoddy");
        using var p = Process.Start(psi)!;
        Task<string> err = p.StandardError.ReadToEndAsync();
        string output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, $"the mill exited {p.ExitCode}: {err.Result}");
        return output;
    }

    const string Calculator =
        "Include \"cuttle.shoddy\"\n" +
        "Include \"reckoner.shoddy\"\n" +
        "Include \"seq.shoddy\"\n" +
        "Include \"seeds/seedbuiltin.shoddy\"\n" +
        "Include \"seeds/seedfile.shoddy\"\n" +
        "\n" +
        "Def Said(st As RckState, line As String) As String\n" +
        "    Select Case RckEval(st, line)\n" +
        "        Case RckStop(st2, why, out)\n" +
        "            \"REFUSED \" & why\n" +
        "        Case Else\n" +
        "            \"ANSWERED\"\n" +
        "\n" +
        "Def Q(s As String) As String\n" +
        "    Chr(34) & s & Chr(34)\n" +
        "\n" +
        "Def Main()\n" +
        "    Let st = RckSeedFile(RckSeedBuiltin(RckNew()))\n" +
        "    Print(Said(st, Q(\"locked.txt\") & \" \" & Q(\"NEW\") & \" APPENDLINE\"))\n" +
        "    Print(Said(st, Q(\"locked.txt\") & \" \" & Q(\"NEW\") & \" APPENDFILE\"))\n";

    [Fact]
    public void S8_7_TheCalculatorsAppendsLeaveAFileTheyCannotReadAsItWasAndShowTheFailure()
    {
        if (OperatingSystem.IsWindows()) return;
        string dir = TempDir();
        string path = Path.Combine(dir, "locked.txt");
        File.WriteAllText(path, "KEEP\n");
        // Neither readable nor writable: each append is refused.
        File.SetUnixFileMode(path, UnixFileMode.None);
        bool root;
        try
        {
            File.ReadAllBytes(path);
            root = true;
        }
        catch (UnauthorizedAccessException)
        {
            root = false;
        }
        if (root) return;
        try
        {
            string said = Mill(dir, Calculator);
            string[] lines = said.TrimEnd('\n').Split('\n');
            Assert.Equal(2, lines.Length);
            Assert.All(lines, l => Assert.StartsWith("REFUSED CANNOT WRITE 'locked.txt' (", l));
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            Assert.Equal("KEEP\n", File.ReadAllText(path));

            // Writable and not readable: the old APPENDLINE read nothing,
            // took the file for empty, and wrote the new line over it.
            File.SetUnixFileMode(path, UnixFileMode.UserWrite);
            said = Mill(dir, Calculator);
            Assert.StartsWith("REFUSED CANNOT WRITE 'locked.txt' (", said.Split('\n')[0]);
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            Assert.StartsWith("KEEP\n", File.ReadAllText(path));
        }
        finally { File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
    }

    [Fact]
    public void S8_8_AClosedHandleTouchesNoFileOpenedSince()
    {
        string dir = TempDir();
        string a = Path.Combine(dir, "a.bin"), b = Path.Combine(dir, "b.bin");
        var rt = new Engine(TextWriter.Null);
        double first = Open(rt, a);
        rt.PushNum(first);
        rt.Builtin("BCLOSE", 1);
        double second = Open(rt, b);
        Assert.NotEqual(first, second);
        rt.PushNum(first);
        PushBytes(rt, 3);
        Assert.Equal($"BWRITE: handle {first} is closed", Stops(rt, "BWRITE").Message);
        rt.PushNum(first);
        rt.PushNum(1);
        Assert.Equal($"BREAD: handle {first} is closed", Stops(rt, "BREAD").Message);
        rt.CloseAll();
        Assert.Equal(0, new FileInfo(b).Length);
    }

    [Fact]
    public void S8_9_TwoSpellingsOfOnePathAreOneFile()
    {
        string dir = TempDir();
        string path = Path.Combine(dir, "a.bin");
        var rt = new Engine(TextWriter.Null);
        Open(rt, path);
        rt.PushStr(Path.Combine(dir, ".", "a.bin"));
        Assert.Contains("is already open", Stops(rt, "BOPEN").Message);
        if (!OperatingSystem.IsLinux())
        {
            // macOS and Windows compare names without case, so the
            // upper-case spelling is the same file.
            rt.PushStr(Path.Combine(dir, "A.BIN"));
            rt.Builtin("TRYBOPEN", 1);
            Assert.Equal("ERR", rt.Pop(1).RType!.Name, ignoreCase: true);
        }
        rt.CloseAll();
    }

    [Fact]
    public void S8_10_AReadOnlyFileOpensReadsAndRefusesAWrite()
    {
        string dir = TempDir();
        string path = Path.Combine(dir, "ro.bin");
        File.WriteAllBytes(path, new byte[] { 1, 2, 3, 4 });
        if (!MakeReadOnly(path)) return;
        try
        {
            var rt = new Engine(TextWriter.Null);
            double h = Open(rt, path);
            rt.PushNum(h);
            rt.PushNum(2);
            rt.Builtin("BREAD", 1);
            Assert.Equal(2, rt.Pop(1).Bytes!.Length);
            rt.PushNum(h);
            PushBytes(rt, 1);
            Assert.Equal("BWRITE: the file is read-only", Stops(rt, "BWRITE").Message);
            rt.PushNum(h);
            rt.PushStr("X");
            rt.PushNum(4);
            Assert.Equal("PUTSTR: the file is read-only", Stops(rt, "PUTSTR").Message);
            rt.PushNum(h);
            rt.Builtin("BCLOSE", 1);

            rt.PushStr(path);
            rt.Builtin("TRYBOPEN", 1);
            Value r = rt.Pop(1);
            Assert.Equal("OK", r.RType!.Name, ignoreCase: true);
            rt.PushNum(r.Elems![0].Num);
            PushBytes(rt, 1);
            Assert.Equal("BWRITE: the file is read-only", Stops(rt, "BWRITE").Message);
            rt.CloseAll();
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(path));
        }
        finally { MakeWritable(path); }
    }

    /// <summary>A file whose every write and read the system refuses, as a
    /// full disk or a drive that went away does.</summary>
    sealed class RefusingFile : FileStream
    {
        public RefusingFile(string path) : base(path, FileMode.Create, FileAccess.ReadWrite) { }
        public override void Write(byte[] buffer, int offset, int count) => throw new IOException("refused");
        public override void Write(ReadOnlySpan<byte> buffer) => throw new IOException("refused");
        public override void WriteByte(byte value) => throw new IOException("refused");
        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("refused");
        public override int Read(Span<byte> buffer) => throw new IOException("refused");
        public override int ReadByte() => throw new IOException("refused");
        public override long Length => 64;
    }

    /// <summary>The engine's file in slot 0, swapped for one that refuses.</summary>
    static double Refusing(Engine rt, string dir)
    {
        double h = Open(rt, Path.Combine(dir, "real.bin"));
        FieldInfo field = typeof(Engine).GetField("files", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var files = (FileStream?[])field.GetValue(rt)!;
        files[0]!.Dispose();
        files[0] = new RefusingFile(Path.Combine(dir, "refusing.bin"));
        return h;
    }

    [Fact]
    public void S8_11_AWriteOrAReadTheSystemRefusesStops()
    {
        string dir = TempDir();
        var rt = new Engine(TextWriter.Null);
        double h = Refusing(rt, dir);
        rt.PushNum(h);
        PushBytes(rt, 2);
        Assert.Equal("BWRITE: the system refused the write", Stops(rt, "BWRITE").Message);
        rt.PushNum(h);
        rt.PushStr("X");
        rt.PushNum(4);
        Assert.Equal("PUTSTR: the system refused the write", Stops(rt, "PUTSTR").Message);
        rt.PushNum(h);
        rt.PushNum(4);
        Assert.Equal("BREAD: the system refused the read", Stops(rt, "BREAD").Message);
        rt.PushNum(h);
        rt.PushNum(4);
        Assert.Equal("GETSTR: the system refused the read", Stops(rt, "GETSTR").Message);
        rt.CloseAll();
    }

    [Fact]
    public void S8_11_ATextWriteTheSystemRefusesStops()
    {
        string dir = TempDir();
        var rt = new Engine(TextWriter.Null);
        rt.PushStr(dir);
        rt.PushStr("X");
        Assert.Equal($"WRITEFILE: cannot open '{dir}'", Stops(rt, "WRITEFILE").Message);
        rt.PushStr(dir);
        rt.PushStr("X");
        Assert.Equal($"APPENDFILE: cannot open '{dir}'", Stops(rt, "APPENDFILE").Message);
    }

    /// <summary>Output whose reader has gone, as a pipe into a program that
    /// has stopped reading.</summary>
    sealed class ClosedPipe : TextWriter
    {
        public override Encoding Encoding => Encoding.UTF8;
        public override void Write(char value) => throw new IOException("Broken pipe");
        public override void Write(string? value) => throw new IOException("Broken pipe");
        public override void Flush() => throw new IOException("Broken pipe");
    }

    [Fact]
    public void S8_11_PrintToAClosedPipeStops()
    {
        var rt = new Engine(new ClosedPipe());
        rt.PushStr("HELLO");
        Assert.Equal("PRINT: the output is closed", Stops(rt, "PRINT").Message);
        rt.PushStr("HELLO");
        Assert.Equal("WRITE: the output is closed", Stops(rt, "WRITE").Message);
    }

    [Fact]
    public void S8_12_AFileLeftOpenIsWrittenAndClosedWhenMainReturns()
    {
        string dir = TempDir();
        string path = Path.Combine(dir, "left.bin");
        BytesPrograms.Runs(
            $"Let f = BOpen({Lit(path)})",
            "BWrite(f, BytesOf({ 1, 2, 3 }))",
            "PutStr(f, \"AB\", 4)");
        Assert.True(Closed(path), "the file is still held after the run");
        Assert.Equal(new byte[] { 1, 2, 3, 65, 66, 0, 0 }, File.ReadAllBytes(path));
    }

    [Fact]
    public void S8_12_AFileLeftOpenIsWrittenAndClosedWhenTheProgramStops()
    {
        string dir = TempDir();
        string path = Path.Combine(dir, "left.bin");
        BytesPrograms.Fails(BytesPrograms.Body(
            $"Let f = BOpen({Lit(path)})",
            "BWrite(f, BytesOf({ 1, 2, 3 }))",
            "Error(\"STOPPED\")"));
        Assert.True(Closed(path), "the file is still held after the stop");
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(path));
    }

    [Fact]
    public void S8_12_TheHostEndingTheRunClosesEveryHandle()
    {
        string dir = TempDir();
        string path = Path.Combine(dir, "left.bin");
        var rt = new Engine(TextWriter.Null, grants: Grants.Mill(net: true));
        double h = Open(rt, path);
        rt.PushNum(h);
        PushBytes(rt, 5);
        rt.Builtin("BWRITE", 1);
        rt.PushStr("127.0.0.1");
        rt.PushNum(0);
        rt.Builtin("TCPLISTEN", 1);
        double s = rt.Pop(1).Num;

        rt.CloseAll();
        rt.CloseAll();

        Assert.True(Closed(path), "the file is still held after the host ended the run");
        Assert.Equal(5, new FileInfo(path).Length);
        rt.PushNum(s);
        Assert.Equal($"TCPCLOSE: handle {s} is closed", Stops(rt, "TCPCLOSE").Message);
        rt.PushNum(h);
        Assert.Equal($"BCLOSE: handle {h} is closed", Stops(rt, "BCLOSE").Message);
    }

    [Fact]
    public void S8_12_AWovenProgramClosesItsHandlesInItsRun()
    {
        // The generated Run closes every handle however it ends, and the
        // generated Main has the process close them on a signal.
        var src = BytesPrograms.Body("Print(1)");
        var prog = Parser.Parse(Lexer.ReadProgram(BytesPrograms.WriteTemp(src)));
        string cs = Weaver.GenerateSource(prog);
        Assert.Contains("finally { rt.CloseAll();", cs);
        Assert.Contains("Engine.CloseOnExit();", cs);
    }

    [Fact]
    public void S8_14_AppendRecOnAPartRecordLeavesTheFileAsItWas()
    {
        string dir = TempDir();
        string path = Path.Combine(dir, "r.bin");
        File.WriteAllBytes(path, Enumerable.Repeat((byte)7, 12).ToArray());
        string err = BytesPrograms.Fails(IncludeMachine("recio.shoddy") + BytesPrograms.J(
            "Def WrNum(f As Number, x As Number)",
            "    BWrite(f, BytesOfNum(x))",
            "",
            "Def Main()",
            $"    Let f = BOpen({Lit(path)})",
            "    AppendRec(f, 8, WrNum, 1)"));
        Assert.Contains("AppendRec: the file is 12 bytes, which is not a whole number of 8-byte records", err);
        Assert.Equal(Enumerable.Repeat((byte)7, 12).ToArray(), File.ReadAllBytes(path));
    }
}
