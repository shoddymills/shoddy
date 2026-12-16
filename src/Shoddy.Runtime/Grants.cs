// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using System.Security.Cryptography.X509Certificates;

namespace Shoddy.Runtime;

/// <summary>
/// What one run of a program may reach: its capabilities, the directory
/// its file words are held inside, and the root certificates it trusts
/// beside the system's own. An engine takes its grants when it is made
/// and keeps them for the whole run.
///
/// Grants come from the launcher or the host and from nowhere else. No
/// environment variable and no program argument changes them: `mill run`
/// takes `--allow-net` only before the program file, a woven program has
/// its grants fixed when it is woven, and a host passes them in its
/// options.
///
/// Every builtin that reaches the world is listed under one capability
/// in <see cref="Table"/>, the one table the engine enforces and the
/// capability lint reads. A plain word whose capability is not granted
/// stops the program, and a guarded word answers Err with the reason
/// <see cref="Reason"/> gives.
///
/// There is no way to turn certificate checking off. A host that runs
/// its own certificate authority adds its root to
/// <see cref="TrustedRoots"/>, and a certificate that chains to it is
/// accepted when its name matches too.
/// </summary>
public sealed class Grants
{
    /// <summary>The capabilities the engine enforces, in the order the
    /// spec's capability table gives them.</summary>
    public static readonly IReadOnlyList<string> Names =
        new[] { "terminal", "clock", "random", "file", "net", "scribbler", "buzzer" };

    /// <summary>Every builtin that needs a capability, and the one it
    /// needs. A builtin not listed needs none. NETALLOWED is absent on
    /// purpose: asking whether the network is on is not using it.
    /// ScribblerSave writes a file, so it is listed under file; it needs
    /// a scribbler to save, which only the scribbler capability makes.</summary>
    public static readonly IReadOnlyDictionary<string, string> Table =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["PRINT"] = "terminal", ["WRITE"] = "terminal", ["INPUT"] = "terminal",
            ["INPUTLINE"] = "terminal", ["INKEY"] = "terminal",

            ["CLOCK"] = "clock", ["CLOCKUTC"] = "clock", ["TICKS"] = "clock", ["SLEEP"] = "clock",

            ["RND"] = "random", ["SEED"] = "random", ["SHUFFLE"] = "random", ["SAMPLE"] = "random",

            ["READFILE"] = "file", ["TRYREADFILE"] = "file", ["TRYREADLINES"] = "file",
            ["WRITEFILE"] = "file", ["APPENDFILE"] = "file", ["TRYWRITEFILE"] = "file",
            ["TRYAPPENDFILE"] = "file", ["TRYAPPENDLINE"] = "file", ["FILEEXISTS"] = "file",
            ["DELETEFILE"] = "file", ["TRYDELETEFILE"] = "file",
            ["BOPEN"] = "file", ["TRYBOPEN"] = "file", ["BCLOSE"] = "file",
            ["SEEK"] = "file", ["BPOS"] = "file", ["BSIZE"] = "file",
            ["BREAD"] = "file", ["BWRITE"] = "file", ["PUTSTR"] = "file", ["GETSTR"] = "file",
            ["READBYTES"] = "file", ["TRYREADBYTES"] = "file", ["WRITEBYTES"] = "file",
            ["TRYWRITEBYTES"] = "file", ["APPENDBYTES"] = "file",
            ["SCRIBBLERSAVE"] = "file",

            ["TCPCONNECT"] = "net", ["TRYTCPCONNECT"] = "net", ["TRYTCPREQUEST"] = "net",
            ["TRYTCPSEND"] = "net", ["TRYTCPRECV"] = "net",
            ["TCPLISTEN"] = "net", ["TCPACCEPT"] = "net", ["TCPSEND"] = "net",
            ["TCPRECV"] = "net", ["TCPEOF"] = "net", ["TCPPOLL"] = "net",
            ["TCPPEER"] = "net", ["TCPCLOSE"] = "net", ["TCPSECURE"] = "net",
            ["TCPSENDBYTES"] = "net", ["TCPRECVBYTES"] = "net",

            ["SCRIBBLEROPEN"] = "scribbler", ["TRYSCRIBBLEROPEN"] = "scribbler",
            ["SCRIBBLEROF"] = "scribbler", ["SCRIBBLERSHUT"] = "scribbler",
            ["SCRIBBLERPIXEL"] = "scribbler", ["SCRIBBLERFILL"] = "scribbler",
            ["SCRIBBLERTEXT"] = "scribbler", ["SCRIBBLERGETPIXEL"] = "scribbler",
            ["SCRIBBLERWIDTH"] = "scribbler", ["SCRIBBLERHEIGHT"] = "scribbler",
            ["SCRIBBLERBLIT"] = "scribbler", ["SCRIBBLERCLOSE"] = "scribbler",
            ["SCRIBBLERTITLE"] = "scribbler", ["SCRIBBLERPOLL"] = "scribbler",
            ["SCRIBBLERWAIT"] = "scribbler", ["SCRIBBLERSETINTERVAL"] = "scribbler",
            ["SCRIBBLERPLACE"] = "scribbler", ["SCRIBBLERIMAGE"] = "scribbler",
            ["SCRIBBLERINDEXED"] = "scribbler", ["SCRIBBLERCANVAS"] = "scribbler",

            ["SOUND"] = "buzzer", ["NOTEON"] = "buzzer", ["NOTEOFF"] = "buzzer",
            ["SOUNDQUEUE"] = "buzzer", ["SOUNDQUEUED"] = "buzzer",
            ["SOUNDSTOP"] = "buzzer", ["SOUNDGAIN"] = "buzzer", ["SOUNDWAVE"] = "buzzer",
        };

    /// <summary>The guarded words: each answers, rather than stops, when
    /// its capability is not granted. Those that answer a Result answer
    /// Err with <see cref="Reason"/>; FileExists, TryWriteFile,
    /// TryDeleteFile and TryWriteBytes answer False.</summary>
    public static readonly IReadOnlySet<string> Guarded = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "TRYREADFILE", "TRYREADLINES", "TRYWRITEFILE", "TRYAPPENDFILE", "TRYAPPENDLINE",
        "TRYDELETEFILE", "FILEEXISTS", "TRYBOPEN", "TRYREADBYTES", "TRYWRITEBYTES",
        "TRYTCPCONNECT", "TRYTCPREQUEST", "TRYTCPSEND", "TRYTCPRECV",
        "TRYSCRIBBLEROPEN",
    };

    /// <summary>The capability a builtin needs, or null.</summary>
    public static string? CapabilityOf(string word) =>
        Table.TryGetValue(word, out string? cap) ? cap : null;

    /// <summary>The reason a guarded word gives inside its Err when the
    /// capability is not granted.</summary>
    public static string Reason(string capability) =>
        $"{capability.ToUpperInvariant()} IS NOT GRANTED";

    readonly HashSet<string> granted;

    /// <summary>Whether the grants were made by `mill run` or a woven
    /// program's Main, where the way to grant the network is a flag the
    /// stop message can name.</summary>
    readonly bool byMill;

    /// <summary>The capabilities granted.</summary>
    public IReadOnlyCollection<string> Capabilities => granted;

    /// <summary>The directory the file words are held inside, resolved,
    /// or null when there is none.</summary>
    public FileRoot? Root { get; }

    /// <summary>Root certificates a certificate may chain to, beside
    /// those the system trusts.</summary>
    public IReadOnlyList<X509Certificate2> TrustedRoots { get; }

    /// <summary>Exactly <paramref name="capabilities"/>, each one of
    /// <see cref="Names"/>; <paramref name="fileRoot"/> holds the file
    /// words inside a directory, and <paramref name="trustedRoots"/> adds
    /// root certificates to those the system trusts.</summary>
    public Grants(IEnumerable<string> capabilities, string? fileRoot = null,
                  IEnumerable<X509Certificate2>? trustedRoots = null)
        : this(capabilities, fileRoot, trustedRoots, byMill: false) { }

    Grants(IEnumerable<string> capabilities, string? fileRoot,
           IEnumerable<X509Certificate2>? trustedRoots, bool byMill)
    {
        granted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string c in capabilities ?? throw new ArgumentNullException(nameof(capabilities)))
        {
            if (!Names.Contains(c, StringComparer.OrdinalIgnoreCase))
                throw new ArgumentException(
                    $"'{c}' is not a capability. The capabilities are: {string.Join(", ", Names)}",
                    nameof(capabilities));
            granted.Add(c.ToLowerInvariant());
        }
        Root = FileRoot.Of(fileRoot);
        TrustedRoots = (trustedRoots ?? Array.Empty<X509Certificate2>()).ToArray();
        this.byMill = byMill;
    }

    /// <summary>The grants `mill run` and a woven program's own Main
    /// give: every capability, the network only when
    /// <paramref name="net"/> says so, no file root and no added
    /// root certificate.</summary>
    public static Grants Mill(bool net) =>
        new(Names.Where(n => net || n != "net"), null, null, byMill: true);

    /// <summary>The grants an engine takes when it is given none: every
    /// capability but the network. `mill run` sets this to its own grants
    /// as it starts. A host process that runs a woven program inside
    /// itself (Mode T) sets this once, before the program starts; the
    /// program's engine reads it as it is made. A stop for the network
    /// under these grants names no flag, since a host grants it in its
    /// options.</summary>
    public static Grants Process { get; set; } = new(Names.Where(n => n != "net"));

    /// <summary>These grants with the network added.</summary>
    public Grants WithNet() => new(granted.Append("net"), Root?.Given, TrustedRoots, byMill);

    /// <summary>Whether the capability is granted.</summary>
    public bool Has(string capability) => granted.Contains(capability);

    /// <summary>The stop message for a plain word whose capability is not
    /// granted. Under `mill run` and in a woven program the network's
    /// message names the flag that grants it, which is the same flag for
    /// both.</summary>
    public string Refusal(string word, string capability) =>
        byMill && capability == "net"
            ? $"{word} needs the net capability, which this host did not grant. Run or weave the program with --allow-net"
            : $"{word} needs the {capability} capability, which this host did not grant";
}
