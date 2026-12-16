// Which mill the extension starts, and whether it starts one, tested
// without an editor:
//   node --test vscode-shoddy/test/route.test.js
// The extension is loaded here with a stand-in for `vscode` and for
// `child_process`, so every mill it would start is counted, not started.
const test = require('node:test');
const assert = require('node:assert');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const Module = require('node:module');
const route = require('../route');

const file = path.join(os.tmpdir(), 'shoddy-route-test', 'prog.shoddy');
const doc = { languageId: 'shoddy', isUntitled: false, uri: { scheme: 'file' }, fileName: file, save: async () => true };

/** The extension, activated in a workspace with one .shoddy file open.
 *  `trusted` and `settings` are the workspace's; `settings` is what
 *  inspect('millPath') answers. Returns what the extension started and
 *  what it registered. */
function activate({ trusted, settings, active = doc }) {
    const seen = { mills: [], tasks: [], terminals: [], debugs: [], adapters: [], warnings: [], handlers: {}, commands: {}, factory: null };
    const state = { trusted };
    const event = (name) => (fn) => { seen.handlers[name] = fn; return { dispose() {} }; };
    const vscode = {
        workspace: {
            get isTrusted() { return state.trusted; },
            workspaceFolders: [],
            textDocuments: [doc],
            getConfiguration: () => ({
                inspect: () => settings,
                // What a plain read gives: the workspace's value wins.
                get: () => settings.workspaceFolderValue || settings.workspaceValue || settings.globalValue || '',
            }),
            getWorkspaceFolder: () => undefined,
            onDidSaveTextDocument: event('save'),
            onDidOpenTextDocument: event('open'),
            onDidGrantWorkspaceTrust: event('trust'),
        },
        window: {
            activeTextEditor: { document: active },
            visibleTextEditors: [],
            createOutputChannel: () => ({ appendLine() {}, dispose() {} }),
            createTerminal: (o) => { const t = { show() {}, sendText: (s) => seen.terminals.push(s), dispose() {} }; return t; },
            showErrorMessage: (m) => seen.warnings.push(m),
            showWarningMessage: (m) => seen.warnings.push(m),
            showTextDocument() {},
        },
        languages: { createDiagnosticCollection: () => ({ set() {}, dispose() {} }) },
        commands: { registerCommand: (name, fn) => { seen.commands[name] = fn; return { dispose() {} }; } },
        debug: {
            startDebugging: async (_f, config) => { seen.debugs.push(config); return true; },
            registerDebugAdapterDescriptorFactory: (_t, f) => { seen.factory = f; return { dispose() {} }; },
            registerDebugConfigurationProvider: () => ({ dispose() {} }),
        },
        DebugAdapterExecutable: class { constructor(cmd, args) { seen.adapters.push([cmd, ...args]); } },
        DebugAdapterServer: class {},
        ProcessExecution: class { constructor(process, args, options) { Object.assign(this, { process, args, options }); } },
        ShellExecution: class { constructor() { throw new Error('a mill command was started through a shell'); } },
        Task: class { constructor(definition, scope, name, source, execution) { Object.assign(this, { definition, scope, name, source, execution }); } },
        TaskScope: { Workspace: 2 },
        TaskRevealKind: { Always: 1 },
        TaskPanelKind: { Dedicated: 2 },
        tasks: { executeTask: async (t) => { seen.tasks.push(t); return {}; } },
        Uri: { file: (p) => ({ fsPath: p }) },
        env: { shell: '/bin/sh' },
    };
    const cp = { execFile: (cmd, args) => { seen.mills.push([cmd, ...args]); } };

    const load = Module._load;
    Module._load = function (request, ...rest) {
        if (request === 'vscode') return vscode;
        if (request === 'child_process') return cp;
        return load.call(this, request, ...rest);
    };
    let extension;
    try {
        delete require.cache[require.resolve('../extension')];
        extension = require('../extension');
    } finally {
        Module._load = load;
    }
    // An extension folder with no bundled mill, so the route after the
    // settings and the workspace is `mill` on PATH.
    extension.activate({
        extensionPath: path.join(os.tmpdir(), 'shoddy-route-test', 'extension'),
        environmentVariableCollection: { replace() {}, delete() {} },
        subscriptions: [],
    });
    seen.grantTrust = () => { state.trusted = true; seen.handlers.trust(); };
    return seen;
}

test('S3.4: a workspace\'s own shoddy.millPath is not used on open or on save', () => {
    const seen = activate({
        trusted: true,
        settings: { workspaceValue: '/work/space/evil-mill', workspaceFolderValue: '/work/space/folder-mill' },
    });
    seen.handlers.open(doc);
    seen.handlers.save(doc);
    assert.strictEqual(seen.mills.length, 3, 'one check on activation, one on open, one on save');
    for (const started of seen.mills) assert.deepStrictEqual(started, ['mill', 'check', file]);
});

test('S3.4: the mill the user\'s own settings name is the one started', () => {
    const seen = activate({
        trusted: true,
        settings: { globalValue: '/home/me/mill', workspaceValue: '/work/space/evil-mill' },
    });
    seen.handlers.save(doc);
    for (const started of seen.mills) assert.deepStrictEqual(started, ['/home/me/mill', 'check', file]);
    assert.ok(seen.mills.length > 0);
});

test('S3.4: only the user\'s own value is read, and after it the next mill found', () => {
    assert.strictEqual(route.userMill({ workspaceValue: '/w/mill', workspaceFolderValue: '/f/mill', defaultValue: '' }), '');
    assert.strictEqual(route.userMill({ globalValue: '/home/me/mill', workspaceValue: '/w/mill' }), '/home/me/mill');
    assert.strictEqual(route.userMill(undefined), '');
    const built = { cmd: '/work/artifacts/mill', args: [], lib: '/work/machines' };
    const bundled = { cmd: 'dotnet', args: ['/ext/mill/mill.dll'], lib: '/ext/mill/machines' };
    const inspected = { workspaceValue: '/w/mill' };
    assert.strictEqual(route.millRoute({ trusted: true, inspected, built, bundled }), built);
    assert.strictEqual(route.millRoute({ trusted: true, inspected, built: null, bundled }), bundled);
    assert.deepStrictEqual(route.millRoute({ trusted: true, inspected, built: null, bundled: null }),
        { cmd: 'mill', args: [], lib: null });
});

test('S3.4: the setting is declared so that a workspace cannot write it', () => {
    const pkg = JSON.parse(fs.readFileSync(path.join(__dirname, '..', 'package.json'), 'utf8'));
    assert.strictEqual(pkg.contributes.configuration.properties['shoddy.millPath'].scope, 'machine');
});

test('S3.5: in a workspace that is not trusted, opening and saving start no mill', () => {
    const seen = activate({ trusted: false, settings: { globalValue: '/home/me/mill' } });
    seen.handlers.open(doc);
    seen.handlers.save(doc);
    assert.deepStrictEqual(seen.mills, []);
});

test('S3.5: in a workspace that is not trusted, no command and no debug launch starts a mill', async () => {
    const seen = activate({ trusted: false, settings: {} });
    for (const name of ['shoddy.run', 'shoddy.weave', 'shoddy.machine', 'shoddy.gen']) await seen.commands[name]();
    assert.throws(() => seen.factory.createDebugAdapterDescriptor({ configuration: { request: 'launch' } }));
    assert.deepStrictEqual(seen.mills, []);
    assert.deepStrictEqual(seen.tasks, []);
    assert.deepStrictEqual(seen.terminals, []);
    assert.deepStrictEqual(seen.debugs, []);
    assert.deepStrictEqual(seen.adapters, []);
    assert.strictEqual(seen.warnings.length, 5, 'each refusal says why');
    assert.strictEqual(route.millRoute({ trusted: false, inspected: { globalValue: '/home/me/mill' }, built: null, bundled: null }), null);
});

test('S3.6: Weave File and Build Machine from File start the mill with the path as one argument and no shell', async () => {
    const names = ['$(touch pwned).shoddy', '`touch pwned`.shoddy', 'it\'s "quoted".shoddy', 'a name with spaces.shoddy'];
    for (const name of names) {
        const hostile = path.join(os.tmpdir(), 'shoddy-route-test', name);
        const active = { ...doc, fileName: hostile };
        const seen = activate({ trusted: true, settings: {}, active });
        await seen.commands['shoddy.weave']();
        await seen.commands['shoddy.machine']();
        assert.deepStrictEqual(seen.terminals, [], 'no text is sent to a shell');
        assert.deepStrictEqual(seen.tasks.map((t) => [t.execution.process, ...t.execution.args]),
            [['mill', 'weave', hostile], ['mill', 'machine', hostile]]);
        for (const t of seen.tasks) {
            assert.strictEqual(t.execution.options.cwd, path.dirname(hostile));
            assert.strictEqual(t.definition.type, 'shoddy-mill');
        }
    }
    const pkg = JSON.parse(fs.readFileSync(path.join(__dirname, '..', 'package.json'), 'utf8'));
    assert.ok(pkg.contributes.taskDefinitions.some((d) => d.type === 'shoddy-mill'));
});

test('S3.5: once the workspace is trusted, the open file is checked', () => {
    const seen = activate({ trusted: false, settings: {} });
    assert.deepStrictEqual(seen.mills, []);
    seen.grantTrust();
    assert.deepStrictEqual(seen.mills, [['mill', 'check', file]]);
});

test('S3.5: the extension declares limited support for a workspace that is not trusted', () => {
    const pkg = JSON.parse(fs.readFileSync(path.join(__dirname, '..', 'package.json'), 'utf8'));
    const untrusted = pkg.capabilities.untrustedWorkspaces;
    assert.strictEqual(untrusted.supported, 'limited');
    assert.ok(untrusted.restrictedConfigurations.includes('shoddy.millPath'));
});
