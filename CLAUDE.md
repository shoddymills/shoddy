# Working in this repo

## Git rules always apply

The user's standing git rules (no work on `main`, only the user names branches,
never commit/push/tag without an explicit instruction in the current message)
are not project-specific; they apply here exactly as elsewhere, with no
exceptions carved out by anything below. Release work touching this repo is
the highest-stakes case, not a special case: `scripts/shoddy-ship.ps1` pushes a
public release tag, and `scripts/shoddy-pr.ps1` / `scripts/shoddy-branch.ps1 land` push
and delete branches, so treat running any of them as requiring the same
explicit per-message authorization as any other commit/push/tag, never as
implied by being asked to "do the release" in general terms or by a task
reaching a point that feels ready to ship.

## Branch names

Branch names are drawn from the curated list in
`shoddy-planning\list-of-branch-names.md` (a sibling repo): Heavy Woollen
District mill towns and villages, one per branch, struck through once used.
Picking the next unstruck name from that list is selecting from options the
user has already authored and approved, not inventing one; it satisfies
"only the user names branches" rather than being an exception to it.

When a name is chosen for a branch, you are authorized to mark it used in
that file, following the existing pattern: strike it through and note the
branch and reason, e.g.:

```
~~**Mirfield**~~ - Heavy woolen district participant. - **USED** (feature/mirfield, ...)
```

That authorization covers only this one edit (maintaining the list) and
does not extend to committing or pushing it, or to any other change in
`shoddy-planning`; those still need their own explicit go-ahead.

Exception to the no-work-on-`main` rule, scoped narrowly: `shoddy-planning`
is always on `main` and stays there; editing `list-of-branch-names.md`
directly on it is explicitly authorized and safe. This carve-out is for
that one file in that one repo only; it does not loosen the rule anywhere
else, including the rest of `shoddy-planning`.

## Release process is documented, not duplicated here

This project has a full maintainer release procedure: branch discipline,
pre-release doc/error verification, release-notes timing, the scripts under
`scripts/`, and the GitHub Actions that publish a release. Do not re-derive or restate it from memory or by guessing at
script behavior: read it fresh each time from source, since scripts and
workflows can change underneath a stale summary.

- [WORKFLOW.md](WORKFLOW.md): **branch, work, notes, prove, review, land,
  ship, in that order, as one sequence.** The page to follow; the others are
  reference behind it.
- [RELEASING.md](RELEASING.md): the reasoning behind every release step
- `./build.ps1`, the build and the proof: `test` runs the
  whole suite (the C# tests, every core and machine suite,
  every mill; ~20 minutes), `check` runs the six fast verify gates
  (docs, errors, permissions, host-blind, suites, lanes), and
  `prove` is the release proof: everything CI and the release run that
  this machine can, in CI mode, recorded against the commit it proved.
  **`check` is cheap and read-only; run it before proposing anything
  release-shaped rather than reasoning about whether the tree is ready.
  `prove` is what says a branch is ready.**
- `scripts/shoddy-branch.ps1` (`feature`, `bug`, `sync`, `land`), `scripts/shoddy-commit.ps1`,
  `scripts/shoddy-pr.ps1`, `scripts/shoddy-ship.ps1`, `scripts/shoddy-display.ps1`: the whole
  procedure as scripts. **The pull request is the one unautomated step**: a
  person merges it on GitHub, `land` tidies up afterwards, and
  `ship X.Y.Z` tags `main` and pushes the tag; the tag is the version,
  and pushing it is the moment it ships. CI is the proof: `ship` asks
  GitHub for ci.yml's runs on the commit and refuses unless every one
  finished and succeeded, or if `gh` is missing. There is no primitive
  underneath `ship` that skips the checks.
- [CONTRIBUTING.md](CONTRIBUTING.md): day-to-day contribution process
- [release-notes/README.md](release-notes/README.md): release-notes format and timing
- [SECURITY.md](SECURITY.md): vulnerability reporting (not via public issues)
- Every build and release script is PowerShell 7 (`pwsh`), on Windows,
  macOS and Linux alike, and every workflow step runs under `pwsh`. There
  is no shell-script form of any of them
- `scripts/verify-docs.js` / `scripts/verify-errors.js`: pre-release gates
- `.github/workflows/ci.yml`, `release.yml`, `pages.yml`: what CI runs

Before doing anything release-shaped (cutting a branch, running the doc
gates, writing release notes, invoking either script, or explaining the
process to the user) open the relevant file(s) above rather than relying on
what a past session summarized.
