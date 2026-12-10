// MAINTAINER TOOL. Proves every mill.manifest still describes its mill.
//
//   node scripts/verify-manifests.js
//
// Needs the full mill, where `./build.sh build` puts it.
//
// A mill.manifest names the machines a mill is woven from, and a host reads
// it to know what it is embedding. It is GENERATED, which is exactly why it
// drifts: add a machine to a mill and the manifest goes on describing the
// mill as it was, silently, because nothing recompiles a JSON file.
//
// This was found the hard way. mills/pac-vt100/mill.manifest had lost
// julian from its machines section, and the only thing in the repository
// that noticed was the MAUI host lane's build - which nothing local ran and
// which CI then only ran when hosts/maui/** changed. A file in mills/ was
// breaking a lane in hosts/, and the two were connected by nothing that
// would ever fire.
//
// A MANIFEST THAT EXISTS MUST BE TRUE; a mill with no manifest is a mill no
// host embeds, and that is a legitimate state rather than an omission. So
// this checks the ones that are there and reports the count of those that
// are not, without inventing a rule that every mill needs one.

const { spawnSync } = require("child_process");
const fs = require("fs");
const path = require("path");
const root = path.resolve(__dirname, "..");

const millDir = path.join(root, "artifacts", "bin", "Shoddy.Mill", "release");
const mill = path.join(millDir, process.platform === "win32" ? "mill.exe" : "mill");
if (!fs.existsSync(mill)) {
    console.log("the mill is not built - build it first: "
        + "./build.sh build (./build.ps1 build on Windows)");
    process.exit(1);
}

// WHAT THE TRUTH DEPENDS ON. Whether an Include counts as a machine or
// as source to splice is decided by where the included file sits: inside
// one of the library folders SHODDYLIB names (each with its seeds/
// companion) it is a machine, anywhere else it is spliced. halifax and
// sparky reach the seeds by relative path into the checkout's
// machines/seeds/, so those are machines only when SHODDYLIB names the
// checkout's machines/. build.sh and build.ps1 export exactly that, and
// the xUnit manifest test sets it, so that is the truth the repository
// means. Judged without it, the seeds are source, the truth drops them,
// and a manifest regenerated that way fails ./build.sh test. Name it here
// so a bare run of this script and a build.sh run judge the same way.
const lib = path.join(root, "machines");
const env = { ...process.env, SHODDYLIB: lib };

const millsDir = path.join(root, "mills");
let bad = 0, checked = 0, without = [];

for (const entry of fs.readdirSync(millsDir, { withFileTypes: true })) {
    if (!entry.isDirectory()) continue;
    const dir = path.join(millsDir, entry.name);
    if (!fs.existsSync(path.join(dir, "mill.manifest"))) { without.push(entry.name); continue; }

    checked++;
    // Judged on the exit code alone, and both streams are kept: the mill
    // writes its drift report to stderr, and under Windows PowerShell a
    // redirected native stderr is not evidence of anything by itself.
    const r = spawnSync(mill, ["manifest", dir], { cwd: root, env, encoding: "utf8" });
    if ((r.status ?? 1) !== 0) {
        console.log(`mills/${entry.name}/mill.manifest is stale:`);
        for (const line of `${r.stdout ?? ""}${r.stderr ?? ""}`.split(/\r?\n/)) {
            if (line.trim()) console.log(`    ${line.trim()}`);
        }
        // Under the same library, or the regenerated file is stale again
        // the moment build.sh judges it.
        console.log(`    regenerate it, with the library named as build.sh names it: `
            + `SHODDYLIB="${path.relative(root, lib)}" ${path.relative(root, mill)} manifest --write mills/${entry.name}`);
        bad++;
    }
}

console.log(`${checked} manifest(s) checked; ${without.length} mill(s) carry none `
    + `(${without.join(", ") || "-"}) - a mill no host embeds needs no manifest`);
console.log(bad === 0 ? "EVERY MANIFEST DESCRIBES ITS MILL" : bad + " stale manifest(s)");
process.exit(bad === 0 ? 0 : 1);
