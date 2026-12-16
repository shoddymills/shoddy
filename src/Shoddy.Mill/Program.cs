// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using Shoddy.Compiler;
using Shoddy.Mill;
using Shoddy.Runtime;

// mill — the Shoddy toolchain, the full build: every verb, window
// serving, audio. 100% compiled: every path weaves to C# and compiles
// with Roslyn; `run` just keeps the assembly in memory.
//   mill run FILE.shoddy [a...]  compile in memory and run (default command);
//                             every argument after the file reaches the
//                             program via Args, and the mill's own flags
//                             (--allow-net, --no-window) come before it
//   mill weave FILE.shoddy    compile to a .NET assembly (run: dotnet FILE.dll)
//   mill machine LIB.shoddy   compile a library to a machine DLL with manifest
//   mill manifest MILL        verify a mill.manifest (--write: generate)
//   mill lex FILE.shoddy      dump the token lines (devil output; debug aid)
//   mill gen FILE.shoddy      print the generated C# (debug aid)
//   mill dap                  the debug adapter, for an editor: the
//                             protocol over stdin/stdout; the program
//                             runs in a terminal window of its own
//   mill run --perch PORT FILE.shoddy
//                             the debugged program's process, as the
//                             adapter starts it in that window
//
// The verbs themselves live in Shoddy.Compiler's MillVerbs, shared with
// the headless build; this entry point owns only what needs the window
// and audio stack — `run`'s serving loop and the debugger's processes.

if (MillVerbs.WantsVersion(args)) return MillVerbs.Version("full");

var opt = new MillVerbs.Options();
args = MillVerbs.StripFlags(args, opt);
if (opt.NoWindow) ScribblerWindows.Hidden = true;
// What the program may reach: every capability, and the network only
// when --allow-net came before the program file. Nothing else grants it.
Grants.Process = Grants.Mill(opt.AllowNet);

if (args.Length >= 1 && args[0] == "dap")
{
    // The adapter: the editor's end of the debugger. It opens no
    // window; the program runs in a terminal window of its own, under
    // `mill run --perch`, which is where the window loop runs.
    if (args.Length == 1) return DapServer.Adapter();
    Console.Error.WriteLine("usage: mill dap");
    return 2;
}

MillVerbs.Command? cmd = MillVerbs.Parse(args);
if (cmd is null) return MillVerbs.Usage();

try
{
    if (cmd.Verb != "run") return MillVerbs.RunPure(cmd, opt);

    if (cmd.Perch is string perch)
    {
        // The debugged program's process, started by the adapter in a
        // terminal window of its own and connecting back to it. The
        // perch serves the session on a worker thread so this (the
        // main) thread can serve scribbler windows for the debugged
        // program, exactly as `run` does; no linger, because a window
        // must not outlive its debug session.
        if (!int.TryParse(perch, out int port) || port is <= 0 or >= 65536)
        {
            Console.Error.WriteLine("usage: mill run --perch PORT FILE.shoddy");
            return 2;
        }
        return ScribblerWindows.Run(() => DapServer.Connect(port, cmd.File), linger: false);
    }

    (ShoddyProgram prog, MachineSet machines) = MillVerbs.ParseWithMachines(cmd.File, opt);
    // The program runs on a background thread; this (the main) thread
    // serves scribbler windows, because GLFW requires them here. A
    // console program costs one blocked wait — and if the program
    // returns while a window is open, the process stays alive until the
    // user closes it ("draw a picture, return" is a complete program).
    // ...unless the windows are hidden. Lingering exists so a picture
    // stays on screen until the user dismisses it, and under --no-window
    // there is no screen and no user: a program that draws, saves and
    // returns without calling ScribblerClose would otherwise wait
    // forever on a window nobody can close. Same reasoning as the
    // perch's linger: false.
    Engine.OwnsProcess = true;      // this process is the program
    Engine.CloseOnExit();           // a signal that ends it closes its files
    Engine.Utf8Console();           // the console reads and writes UTF-8
    return ScribblerWindows.Run(
        () => Weaver.Execute(prog, machines.Machines, Console.Out, Console.In, cmd.ProgArgs,
                             Grants.Mill(opt.AllowNet)),
        linger: !ScribblerWindows.Hidden);
}
catch (ShoddyError e)
{
    return MillVerbs.Report(e);
}
