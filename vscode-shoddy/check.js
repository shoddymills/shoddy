// Shoddy for VS Code — the type checker's messages, as plain logic.
// No `vscode` here, deliberately: everything this module decides is
// tested with `node --test vscode-shoddy/test`, with no editor running.
// The messages themselves are the mill's: `mill check FILE` prints each
// on stderr as `file:line:column: error: text`, the form every build
// prints, and the Problems panel shows exactly those.

/** One line of `mill check` output, or null for a line that is not a
 *  message. Line and column are as the mill gives them, counted from 1.
 *  The file is everything before the last `:line:column: error: `, so a
 *  Windows path with its drive letter is read whole. */
function parseLine(line) {
    const m = /^(.+):(\d+):(\d+): error: (.*)$/.exec(line.replace(/\r$/, ''));
    if (!m) return null;
    return { file: m[1], line: Number(m[2]), column: Number(m[3]), text: m[4] };
}

/** Every message in `mill check` output, in the order printed. */
function parseOutput(text) {
    return String(text || '').split('\n').map(parseLine).filter((m) => m !== null);
}

/** What the Problems panel holds. A check of one source can place
 *  messages in the files it includes, and two sources can include the
 *  same file, so each file shows the messages of every source whose last
 *  check placed one there, each once. A source's newer check replaces
 *  its older one, so a corrected file's messages leave the panel. */
class Problems {
    constructor() {
        /** source -> (file -> messages) from that source's last check. */
        this.bySource = new Map();
    }

    /** Record a check of `source`. Returns every file whose messages may
     *  have changed, each with what it now holds (empty to clear). */
    update(source, messages) {
        const before = this.bySource.get(source) || new Map();
        const after = new Map();
        for (const m of messages) {
            if (!after.has(m.file)) after.set(m.file, []);
            after.get(m.file).push(m);
        }
        if (after.size === 0) this.bySource.delete(source);
        else this.bySource.set(source, after);
        const touched = new Set([...before.keys(), ...after.keys()]);
        const changed = new Map();
        for (const file of touched) changed.set(file, this.messagesFor(file));
        return changed;
    }

    /** The messages a file shows, from every source, each once. */
    messagesFor(file) {
        const seen = new Set();
        const out = [];
        for (const byFile of this.bySource.values()) {
            for (const m of byFile.get(file) || []) {
                const key = `${m.line}:${m.column}:${m.text}`;
                if (seen.has(key)) continue;
                seen.add(key);
                out.push(m);
            }
        }
        return out;
    }
}

module.exports = { parseLine, parseOutput, Problems };
