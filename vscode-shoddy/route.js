// Shoddy for VS Code — which mill is started, and whether one is, as
// plain logic. No `vscode` here, deliberately: everything this module
// decides is tested with `node --test vscode-shoddy/test/route.test.js`,
// with no editor running.

/** The mill the shoddy.millPath setting names, or '' when it names none.
 *  Only the user's own settings count. A workspace's settings travel with
 *  the workspace, and this extension starts the mill when a file is
 *  opened and when it is saved, so a value written there would be a
 *  program of the workspace author's choosing, started unasked.
 *  `inspected` is what `getConfiguration('shoddy').inspect('millPath')`
 *  returns: the value of each place a setting can be written. */
function userMill(inspected) {
    const own = inspected ? inspected.globalValue : undefined;
    return typeof own === 'string' ? own : '';
}

/** How to launch the mill, as {cmd, args, lib}, or null when no mill may
 *  be started. In a workspace that is not trusted none is: every route
 *  but the user's own setting runs a program the workspace could have
 *  supplied, and the mill reads the workspace's files either way. In a
 *  trusted one it is the mill the user's own settings name, else the
 *  mill the workspace has built, else the bundled one, else `mill` on
 *  PATH. `built` and `bundled` are those two routes, or null. */
function millRoute({ trusted, inspected, built, bundled }) {
    if (!trusted) return null;
    const own = userMill(inspected);
    if (own) return { cmd: own, args: [], lib: null };
    return built || bundled || { cmd: 'mill', args: [], lib: null };
}

module.exports = { userMill, millRoute };
