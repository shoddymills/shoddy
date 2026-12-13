// The type checker's messages in the editor, tested without an editor:
//   node --test vscode-shoddy/test
// The messages are the mill's own `mill check` output, whose form is
// tested with the mill (src/Shoddy.Tests/TypeCheckerTests.cs, S5).
const test = require('node:test');
const assert = require('node:assert');
const check = require('../check');

const prog = '/work/space/prog.shoddy';
const lib = '/work/space/lib.shoddy';
const other = '/work/space/other.shoddy';

test('each message is read at its file, line and column, as mill check printed it', () => {
    const out = `${prog}:5:11: error: expected String, found Number\n` +
        `${prog}:8:5: error: field LANDED is declared in Types A and B. Annotate the argument so its Type is known\n`;
    assert.deepStrictEqual(check.parseOutput(out), [
        { file: prog, line: 5, column: 11, text: 'expected String, found Number' },
        { file: prog, line: 8, column: 5, text: 'field LANDED is declared in Types A and B. Annotate the argument so its Type is known' },
    ]);
});

test('a Windows path keeps its drive letter, and a CRLF line its text', () => {
    assert.deepStrictEqual(check.parseLine('C:\\work\\prog.shoddy:2:1: error: unknown word NOWHERE\r'),
        { file: 'C:\\work\\prog.shoddy', line: 2, column: 1, text: 'unknown word NOWHERE' });
});

test('a clean check is no messages, and a line that is not one is skipped', () => {
    assert.deepStrictEqual(check.parseOutput(''), []);
    assert.deepStrictEqual(check.parseOutput('lint: a warning\n'), []);
});

test('a corrected file\'s messages leave the panel', () => {
    const p = new check.Problems();
    const bad = check.parseOutput(`${prog}:5:11: error: expected String, found Number\n`);
    assert.deepStrictEqual([...p.update(prog, bad)], [[prog, bad]]);
    assert.deepStrictEqual([...p.update(prog, [])], [[prog, []]]);
    assert.deepStrictEqual(p.messagesFor(prog), []);
});

test('a message in an included file is shown there, and cleared with its source', () => {
    const p = new check.Problems();
    const inLib = check.parseOutput(`${lib}:3:1: error: expected Number, found String\n`);
    assert.deepStrictEqual(p.update(prog, inLib).get(lib), inLib);
    assert.deepStrictEqual(p.update(prog, []).get(lib), []);
});

test('two sources that include one file show its message once, until both are corrected', () => {
    const p = new check.Problems();
    const inLib = check.parseOutput(`${lib}:3:1: error: expected Number, found String\n`);
    p.update(prog, inLib);
    p.update(other, inLib);
    assert.deepStrictEqual(p.messagesFor(lib), inLib);
    assert.deepStrictEqual(p.update(prog, []).get(lib), inLib);
    assert.deepStrictEqual(p.update(other, []).get(lib), []);
});
