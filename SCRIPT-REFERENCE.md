# Script Reference

Every build and release script in this repository, with the commands each one accepts and the arguments those commands take. Every script is PowerShell (`.ps1`) and runs under PowerShell 7 (pwsh) on Windows, macOS and Linux. Compiled from the scripts themselves on 2026-12-15.

Conventions shared by every script:

- A command is the first positional argument. Where a default is shown, running the script with no arguments runs that command.
- A flag is a PowerShell parameter, spelled as shown (`-Yes`, `-Draft`, `-List`), and may appear anywhere on the line.
- `mill` below means the built toolchain at `artifacts/bin/Shoddy.Mill/release/mill` (`mill.exe` on Windows).
- Every mill and tutorial script moves into its own folder with `Push-Location` and returns with `Pop-Location` on every way out, so relative paths in the tables are relative to the script's folder unless the row says otherwise, and the caller's shell is left where it was.
- A native program is judged on its exit code alone. Its standard error output never stops a script.
- An unknown command prints a usage line to stderr and exits 2 (the two `hosts/` lanes exit 1).

## All scripts

| Script | Role | Commands |
| --- | --- | --- |
| [build.ps1](build.ps1) | Root build wrapper for the toolchain, suites and VS Code extension | `all`, `build`, `machines`, `test`, `check`, `prove`, `reproducible`, `run`, `weave`, `stage`, `vsix`, `install`, `clean`, `help` |
| [scripts/shoddy-branch.ps1](scripts/shoddy-branch.ps1) | Maintainer: cut, sync and land branches | `feature`, `bug`, `sync`, `land` |
| [scripts/shoddy-commit.ps1](scripts/shoddy-commit.ps1) | Maintainer: stage everything and commit | flags only: `-Message`, `-Force` |
| [scripts/shoddy-display.ps1](scripts/shoddy-display.ps1) | Maintainer: run the windowed suites CI cannot | (run), flag `-List` |
| [scripts/shoddy-make-sitemap.ps1](scripts/shoddy-make-sitemap.ps1) | Regenerate the docs sitemap | positional: `[DOCSDIR] [BASEURL]` |
| [scripts/shoddy-mill-common.ps1](scripts/shoddy-mill-common.ps1) | Library dot-sourced by every mill script; not run directly | `$Repo`, `$Mill`, `Invoke-Native`, `Assert-Mill`, `Invoke-Live`, `Invoke-Weave` |
| [scripts/shoddy-pr.ps1](scripts/shoddy-pr.ps1) | Maintainer: push the branch and open a pull request | flags only: `-Draft`, `-Title`, `-Web` |
| [scripts/shoddy-ship.ps1](scripts/shoddy-ship.ps1) | Maintainer: tag a release on main and push the tag | positional: `X.Y.Z`, flag `-Yes` |
| [scripts/shoddy-status.ps1](scripts/shoddy-status.ps1) | Maintainer: read-only report of where the work is | positional: `[X.Y.Z]` |
| [hosts/maui/build.ps1](hosts/maui/build.ps1) | MAUI lane | `build`, `test`, `run`, `release` |
| [hosts/mcp/build.ps1](hosts/mcp/build.ps1) | MCP lane (Sparky server) | `build`, `test`, `run`, `release`, `publish`, `install` |
| [mills/demographics/build.ps1](mills/demographics/build.ps1) | Demographics mill | `build`, `train`, `run`, `test`, `clean` |
| [mills/devils-dust/build.ps1](mills/devils-dust/build.ps1) | Devil's Dust mill | `run`, `test` |
| [mills/emley-moor/build.ps1](mills/emley-moor/build.ps1) | Emley Moor web server mill | `run`, `test`, `build`, `clean` |
| [mills/halifax/build.ps1](mills/halifax/build.ps1) | Halifax calculator mill | `run`, `test`, `demo`, `build` |
| [mills/invaders/build.ps1](mills/invaders/build.ps1) | Invaders mill | `run`, `test` |
| [mills/iris/build.ps1](mills/iris/build.ps1) | Iris mill | `build`, `train`, `run`, `test`, `clean` |
| [mills/mungo-caverns/build.ps1](mills/mungo-caverns/build.ps1) | Mungo Caverns mill | `run`, `test` |
| [mills/oregon/build.ps1](mills/oregon/build.ps1) | Oregon Trail mill | `run`, `test` |
| [mills/pac-vt100/build.ps1](mills/pac-vt100/build.ps1) | Pac VT100 mill | `run`, `test` |
| [mills/simplex-from-mps/build.ps1](mills/simplex-from-mps/build.ps1) | Simplex from MPS mill | `build`, `run`, `test`, `clean` |
| [mills/sophie/build.ps1](mills/sophie/build.ps1) | Sophie mill (BBC BASIC II) | `run`, `test`, `build` |
| [mills/sparky/build.ps1](mills/sparky/build.ps1) | Sparky mill (the dictionary under the MCP server) | `run`, `test`, `build` |
| [mills/tally/build.ps1](mills/tally/build.ps1) | Tally mill | `run`, `capture`, `test`, `build`, `clean` |
| [mills/thornle/build.ps1](mills/thornle/build.ps1) | Thornle mill | `run`, `short`, `test` |
| [mills/weather-glass/build.ps1](mills/weather-glass/build.ps1) | Weather Glass mill | `run`, `test`, `build`, `clean` |
| [tutorials/spiro/build.ps1](tutorials/spiro/build.ps1) | Spirograph tutorial | `run`, `test` |

## build.ps1 (repository root)

Wrapper around `dotnet build`. Moves to its own folder first, and sets `SHODDYLIB=<repo>/machines` so every mill resolves machines from the checkout. Default command: `help`. Every native program it runs gets a closed standard input (`$null |`), so a suite that asks for input sees end-of-file instead of hanging.

| Command | Arguments | What it does |
| --- | --- | --- |
| `help` | | Prints the comment block at the top of the script. |
| `all` | `[patch]`, `[minor]`, `[major]` or `[X.Y.Z]` | Runs `clean`, then `test`, then `vsix` with the same optional argument, as functions in one run. A failing step exits and stops the chain. release.yml runs `all X.Y.Z` with the tag's version. |
| `build`, `machines` | | `dotnet build src/Shoddy.Mill -c Release`. Builds the toolchain and the machine library in one go. |
| `test` | | Runs `build`, then: `dotnet test src/Shoddy.Tests` with a `.trx` under `artifacts/test-results`; every `CORE_SUITES` suite from `scripts/suites.mjs`; `tst/net-demo.shoddy` with `--allow-net`; `tutorials/spiro/build.ps1 test` with `MILL` set to the built mill; `tst/sinq-demo.shoddy`; every `MACHINE_SUITES` suite, then `tst/isamtest.shoddy` and `tst/isamdump.shoddy DELETE` in a scratch folder under the system temp folder, which is removed afterwards; then `build.ps1 test` in every folder under `mills/`, failing if a folder has no `build.ps1`; then `node scripts/verify-manifests.js` and `node scripts/verify-headless.js`. This is CI's core job. |
| `check` | | Read-only. Runs `node scripts/<gate>.js` for `verify-docs`, `verify-errors`, `verify-permissions --check`, `verify-host-blind`, `verify-suites` and `verify-lanes`, then `node --test` on `vscode-shoddy/test/launch.test.js`, `check.test.js` and `route.test.js`. Exactly CI's checks job. To stage a missing execute bit, run `node scripts/verify-permissions.js` without `--check`. |
| `prove` | | **The release proof.** Needs `vsce`, and stops first with the install command if it is missing. Sets `SHODDY_CI=1`: locked restore and CI build settings, as on the runner. Then, in CI's order: `check`, `test`, `reproducible`, the MCP lane's `build`, `test`, `release` and `publish 0.0.1`, and `vsix 0.0.1` (the package is deleted afterwards). On Windows it then runs the MAUI lane's `build`, `test` and `release`. Where the session is interactive and has a display (Windows, macOS, or `DISPLAY` or `WAYLAND_DISPLAY` set) it runs `scripts/shoddy-display.ps1`. Ends with a `PROVED` line and a `NOT PROVED ON THIS MACHINE` line for each part it cannot run: always the headless container, the MAUI lane off Windows, and the display suites without a display. If the tree was clean before and after, it writes `artifacts/proved/<commit>`, which `shoddy-pr` reads. If the tree had changes at the start, it records nothing. If the run itself changed the tree, it lists the changes and exits 1. |
| `reproducible` | | Removes `artifacts/`, builds, removes it again and builds again, then compares SHA-256 sums of every DLL under `artifacts/bin`. Fails with the difference if they differ. CI's core job calls this. |
| `run` | `[--allow-net] [--no-window] [--no-lint] [--lint-verbose] FILE.shoddy [ARGS...]` | Runs `build`, then `mill run` with the switches and file. Switches must come before the file. Anything after the file reaches the program through `Args`. Any other `--` switch is refused with exit 2. Missing file: usage, exit 2. |
| `weave` | `FILE.shoddy` | Runs `build`, then `mill weave FILE.shoddy`. Missing file: usage, exit 2. |
| `stage` | `[X.Y.Z]` | Removes `vscode-shoddy/mill` and `vscode-shoddy/machines`, then `dotnet publish src/Shoddy.Mill -c Release -o vscode-shoddy/mill -p:SatelliteResourceLanguages=en`, adding `-p:Version=X.Y.Z` when given. Copies `THIRD-PARTY-NOTICES.md` and `AUTHORSHIP.md` into `vscode-shoddy/` and prints the staged size. |
| `vsix` | `[patch]`, `[minor]`, `[major]` or `[X.Y.Z]` | Needs `vsce` on PATH (reported, never installed; CI pins 3.2.1). With an exact version: `stage X.Y.Z`, then in `vscode-shoddy/` copies `package.json` to `artifacts/package.json.unstamped`, stamps the version into `package.json`, runs `vsce package`, and moves the copy back on every way out. If a copy is already there from an interrupted run, it stops and says how to put it back. With a bump word: `stage`, then `vsce package <word> --no-git-tag-version`. With nothing: `stage`, then `vsce package`. With no argument or an exact version, it then checks `vscode-shoddy/vscode-shoddy-<version>.vsix` exists, and exits 1 if not. |
| `install` | `[X.Y.Z]` | Needs the `code` CLI on PATH. Installs `vscode-shoddy/vscode-shoddy-X.Y.Z.vsix` with `code --install-extension --force`. With no version, reads it from `vscode-shoddy/package.json`. A version that is not X.Y.Z exits 2. Refuses if that exact package has not been built. |
| `clean` | | Removes `artifacts/`, `vscode-shoddy/mill`, `vscode-shoddy/machines`, and every `bin` folder under `machines/`, `mills/`, `proofs/`, `tst/` and `tutorials/` (where `mill weave` and `mill machine` write). |

## scripts/shoddy-branch.ps1

Creates and deletes branches, locally and on origin. Never merges. Runs from anywhere inside the repo. Before any command it checks: inside a git repository, no merge in progress, no unstaged changes, no staged changes.

| Command | Arguments | What it does |
| --- | --- | --- |
| `feature` | `NAME` | Fetches with `--prune`; refuses if `feature/NAME` exists locally or on origin; checks out `main`, `pull --ff-only origin main`, `checkout -b feature/NAME`, `push -u origin feature/NAME`. A leading `feature/` on NAME is stripped. NAME may use letters, digits, `.`, `_`, `-`. |
| `bug` | `NAMENN` | Same cut as `feature`, for `bug/NAMENN`. NAME must end in two digits, numbered per origin feature (for example `pudsey01`). A leading `bug/` is stripped. |
| `sync` | | From a `feature/*` or `bug/*` branch only. Fetches, then `git merge origin/main -m "Merge main into <branch>"`. Exits 0 with a message if nothing is behind. |
| `land` | `[-Yes]` | From a `feature/*` or `bug/*` branch only. Fetches, then asks `gh pr view <branch>` for the PR state: `MERGED` proceeds, `OPEN` or `CLOSED` refuses. Without gh or a PR, treats the branch as merged if every commit is reachable from `origin/main`. If unconfirmed, prompts `y/N`; under `-Yes` it refuses instead. Then `checkout main`, `pull --ff-only origin main`, `branch -D <branch>`, and `push origin --delete <branch>` if origin still has it. |

A failed check exits 1. An unknown or missing command prints the usage and exits 2.

## scripts/shoddy-commit.ps1

Stages everything and commits. Pushes nothing. Runs from anywhere inside the repo and moves to the repository root.

| Flag | Arguments | What it does |
| --- | --- | --- |
| `-Message` | `"what changed"` | Required. The commit message. A blank message is refused. |
| `-Force` | | Allows a commit on `main` or `master`, which is otherwise refused. |

Behaviour: refuses when a merge is in progress or when the tree is clean. Before `git add -A` it runs `git add --chmod=+x` on every untracked file whose first two bytes are `#!`, so new scripts are committed executable. Then `git commit -m "<message>"`.

## scripts/shoddy-display.ps1

Runs the suites excluded from CI because they open a real window. The list is read from `TST_EXCLUSIONS` in `scripts/suites.mjs`, taking every entry whose reason starts with "needs a real display".

| Command | Arguments | What it does |
| --- | --- | --- |
| (none) | | Sets `SHODDYLIB=<repo>/machines`, as `build.ps1` does. For each suite, `mill --no-window run tst/<suite>.shoddy`. Continues past failures and lists them at the end, exiting 1 if any failed. Refuses up front when the session is not interactive, and when the mill is not built. |
| `-List` | | Prints `tst/<suite>.shoddy` for each display suite and exits 0. |

## scripts/shoddy-make-sitemap.ps1

Writes `<DOCSDIR>/sitemap.xml` with one `<url>` per `*.html` under DOCSDIR except `404.html`. `index.html` becomes its directory URL. `<lastmod>` is the file's last git commit date, falling back to the file's modified time when it is dirty or untracked. Entries are sorted in byte order and the file is written with LF line ends and no byte order mark, so every platform writes the same file. The Pages workflow runs it.

| Argument | Default | What it is |
| --- | --- | --- |
| `DOCSDIR` (position 1) | `docs` | The folder to scan and write the sitemap into. |
| `BASEURL` (position 2) | `https://shoddymills.github.io/shoddy/` | The prefix for every `<loc>`. |

## scripts/shoddy-mill-common.ps1

Not run directly. Every `mills/*/build.ps1` dot-sources it after `Push-Location` into its own folder, with `$MillDir` set to its own folder. Scripts with **live** targets capture `$OrigLocation` before the `Push-Location`.

| Provides | Arguments | What it does |
| --- | --- | --- |
| `$Repo` | | `$MillDir/../..`, the repository root. |
| `$Mill` | | `$Repo/artifacts/bin/Shoddy.Mill/release/mill` (`mill.exe` on Windows). |
| `SHODDYLIB` | | Set in the environment to `$Repo/machines`. |
| `Invoke-Native` | `{ scriptblock }` | Runs the block, then exits with its code if that code is not 0. |
| `Assert-Mill` | | Runs the repo root's `./build.ps1 build`. |
| `Invoke-Live` | `LOCATION { scriptblock }` | Runs the block from LOCATION, the folder the user invoked the script from, and returns to the mill's folder after. The caller reads the exit code. |
| `Invoke-Weave` | `SOURCES` | Runs `Assert-Mill`, then `mill weave` on each source. Output lands in the mill's `bin/`. |

## scripts/shoddy-pr.ps1

Pushes the current branch and opens a pull request. Never merges. Requires `gh` installed and authenticated, a clean tree, a `feature/*` or `bug/*` branch, and at least one commit beyond `origin/main`.

| Flag | Arguments | What it does |
| --- | --- | --- |
| `-Draft` | | Adds `--draft` to `gh pr create`. |
| `-Title` | `"..."` | Sets the PR title. Default: the subject of the first commit on the branch, or the branch name. |
| `-Web` | | Opens the pull request in a browser afterwards with `gh pr view --web`. |

Behaviour: fetches, warns if `main` has moved, lists the commits, then `git push -u origin <branch>`. If an OPEN PR exists for the branch it prints that PR and exits 0; a MERGED or CLOSED one is ignored. Otherwise `gh pr create --base main --head <branch> --title <title> --body-file <generated body>`. The body lists the commits and states whether `./build.ps1 prove` passed on HEAD, read from `artifacts/proved/<commit>`.

## scripts/shoddy-ship.ps1

Cuts a release by tagging `main` and pushing the tag. Those are its only two mutating operations; everything else is a refusal. Moves to the repository root first.

| Argument | Required | What it is |
| --- | --- | --- |
| `X.Y.Z` (position 1) | yes | An exact three-part version. Pre-release and build suffixes are refused. The tag is `vX.Y.Z`. |
| `-Yes` | no | Skips the `Tag and push? (y/N)` prompt. |

Checks in order: valid version; inside a repository with no merge in progress; `git fetch --prune --tags` succeeds; on `main`; clean tree; level with `origin/main`; `vX.Y.Z` does not exist locally or on origin; `release-notes/vX.Y.Z.md` exists and is committed; `gh` is installed; `gh run list --workflow ci.yml --commit HEAD` answers, has at least one run, and every run is completed with conclusion `success`. Any failed check exits 1. It then prints the tag, commit, notes, previous tag and a reminder that CI cannot run the display suites, and asks. Then `git tag -a vX.Y.Z -m vX.Y.Z` and `git push origin vX.Y.Z`. If the push fails it says the tag exists only locally and how to delete it.

## scripts/shoddy-status.ps1

Read-only report of where the work sits in the release procedure. The only thing it writes is remote-tracking refs, because it fetches. If the fetch fails it still reports, and says which lines come from local refs. Exits 0 once it starts reporting.

| Argument | Required | What it is |
| --- | --- | --- |
| `X.Y.Z` (position 1) | no | When given, also reports whether `release-notes/vX.Y.Z.md` is committed and whether tag `vX.Y.Z` is free, and whether the version is ready to ship. |

Rows reported: `branch`, `commits` (ahead and behind `origin/main`), `pushed`, `review` (PR state via gh), `proven` (ci.yml's runs on HEAD, by the same rule `shoddy-ship` refuses by), `notes`, `tag`, `released` (latest reachable tag), and `next`, the first unmet step. Exits 1 only when not inside a repository or the version is malformed.

## hosts/maui/build.ps1

Default command: `build`. Unknown command exits 1. Moves to its own folder first.

| Command | Arguments | What it does |
| --- | --- | --- |
| `build` | | `dotnet build ShoddyMaui.slnx` (Debug). |
| `test` | | `dotnet test Shoddy.Maui.Tests`. |
| `run` | | `dotnet build shoddy-reckoner`, then `dotnet run --project shoddy-reckoner --no-build`. Launches the Reckoner app. |
| `release` | | `dotnet build ShoddyMaui.slnx -c Release`, then `node scripts/verify-closure.js reckoner`: no perch, and the woven core and machine library present. |

## hosts/mcp/build.ps1

Always runs the repo root's `./build.ps1 build` first, so the mill's own suite has a mill. Default command: `build`. Unknown command exits 1.

| Command | Arguments | What it does |
| --- | --- | --- |
| `build` | | `dotnet build Sparky.slnx` (Debug). |
| `test` | | `dotnet test Shoddy.Mcp.Tests`. |
| `run` | | `dotnet build sparky`, then `dotnet run --project sparky --no-build`. Starts the MCP server on stdin/stdout; it waits for a JSON-RPC message and looks idle. |
| `release` | | `dotnet build Sparky.slnx -c Release`, then `node scripts/verify-closure.js sparky`: no window, audio, toolchain or third-party protocol package in the closure. |
| `publish` | `[V]` | For each of `win-x64`, `win-arm64`, `linux-x64`, `osx-x64`, `osx-arm64`: `dotnet publish sparky -c Release -r <rid> --self-contained -p:ShoddyRidPublish=true [-p:Version=V] -o artifacts/publish/sparky/<rid>`. Single-file comes from `Sparky.csproj`; `ShoddyRidPublish` keeps these restores' lock files under `artifacts/`. Windows RIDs are zipped to `sparky[-V]-<rid>.zip` with `Compress-Archive`; the others are tarred with `tar -czf` to `sparky[-V]-<rid>.tar.gz`. Then `node scripts/verify-shipped.js sparky [V]` checks the archives, unpacks this platform's archive outside the repo, drives it over stdio, and with V checks it reports V. An archive cut on Windows cannot record the executable bit, so the unix archives a release attaches are cut on the Linux runner. |
| `install` | `[V]` | Publishes the single file for this machine's RID (`win-x64`, `win-arm64`, `osx-arm64`, `osx-x64`, `linux-x64` or `linux-arm64`) to `artifacts/publish/sparky-install/<rid>`, drives it over stdio and stops if it does not answer, then copies it to `SPARKY_HOME` (default `%LOCALAPPDATA%\Shoddy\sparky` on Windows, `~/.local/share/shoddy/sparky` elsewhere), moving any existing copy aside to `<name>.old` first, and sets the executable bit off Windows. If `claude` is on PATH, runs `claude mcp remove --scope user sparky`, then in the folder install was run from `claude mcp remove --scope project sparky` and `claude mcp add --scope project sparky -- <path> --root .`, which writes its `.mcp.json`. An absolute `SPARKY_ROOT` registers `--scope user` with `--root SPARKY_ROOT` instead (and creates it). Otherwise prints the command to register by hand. |

## Mill scripts (mills/*/build.ps1)

Every mill script moves into its own folder, dot-sources `scripts/shoddy-mill-common.ps1`, and calls `Assert-Mill` (the repo root's `./build.ps1 build`) before any `mill run`. Targets marked **live** run from the folder the user invoked the script from, so paths typed at a prompt or passed on the command line resolve there. `test`, `build` and `clean` always run from the mill's folder. Every `test` target closes standard input with `$null |`, so a suite that reads input sees end-of-file. A target that finishes without running a native program exits 0.

### mills/demographics/build.ps1

Default command: `build`.

| Command | Arguments | What it does |
| --- | --- | --- |
| `build` | | Weaves `demographics-train.shoddy` and `demographics.shoddy` into `bin/`. |
| `train` | | Builds, then `dotnet bin/demographics-train.dll`. Writes `dat/people-model.bin`; about nine minutes. |
| `run` | | Builds, then `dotnet bin/demographics.dll`. Predicts interactively. |
| `test` | | `mill run test.shoddy`. Grades the shipped model from source; does not train. |
| `clean` | | Removes `bin/*.dll` and `bin/*.json`. |

### mills/devils-dust/build.ps1

Default command: `run`.

| Command | Arguments | What it does |
| --- | --- | --- |
| `run` | | `mill run devils-dust.shoddy`. Opens a scribbler window; Q or Escape quits. |
| `test` | | `mill run test.shoddy`. Headless model checks. |

### mills/emley-moor/build.ps1

Default command: `run`.

| Command | Arguments | What it does |
| --- | --- | --- |
| `run` | | `mill run --allow-net emley-moor.shoddy`. Serves on `http://127.0.0.1:8080/`, loopback only. |
| `test` | | `mill run test.shoddy`. Routing tests; no network. |
| `build` | | `mill weave --allow-net emley-moor.shoddy` into `bin/`, so the woven program has the network. |
| `clean` | | Removes `bin/`. |

### mills/halifax/build.ps1

Default command: `run`.

| Command | Arguments | What it does |
| --- | --- | --- |
| `run` | | **live**: `mill run halifax.shoddy`. The calculator at a prompt. |
| `test` | | `mill run test.shoddy`. |
| `demo` | | Feeds `files/demo.halifax` to `mill run halifax.shoddy` with `Get-Content`. The golden session. |
| `build` | | Weaves `halifax.shoddy` into `bin/`. |

### mills/invaders/build.ps1

Default command: `run`.

| Command | Arguments | What it does |
| --- | --- | --- |
| `run` | | `mill run invaders.shoddy`. Opens a scribbler window. Left/Right move, Space fires, Q or Escape quits. |
| `test` | | `mill run test.shoddy`. Headless simulation smoke check. |

### mills/iris/build.ps1

Default command: `build`.

| Command | Arguments | What it does |
| --- | --- | --- |
| `build` | | Weaves `iris-train.shoddy` and `iris.shoddy` into `bin/`. |
| `train` | | Builds, then `dotnet bin/iris-train.dll`. Writes `dat/iris-model.bin`; a few seconds. |
| `run` | | Builds, then `dotnet bin/iris.dll`. Classifies interactively. |
| `test` | | `mill run test.shoddy`. Grades the shipped model against the held-out rows. |
| `clean` | | Removes `bin/*.dll` and `bin/*.json`. |

### mills/mungo-caverns/build.ps1

Default command: `run`.

| Command | Arguments | What it does |
| --- | --- | --- |
| `run` | | **live**: `mill run mungo-caverns.shoddy`. Console game. |
| `test` | | `mill run <suite>` for `test.shoddy` and then every `tests/test-*.shoddy` in name order, stopping at the first failure. |

### mills/oregon/build.ps1

Default command: `run`.

| Command | Arguments | What it does |
| --- | --- | --- |
| `run` | | `mill run oregon.shoddy`. Console game. |
| `test` | | `mill run test.shoddy`. Headless model checks. |

### mills/pac-vt100/build.ps1

Default command: `run`.

| Command | Arguments | What it does |
| --- | --- | --- |
| `run` | | `mill run pac.shoddy`. VT100 terminal game; wants an ANSI terminal of at least 80x26. WASD, arrows or keypad move, Q or Escape quits. |
| `test` | | `mill run test.shoddy`. Headless simulation smoke check. |

### mills/simplex-from-mps/build.ps1

Default command: `build`. Takes undeclared words as arguments, so `-z` reaches the program.

| Command | Arguments | What it does |
| --- | --- | --- |
| `build` | | Weaves `simplex-mps.shoddy` into `bin/`. |
| `run` | `FILE.mps [-z]` | Builds, then **live**: `dotnet bin/simplex-mps.dll FILE.mps [-z]`. `-z` or `--zero-lower` forces `x >= 0` on every variable. Missing FILE: usage, exit 2. |
| `test` | | `mill run test.shoddy`. Solves both fixtures and checks the answers. |
| `clean` | | Removes `bin/*.dll` and `bin/*.json`. |

### mills/sophie/build.ps1

Default command: `run`.

| Command | Arguments | What it does |
| --- | --- | --- |
| `run` | | **live**: `mill run sophie.shoddy`. BBC BASIC II at this terminal. |
| `test` | | `mill run test.shoddy`. Reads the mill's own fixtures under `files/`. |
| `build` | | Weaves `sophie.shoddy` into `bin/`. |

### mills/sparky/build.ps1

Default command: `run`.

| Command | Arguments | What it does |
| --- | --- | --- |
| `run` | | **live**: `mill run sparky.shoddy`. The dictionary at a prompt. |
| `test` | | `mill run test.shoddy`. Writes no files. |
| `build` | | Weaves `sparky.shoddy` into `bin/`. |

### mills/tally/build.ps1

Default command: `run`. `SPEC` is the second argument and defaults to `files/grades.spec`; it resolves against the mill's folder.

| Command | Arguments | What it does |
| --- | --- | --- |
| `run` | `[SPEC]` | `mill run tally.shoddy SPEC`. Reads the spec, prints the report, shows the chart. |
| `capture` | `[SPEC]` | `mill run --no-window tally.shoddy SPEC`. Nothing on screen; the PNG named in the spec is the output. |
| `test` | | `mill run test.shoddy`. |
| `build` | | Weaves `tally.shoddy` into `bin/`. A woven program has no window backend, so charts still need `mill run`. |
| `clean` | | Removes `bin/`. |

### mills/thornle/build.ps1

Default command: `run`.

| Command | Arguments | What it does |
| --- | --- | --- |
| `run` | | `mill run thornle.shoddy`. VT100 terminal game on `files/words.txt`; wants an ANSI terminal of at least 80x24. A typed word guesses, Q or QUIT leaves the game. |
| `short` | | `mill run thornle.shoddy files/short-list.txt`. The same game on six words. |
| `test` | | `mill run test.shoddy`. Headless model checks. |

### mills/weather-glass/build.ps1

Default command: `run`.

| Command | Arguments | What it does |
| --- | --- | --- |
| `run` | `[ZIP]` | `mill run --allow-net weather-glass.shoddy ZIP`. ZIP defaults to `63011`. Four HTTPS GETs to zippopotam.us and api.weather.gov. |
| `test` | | `mill run test.shoddy`. Offline, against captured responses in `files/`. |
| `build` | | `mill weave --allow-net weather-glass.shoddy` into `bin/`, so the woven program has the network. |
| `clean` | | Removes `bin/`. |

## tutorials/spiro/build.ps1

Default command: `run`. Does not dot-source the common library, so the folder can be copied out of the repository. Finds a mill in this order: the `MILL` environment variable if set, `../../artifacts/bin/Shoddy.Mill/release/mill.exe` or `../../artifacts/bin/Shoddy.Mill/release/mill`, then `mill` on PATH. Exits 1 if none is found. Unknown command: usage, exit 2.

| Command | Arguments | What it does |
| --- | --- | --- |
| `run` | | `mill run spiro.shoddy`. Draws the spiral in a window. |
| `test` | | `mill run test.shoddy` with standard input closed. Headless checks; works in CI. The root `build.ps1 test` runs this. |

| Environment | What it does |
| --- | --- |
| `MILL` | Path to the mill to use, overriding the search. |
