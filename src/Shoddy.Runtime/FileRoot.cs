// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

namespace Shoddy.Runtime;

/// <summary>
/// The directory a run's file words may not reach outside of.
///
/// WHY THIS EXISTS. A host that embeds Shoddy hands it a root and
/// expects the mill's files to live there. Setting the working directory
/// to the root does not do that, because it fixes where a path STARTS
/// and not where it may END: `"../out.tape" WRITELINES` would write
/// beside it.
///
/// OFF BY DEFAULT. With no root the engine hands every path back
/// untouched. `mill run` is a general-purpose tool run by someone who
/// could open the file with an editor anyway. The root is a HOST's tool,
/// passed in its grants (<see cref="Grants"/>).
///
/// WHAT IT DEFENDS AGAINST, precisely. A path that climbs out with
/// `..`, an absolute path to anywhere else, and a symbolic link
/// anywhere along the way — every existing component is resolved to its
/// final target before the comparison, so a link planted mid-path
/// cannot smuggle the destination out. What it does NOT defend against
/// is another process replacing a component with a link BETWEEN this
/// check and the open that follows it. Closing that needs the operating
/// system (openat2, O_NOFOLLOW) rather than a path comparison; the check
/// here is a boundary, not a defence against a hostile process sharing
/// the root.
///
/// NAMES COMPARE AS THE VOLUME COMPARES THEM. On a volume that tells
/// case apart, a sibling folder whose name differs from the root's only
/// in case is another folder, and is outside. On one that does not, the
/// root written in another case is the root. Which kind of volume holds
/// the root is found once, when the root is made.
/// </summary>
public sealed class FileRoot
{
    static readonly char[] Separators = { System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar };

    /// <summary>The root as the host gave it.</summary>
    public string Given { get; }

    /// <summary>The root resolved: absolute, with links resolved and any
    /// trailing separator off.</summary>
    public string Path { get; }

    /// <summary>Whether the root's volume tells names apart by case.</summary>
    public bool CaseSensitive { get; }

    StringComparison Compare => CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    FileRoot(string given, string path, bool caseSensitive)
    {
        Given = given;
        Path = path;
        CaseSensitive = caseSensitive;
    }

    /// <summary>A root as the engine will hold it, or null when there is
    /// none. A root that is itself a link is resolved here, once, so every
    /// later comparison is against the real place.</summary>
    public static FileRoot? Of(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try
        {
            string real = System.IO.Path.TrimEndingDirectorySeparator(Real(System.IO.Path.GetFullPath(raw)));
            return new FileRoot(raw, real, SensitiveAt(real));
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // An unusable root is not a root. Treating it as absent
            // would silently drop the boundary, so it is kept as one
            // nothing can satisfy: no full path equals it or starts
            // with it and a separator.
            return new FileRoot(raw, "\0" + raw, caseSensitive: true);
        }
    }

    /// <summary>Whether the volume holding <paramref name="dir"/> tells
    /// names apart by case. Take the last component that has a letter
    /// with two cases. When its parent holds two names that differ from
    /// it only in case, the volume tells case apart. When it holds one,
    /// the component written in the other case is looked for: found, it
    /// is the same folder found without regard to case; not found, the
    /// volume tells case apart. A listing that cannot be read answers
    /// true, which can only make the boundary stricter.</summary>
    static bool SensitiveAt(string dir)
    {
        string root = System.IO.Path.GetPathRoot(dir) ?? "";
        string[] parts = dir[root.Length..].Split(Separators, StringSplitOptions.RemoveEmptyEntries);
        for (int k = parts.Length - 1; k >= 0; k--)
        {
            string flipped = Flip(parts[k]);
            if (flipped == parts[k]) continue;
            string parent = System.IO.Path.Combine(root, System.IO.Path.Combine(parts[..k]));
            string other = System.IO.Path.Combine(parent, flipped);
            try
            {
                int alike = 0;
                foreach (string e in Directory.EnumerateFileSystemEntries(parent))
                    if (string.Equals(System.IO.Path.GetFileName(e), parts[k], StringComparison.OrdinalIgnoreCase))
                        alike++;
                if (alike > 1) return true;
                return !Directory.Exists(other);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return true;
            }
        }
        // No letter anywhere in the path: nothing differs by case, and
        // the platform's habit decides.
        return !(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS());
    }

    static string Flip(string s)
    {
        char[] c = s.ToCharArray();
        for (int i = 0; i < c.Length; i++)
            c[i] = char.IsUpper(c[i]) ? char.ToLowerInvariant(c[i])
                 : char.IsLower(c[i]) ? char.ToUpperInvariant(c[i])
                 : c[i];
        return new string(c);
    }

    /// <summary>The path the runtime should actually use, or null when
    /// it lies outside the root. A RELATIVE path is resolved against the
    /// ROOT rather than against the process working directory, so a host
    /// need not chdir for the mill's own files to land in the right
    /// place.</summary>
    public string? Contain(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;

        string full;
        try { full = System.IO.Path.GetFullPath(path, Path); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        string real = System.IO.Path.TrimEndingDirectorySeparator(Real(full));
        if (real.Equals(Path, Compare)) return full;
        if (real.StartsWith(Path, Compare)
            && real.Length > Path.Length
            && Separators.Contains(real[Path.Length]))
            return full;
        return null;
    }

    /// <summary>Every existing component of a path, from the volume
    /// down, resolved to its final link target.
    ///
    /// Walking DOWN rather than resolving only the deepest existing
    /// ancestor is what closes the mid-path case: given root/a/b where
    /// `a` is a link out of the root and `b` exists through it, `b`
    /// itself is not a link and resolving only `b` would answer a path
    /// that still reads as being inside. Resolving `a` on the way past
    /// it does not.</summary>
    static string Real(string full)
    {
        string cur = System.IO.Path.GetPathRoot(full) ?? "";
        string rest = cur.Length == 0 ? full : full[cur.Length..];
        foreach (string part in rest.Split(Separators, StringSplitOptions.RemoveEmptyEntries))
        {
            cur = cur.Length == 0 ? part : System.IO.Path.Combine(cur, part);
            try
            {
                FileSystemInfo? target =
                    Directory.Exists(cur) ? Directory.ResolveLinkTarget(cur, returnFinalTarget: true)
                  : File.Exists(cur) ? File.ResolveLinkTarget(cur, returnFinalTarget: true)
                  : null;
                if (target != null) cur = target.FullName;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Not readable, or a link we are not allowed to follow.
                // The string form stands, which can only make the check
                // STRICTER — never looser — because an unresolved link
                // keeps the path where it appeared to be.
            }
        }
        return cur;
    }
}
