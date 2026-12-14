<!-- The -white / -black variants bake in their own ground, so each matches the
     GitHub theme it is served to; the transparent lockup's ink would vanish on dark. -->
<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/media/brand/shoddy-lockup-black.svg">
  <img src="docs/media/brand/shoddy-lockup-white.svg" alt="Shoddy" width="440">
</picture>

[![CI](https://github.com/shoddymills/shoddy/actions/workflows/ci.yml/badge.svg)](https://github.com/shoddymills/shoddy/actions/workflows/ci.yml)

*Useless Things Made Useful Through Skill*

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/media/brand/shoddy-icon-black.svg">
  <img src="docs/media/brand/shoddy-icon-white.svg" alt="The Shoddy mark: three threads enter loose and run out woven" width="96" align="right">
</picture>

Three threads enter loose and run woven: rag stock in, cloth out. The mark,
the colours, and why they are these colours and no others, are in
[the heritage of the name](https://shoddymills.github.io/shoddy/heritage.html#the-mark).

A purely functional BASIC. Friendly typed syntax on the surface
(parenthesized calls, infix operators, `Let`, records, `Select Case`
pattern matching) compiled by the **mill** onto .NET through a
concatenative (Forth/Joy-style) stack core that remains a legal dialect.
Python's layout, BASIC's keywords, Joy's core.

<p align="center">
  <a href="https://shoddymills.github.io/shoddy/index.html"><img src="docs/media/shoddy-tour.gif" width="100%"
       alt="Six cards of Shoddy: Let binds once and never rebinds; sum types with Select Case destructuring them; JsonRead returning JOk or JErr instead of throwing; Map, Filter and Fold taking Fn lambdas; the same Def Square written as typed syntax and again as stack code with Dup *; and Include pulling in the json and https machines."></a>
</p>

Nothing mutates: `Let` binds once, updates return new values, iteration
is recursion and `Map`/`Filter`/`Fold`. And the whole surface desugars to
stack code you can also write directly: the same `Square` is
`Def Square(n As Number) As Number` / `n * n`, or
`Def Square ( Number -- Number )` / `Dup *`, and both are Shoddy. The
standard library is written in that same language: one Shoddy
source file per **machine**, from `seq` and `str` out to neural nets and
TCP/IP.

---

### The showpieces

*Mungo Caverns, a purely functional reimagining of our favourite text
adventure, and Devil's Dust, the language's own name-story animated, with
a tuning console that goes to eleven.*

<table width="100%">
  <tr>
    <td align="center">
      <a href="https://shoddymills.github.io/shoddy/mills/mungo-caverns.html"><img src="docs/media/mungo-caverns.gif" alt="Mungo Caverns played in a terminal: into the well house, take the lamp, xyzzy to the debris room" width="100%"></a><br>
      <b>Mungo Caverns</b><br><sub>the cave crawl, purely functional &middot; graded against the original's transcripts</sub>
    </td>
  </tr>
  <tr>
    <td align="center">
      <a href="https://shoddymills.github.io/shoddy/mills/devils-dust.html"><img src="docs/media/devils-dust.gif" alt="Devil's Dust running: the lever pulled to eleven, wool erupting, then the full stop raining the sky out" width="100%"></a><br>
      <b>Devil's Dust</b><br><sub>boids over the devil's drum &middot; live console, machine-room drone</sub>
    </td>
  </tr>
</table>

---

### Two minutes to running

<table width="100%">
  <tr>
    <td width="55%" valign="middle">
      <b>One download is the whole toolchain.</b> The VS Code extension
      carries the mill and every machine inside it: install the
      <a href="https://dotnet.microsoft.com/download/dotnet/10.0">.NET 10 runtime</a>
      (the runtime, not the SDK), install the
      <a href="https://github.com/shoddymills/shoddy/releases/latest">latest <code>.vsix</code></a>,
      open any folder, and run. Nothing to clone, nothing to build, no
      environment to set: a bare <code>Include "seq.shoddy"</code> resolves
      anywhere, and breakpoints, variables, and the call stack work out of
      the box. Details under <a href="#install">Install</a>, or
      <a href="https://shoddymills.github.io/shoddy/setup.html">the two-step setup guide</a>.
    </td>
    <td width="45%" align="center" valign="middle">
      <a href="https://shoddymills.github.io/shoddy/vscode.html"><img src="docs/media/vscode-debug.svg" alt="Debugging invaders in VS Code, stopped at the collision-scoring line" width="100%"></a><br>
      <b>Debug in VS Code</b><br><sub>breakpoints, variables, call stack</sub>
    </td>
  </tr>
</table>

### Optional downloads: tools for an AI assistant

Nothing in this section is needed to write or run Shoddy; the extension
above is the whole install. These are separate downloads for an assistant
working beside you: one gives it the calculator, and two bound what it may
touch.

<table width="100%">
  <tr>
    <td width="55%" valign="middle">
      <b>sparky, for your AI.</b> The same release page carries
      <a href="https://shoddymills.github.io/shoddy/mills/sparky.html">sparky</a>,
      the reckoner as an MCP server: one self-contained executable per OS,
      with no repository and no .NET install at the far end. Point Claude
      Desktop, Claude Code, or any stdio MCP client at it, and the model
      computes with the whole standard library instead of guessing.
    </td>
    <td width="45%" align="center" valign="middle">
      <a href="https://shoddymills.github.io/shoddy/mills/sparky.html"><img src="docs/media/sparky.svg" alt="A question asked in English on the left, and on the right the calculator's answer: labelled stack rows above a small histogram" width="100%"></a><br>
      <b>sparky, for agents</b><br><sub>the calculator as an MCP server</sub>
    </td>
  </tr>
</table>

<table width="100%">
  <tr>
    <td width="55%" valign="middle">
      <b>Fettler, for the tree itself.</b>
      <a href="https://shoddymills.github.io/shoddy-fettler/">Fettler</a>
      is the file, search and edit tools an assistant needs (find,
      search, read, write, edit, replace, move, copy, delete and run a declared
      task) as one program with an MCP front end and a command line.
      <b>No shell anywhere between it and the file</b>, and every path bounded
      to trees you declare. It protects the tree from the assistant without
      getting in your way: your shell, file explorer, IDE and git are untouched.
      <code>fettle doctor</code> says what is wired up and what still goes
      round it.
    </td>
    <td width="45%" align="center" valign="middle">
      <a href="https://shoddymills.github.io/shoddy-fettler/"><img src="docs/media/fettler.svg" alt="A terminal showing two declared trees with their permissions, and a path from outside the boundary refused" width="100%"></a><br>
      <b>Fettler</b><br><sub>bounded file tools &middot; no shell in between</sub>
    </td>
  </tr>
</table>

<table width="100%">
  <tr>
    <td width="55%" valign="middle">
      <b>Picker, for the data.</b>
      <a href="https://shoddymills.github.io/shoddy-fettler/pick.html">Picker</a>
      is Fettler's boundary applied to a SQL Server catalog: <code>SELECT</code>
      and <code>DESCRIBE</code> inside databases you declare, and nothing else.
      No default database, no <code>USE</code>, no system catalog; tables,
      views and columns scoped one by one; one statement through a parser
      gate that fails closed; and the same disclosure screen over the rows
      coming out. Its own program, <code>pick</code>, with an MCP server and
      a command line, released from the Fettler repository.
    </td>
    <td width="45%" align="center" valign="middle">
      <a href="https://shoddymills.github.io/shoddy-fettler/pick.html"><img src="docs/media/picker.svg" alt="A terminal showing one declared database with its grants and scoped objects, and a query naming an undeclared database refused" width="100%"></a><br>
      <b>Picker</b><br><sub>bounded SQL &middot; no shell in between</sub>
    </td>
  </tr>
</table>

---

### Runs anywhere .NET runs

*A mill is not only a console program. The same woven assembly runs at a
terminal, inside an app, and from any .NET language, whole and unmodified,
with [one page of hosting](https://shoddymills.github.io/shoddy/hosting.html)
behind all of it.*

<table width="100%">
  <tr>
    <td width="33%" align="center" valign="top">
      <a href="https://shoddymills.github.io/shoddy/hosting.html#mode-t"><img src="docs/media/runs-terminal.svg" alt="A woven mill running at a terminal: maze walls, dots, and Pac mid-game under the window's title bar" width="100%"></a><br>
      <b>A terminal, anywhere</b><br><sub>Mode T: <code>mill weave</code>, then <code>dotnet x.dll</code>; a woven program is an ordinary .NET assembly</sub>
    </td>
    <td width="33%" align="center" valign="top">
      <a href="https://shoddymills.github.io/shoddy/hosting.html#reckoner"><img src="docs/media/runs-reckoner.svg" alt="The Shoddy Reckoner app window: the calculator's stack rows above a shelf of three game cards" width="100%"></a><br>
      <b>An app: the Reckoner</b><br><sub>Mode N in .NET MAUI: halifax's words called natively, and five catalog games running whole through pipes</sub>
    </td>
    <td width="33%" align="center" valign="top">
      <a href="https://shoddymills.github.io/shoddy/hosting.html#mode-n"><img src="docs/media/runs-dotnet.svg" alt="One woven assembly feeding three hosts: a terminal, an app window, and the cloud" width="100%"></a><br>
      <b>Everywhere .NET goes</b><br><sub>Mode N from C# or F#: Load, Word, Call; a web endpoint or an Azure Function is the same three lines</sub>
    </td>
  </tr>
</table>

---

### Start here: the tutorials

*Build a real program from an empty folder, learn the method for driving the
same craft with an AI assistant, then watch that method run at full size.*

<table width="100%">
  <tr>
    <td width="33%" align="center" valign="top">
      <a href="https://shoddymills.github.io/shoddy/tutorials/first-mill.html"><img src="docs/media/icons/tutorials.gif" alt="a turtle drawing a colour spirograph, line by line" width="100%"></a><br>
      <b>Your First Mill</b><br><sub>an empty folder to a spirograph &middot; tests, build files, and the debugger from the first run</sub>
    </td>
    <td width="33%" align="center" valign="top">
      <a href="https://shoddymills.github.io/shoddy/tutorials/with-ai.html"><img src="docs/media/icons/with-ai.gif" alt="a question typed to an assistant, answered in Shoddy, and run" width="100%"></a><br>
      <b>Building with an AI</b><br><sub>requirements to shippable code &middot; briefs, plans, verification, and blank templates</sub>
    </td>
    <td width="33%" align="center" valign="top">
      <a href="https://shoddymills.github.io/shoddy/tutorials/backgammon.html"><img src="docs/media/icons/backgammon.gif" alt="a backgammon board drawing itself, point by point" width="100%"></a><br>
      <b>Backgammon, by Specification</b><br><sub>the method at full size &middot; every prompt for an engine and a game, written by a model</sub>
    </td>
  </tr>
</table>

Using Copilot or Claude on Shoddy? Ground it first.
[**Grounding an Assistant**](https://shoddymills.github.io/shoddy/assistants.html)
is a standing instructions file to drop in your project, plus worked
examples: a small program, the prompt you would type, and the Shoddy that
comes back. Every answer on the page was compiled and run before it went
there.

---

### See it run: every mill

Complete programs woven from the machines, each split into a headless,
unit-tested pure core and a thin I/O shell. Click through for the full
write-up on each one, or start at
[the mills catalog](https://shoddymills.github.io/shoddy/mills/index.html).

**Games**

<table>
  <tr>
    <td align="left" valign="top">
      <a href="https://shoddymills.github.io/shoddy/mills/invaders.html"><img src="docs/media/invaders.svg" alt="Space Invaders in a scribbler window" width="150"></a><br>
      <b>invaders</b><br><sub>graphical window &middot; colour + sound</sub>
    </td>
    <td align="left" valign="top">
      <a href="https://shoddymills.github.io/shoddy/mills/mungo-caverns.html"><img src="docs/media/mungo-caverns.svg" alt="Mungo Caverns in a terminal" width="150"></a><br>
      <b>mungo-caverns</b><br><sub>the cave crawl, purely functional</sub>
    </td>
    <td align="left" valign="top">
      <a href="https://shoddymills.github.io/shoddy/mills/oregon.html"><img src="docs/media/oregon.svg" alt="The Oregon Trail in a terminal" width="150"></a><br>
      <b>oregon</b><br><sub>the 1971 classic, reclaimed</sub>
    </td>
    <td align="left" valign="top">
      <a href="https://shoddymills.github.io/shoddy/mills/pac-vt100.html"><img src="docs/media/pac-vt100.svg" alt="Pac-Man drawn with VT100 escapes" width="150"></a><br>
      <b>pac-vt100</b><br><sub>arcade chase in the terminal</sub>
    </td>
    <td align="left" valign="top">
      <a href="https://shoddymills.github.io/shoddy/mills/thornle.html"><img src="docs/media/thornle.svg" alt="Thornle's grid of marked letter tiles" width="150"></a><br>
      <b>thornle</b><br><sub>five letters, six guesses</sub>
    </td>
  </tr>
</table>

**Demos**

<table>
  <tr>
    <td align="left" valign="top">
      <a href="https://shoddymills.github.io/shoddy/mills/devils-dust.html"><img src="docs/media/devils-dust.svg" alt="Devil's Dust: flocking wool and the tuning panel" width="150"></a><br>
      <b>devils-dust</b><br><sub>boids with a console &middot; goes to eleven</sub>
    </td>
    <td align="left" valign="top">
      <a href="https://shoddymills.github.io/shoddy/mills/emley-moor.html"><img src="docs/media/emley-moor.svg" alt="emley-moor: a transmitting mast on the moor, broadcasting" width="150"></a><br>
      <b>emley-moor</b><br><sub>a web server, in Shoddy</sub>
    </td>
    <td align="left" valign="top">
      <a href="https://shoddymills.github.io/shoddy/mills/sophie.html"><img src="docs/media/sophie.svg" alt="sophie: the BBC BASIC start-up banner and a prompt" width="150"></a><br>
      <b>sophie</b><br><sub>BBC BASIC II at a terminal prompt</sub>
    </td>
    <td align="left" valign="top">
      <a href="https://shoddymills.github.io/shoddy/mills/weather-glass.html"><img src="docs/media/weather-glass.svg" alt="weather-glass: a barometer dial beside forecast rows" width="150"></a><br>
      <b>weather-glass</b><br><sub>a forecast, in VT100</sub>
    </td>
  </tr>
</table>

**Data & statistics**

<table>
  <tr>
    <td align="left" valign="top">
      <a href="https://shoddymills.github.io/shoddy/mills/halifax.html"><img src="docs/media/halifax.svg" alt="halifax: labelled stack rows above an indented traced cascade" width="150"></a><br>
      <b>halifax</b><br><sub>a programmable RPN calculator</sub>
    </td>
    <td align="left" valign="top">
      <a href="https://shoddymills.github.io/shoddy/mills/sparky.html"><img src="docs/media/sparky.svg" alt="sparky: a question in English, and the calculator's answer with a histogram" width="150"></a><br>
      <b>sparky</b><br><sub>the calculator, as an MCP server</sub>
    </td>
    <td align="left" valign="top">
      <a href="https://shoddymills.github.io/shoddy/mills/tally.html"><img src="docs/media/tally.svg" alt="tally: a spec file and the scatter plot it produces" width="150"></a><br>
      <b>tally</b><br><sub>statistics from a spec file</sub>
    </td>
  </tr>
</table>

**Machine learning**

<table>
  <tr>
    <td align="left" valign="top">
      <a href="https://shoddymills.github.io/shoddy/mills/demographics.html"><img src="docs/media/demographics.svg" alt="Neural income model chart" width="150"></a><br>
      <b>demographics</b><br><sub>neural regression &middot; the other head</sub>
    </td>
    <td align="left" valign="top">
      <a href="https://shoddymills.github.io/shoddy/mills/iris.html"><img src="docs/media/iris.svg" alt="Scatter plot of iris petal measurements, three species in three colours" width="150"></a><br>
      <b>iris</b><br><sub>neural classifier &middot; trains in 4s</sub>
    </td>
  </tr>
</table>

**Optimization**

<table>
  <tr>
    <td align="left" valign="top">
      <a href="https://shoddymills.github.io/shoddy/mills/simplex-from-mps.html"><img src="docs/media/simplex-blend.svg" alt="Terminal output solving the BLEND linear program" width="150"></a><br>
      <b>simplex-from-mps</b><br><sub>83-var LP, solved from MPS</sub>
    </td>
  </tr>
</table>

---

### The machines: the whole shed

The standard library, one Shoddy source file per machine: graphics,
sound, statistics, neural nets, an LP solver, keyed files, and TCP/IP,
batteries included. Full word references in
[the machines catalog](https://shoddymills.github.io/shoddy/machines/index.html).

**Graphics & interaction**

<table>
  <tr>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/buzzer.html"><img src="docs/media/icons/buzzer.svg" alt="buzzer" width="120"></a><br><b>buzzer</b><br><sub>notes, MML tunes, three waves</sub></td>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/keys.html"><img src="docs/media/icons/keys.svg" alt="keys" width="120"></a><br><b>keys</b><br><sub>key codes to GameKeys</sub></td>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/scribbler.html"><img src="docs/media/icons/scribbler.svg" alt="scribbler" width="120"></a><br><b>scribbler</b><br><sub>pixels in a window</sub></td>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/terminal.html"><img src="docs/media/icons/terminal.svg" alt="terminal" width="120"></a><br><b>terminal</b><br><sub>the raw console builtins</sub></td>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/turtle.html"><img src="docs/media/icons/turtle.svg" alt="turtle" width="120"></a><br><b>turtle</b><br><sub>purely functional turtles</sub></td>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/vt100.html"><img src="docs/media/icons/vt100.svg" alt="vt100" width="120"></a><br><b>vt100</b><br><sub>terminal control codes</sub></td>
  </tr>
</table>

**Core numerics**

<table>
  <tr>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/bool.html"><img src="docs/media/icons/bool.svg" alt="bool" width="120"></a><br><b>bool</b><br><sub>bits, bases, truth tables</sub></td>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/clock.html"><img src="docs/media/icons/clock.svg" alt="clock" width="120"></a><br><b>clock</b><br><sub>timing and timestamps</sub></td>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/eng.html"><img src="docs/media/icons/eng.svg" alt="eng" width="120"></a><br><b>eng</b><br><sub>the engineer's calculator</sub></td>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/ephemeris.html"><img src="docs/media/icons/ephemeris.svg" alt="ephemeris" width="120"></a><br><b>ephemeris</b><br><sub>the sky as arithmetic</sub></td>
  </tr>
  <tr>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/geo.html"><img src="docs/media/icons/geo.svg" alt="geo" width="120"></a><br><b>geo</b><br><sub>the Earth as arithmetic</sub></td>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/julian.html"><img src="docs/media/icons/julian.svg" alt="julian" width="120"></a><br><b>julian</b><br><sub>the calendar as arithmetic</sub></td>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/math.html"><img src="docs/media/icons/math.svg" alt="math" width="120"></a><br><b>math</b><br><sub>the derived math layer</sub></td>
  </tr>
</table>

**Sequences & text**

<table>
  <tr>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/regex.html"><img src="docs/media/icons/regex.svg" alt="regex" width="120"></a><br><b>regex</b><br><sub>regular expressions, compiled</sub></td>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/seq.html"><img src="docs/media/icons/seq.svg" alt="seq" width="120"></a><br><b>seq</b><br><sub>Map, Filter, Fold and friends</sub></td>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/sinq.html"><img src="docs/media/icons/sinq.svg" alt="sinq" width="120"></a><br><b>sinq</b><br><sub>order, group, join, walk</sub></td>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/str.html"><img src="docs/media/icons/str.svg" alt="str" width="120"></a><br><b>str</b><br><sub>string helpers</sub></td>
  </tr>
</table>

**Algebra**

<table>
  <tr>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/alg.html"><img src="docs/media/icons/alg.svg" alt="alg" width="120"></a><br><b>alg</b><br><sub>formulae as values</sub></td>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/lin.html"><img src="docs/media/icons/lin.svg" alt="lin" width="120"></a><br><b>lin</b><br><sub>solve, factor, eigenvalues</sub></td>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/matrix.html"><img src="docs/media/icons/matrix.svg" alt="matrix" width="120"></a><br><b>matrix</b><br><sub>flat row-major matrices</sub></td>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/sparse.html"><img src="docs/media/icons/sparse.svg" alt="sparse" width="120"></a><br><b>sparse</b><br><sub>matrices that are mostly zeros</sub></td>
  </tr>
</table>

**Money & finance**

<table>
  <tr>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/fin.html"><img src="docs/media/icons/fin.svg" alt="fin" width="120"></a><br><b>fin</b><br><sub>money over time</sub></td>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/money.html"><img src="docs/media/icons/money.svg" alt="money" width="120"></a><br><b>money</b><br><sub>exact cents, no drift</sub></td>
  </tr>
</table>

**Statistics & machine learning**

<table>
  <tr>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/neural.html"><img src="docs/media/icons/neural.svg" alt="neural" width="120"></a><br><b>neural</b><br><sub>feed-forward nets, two heads</sub></td>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/plotter.html"><img src="docs/media/icons/plotter.svg" alt="plotter" width="120"></a><br><b>plotter</b><br><sub>statistical charts</sub></td>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/random.html"><img src="docs/media/icons/random.svg" alt="random" width="120"></a><br><b>random</b><br><sub>shuffles, samples, ranges</sub></td>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/stats.html"><img src="docs/media/icons/stats.svg" alt="stats" width="120"></a><br><b>stats</b><br><sub>means to real p-values</sub></td>
  </tr>
</table>

**Markup & data formats**

<table>
  <tr>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/csv.html"><img src="docs/media/icons/csv.svg" alt="csv" width="120"></a><br><b>csv</b><br><sub>tables, quoted properly</sub></td>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/html.html"><img src="docs/media/icons/html.svg" alt="html" width="120"></a><br><b>html</b><br><sub>web pages, forgivingly</sub></td>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/json.html"><img src="docs/media/icons/json.svg" alt="json" width="120"></a><br><b>json</b><br><sub>JSON, both directions</sub></td>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/xml.html"><img src="docs/media/icons/xml.svg" alt="xml" width="120"></a><br><b>xml</b><br><sub>XML, both directions</sub></td>
  </tr>
</table>

**Data & storage**

<table>
  <tr>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/bytes.html"><img src="docs/media/icons/bytes.svg" alt="bytes" width="120"></a><br><b>bytes</b><br><sub>raw bytes as one value</sub></td>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/dict.html"><img src="docs/media/icons/dict.svg" alt="dict" width="120"></a><br><b>dict</b><br><sub>key/value over Pair lists</sub></td>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/file.html"><img src="docs/media/icons/file.svg" alt="file" width="120"></a><br><b>file</b><br><sub>line-oriented text I/O</sub></td>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/isam.html"><img src="docs/media/icons/isam.svg" alt="isam" width="120"></a><br><b>isam</b><br><sub>keyed files, B+tree index</sub></td>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/recio.html"><img src="docs/media/icons/recio.svg" alt="recio" width="120"></a><br><b>recio</b><br><sub>fixed-size binary records</sub></td>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/shaker.html"><img src="docs/media/icons/shaker.svg" alt="shaker" width="120"></a><br><b>shaker</b><br><sub>reversible obfuscation</sub></td>
  </tr>
</table>

**Networking**

<table>
  <tr>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/https.html"><img src="docs/media/icons/https.svg" alt="https" width="120"></a><br><b>https</b><br><sub>HTTP over TLS</sub></td>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/net.html"><img src="docs/media/icons/net.svg" alt="net" width="120"></a><br><b>net</b><br><sub>TCP/IP, non-blocking</sub></td>
  </tr>
</table>

**Optimization**

<table>
  <tr>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/mip.html"><img src="docs/media/icons/mip.svg" alt="mip" width="120"></a><br><b>mip</b><br><sub>answers that must be whole</sub></td>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/mps.html"><img src="docs/media/icons/mps.svg" alt="mps" width="120"></a><br><b>mps</b><br><sub>the LP file format</sub></td>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/simplex.html"><img src="docs/media/icons/simplex.svg" alt="simplex" width="120"></a><br><b>simplex</b><br><sub>linear programming</sub></td>
  </tr>
</table>

**Runtime stack**

<table>
  <tr>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/cuttle.html"><img src="docs/media/icons/cuttle.svg" alt="cuttle" width="120"></a><br><b>cuttle</b><br><sub>a runtime stack, reified</sub></td>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/lineshaft.html"><img src="docs/media/icons/lineshaft.svg" alt="lineshaft" width="120"></a><br><b>lineshaft</b><br><sub>Call, Ifte, Error, Assert</sub></td>
    <td align="left" valign="top"><a href="https://shoddymills.github.io/shoddy/machines/reckoner.html"><img src="docs/media/icons/reckoner.svg" alt="reckoner" width="120"></a><br><b>reckoner</b><br><sub>RPN lines against a dictionary</sub></td>
  </tr>
</table>

*Reckoner seeds* bridge the rest of the standard library into that
engine; they have no bearing outside it, so they are not tiled here; see
[the seed list on reckoner's own page](https://shoddymills.github.io/shoddy/machines/reckoner.html#seeds).

---

### The name

Shoddy takes its name from the shoddy trade of the West Riding of
Yorkshire. From 1813, the mills of Ossett, Morley, and Wakefield did what
the wool trade thought impossible: they took worn-out rags, tore them back to
fiber in a grinding machine called the devil, blended the reclaimed
stock with new wool, and spun and wove it into cloth again: blankets,
working clothes, and the uniforms of half the world's armies. The
American Civil War made the word a slur; the mills went on making honest
cloth for a century regardless, until synthetic fibers ended the trade.
This language is built the same way: old ideas (BASIC, Forth, Joy,
ISAM) reclaimed, blended with new wool, and woven into something
useful. Hence the **mill** (the executable) and its **machines** (the
libraries). And the tagline is Ossett's own: *Useless Things Made Useful
Through Skill* renders that town's civic motto, *Inutile Utile Ex Arte*
("the useless made useful by skill"), meant here literally. The full story
is in [the heritage of the name](https://shoddymills.github.io/shoddy/heritage.html).

---

### Layout

| Path  | Contents                                                    |
|-------|-------------------------------------------------------------|
| `src/`| The .NET solution: `Shoddy.Runtime`, `Shoddy.Devil` (the front end), `Shoddy.Compiler`, `Shoddy.Mill`, `Shoddy.Mill.Headless`, `Shoddy.Perch` (the debugger), `Shoddy.Build` (ShoddyWeave, the csproj integration), `Shoddy.Hosting`, `Shoddy.Tests` |
| `artifacts/`| Build output, in the .NET SDK's own layout: every project's output under `artifacts/bin/<project>/<configuration>/`. The built mill is `artifacts/bin/Shoddy.Mill/release/mill`, with the machine library and sources beside it (not committed; `./build.sh build`) |
| `machines/`| The standard library, one `.shoddy` file per machine, with the reckoner seeds under `machines/seeds/`. Every machine is tiled under "The machines" above and has a page in [the machines catalog](https://shoddymills.github.io/shoddy/machines/index.html). |
| `mills/`| Complete example programs, one folder per mill, each with its own `build.sh` / `build.ps1` wrapper. Every mill is tiled under "See it run" above and has a page in [the mills catalog](https://shoddymills.github.io/shoddy/mills/index.html). |
| `docs/`| The documentation site, published to GitHub Pages as it stands. `index.html` is the front door; the "Documentation" section below maps the rest; `machines/` and `mills/` hold one page each. |
| `tst/`| The suites: `libtest.shoddy` (the assertion suite), the per-machine and per-seed suites, the `*-demo.shoddy` demos, and `golden/` (the golden fixtures every run is graded against) |
| `conformance/`| The conformance suite: Shoddy programs beside the results they must give, for any engine to copy and run. [Its README](conformance/README.md) states the format. |
| `vscode-shoddy/`| VS Code extension: highlighting, snippets, debugging, mill commands |

---

### Install

Most people want the VS Code extension. It carries its own mill and the whole
machine library, so it is the entire install: download the latest `.vsix` from
[the latest release](https://github.com/shoddymills/shoddy/releases/latest),
then in VS Code press **Ctrl+Shift+P** (**Cmd+Shift+P** on macOS), run
**Extensions: Install from VSIX...**, and choose the file you downloaded.

The only prerequisite is the [.NET 10 runtime](https://dotnet.microsoft.com/download/dotnet/10.0)
(the runtime, not the SDK). Nothing to clone, nothing to build, no environment to
set: a bare `Include "seq.shoddy"` resolves in any folder you open. See
[the setup guide](https://shoddymills.github.io/shoddy/setup.html).

### Optional: tools for an AI assistant

None of the following is needed to write or run Shoddy. Each is a separate
download for an assistant working beside you.

**sparky** is on the same release page: the reckoner as an MCP server, for a
caller that is an AI agent rather than a person. One
self-contained executable per OS, needing no repository, no .NET install and
no editor: unpack the archive for your platform and point any MCP client at
it. [The sparky page](https://shoddymills.github.io/shoddy/mills/sparky.html)
carries the registration shapes for Claude Desktop, Claude Code and VS Code,
and the grounding prompt the server also serves itself.

**`fettle`**, [Fettler](https://shoddymills.github.io/shoddy-fettler/),
lives in its own repository and is released from there: the file,
search and edit tools an assistant needs, and the one that
changes how it touches your tree rather than what it knows. Find,
search, read, write, edit, replace, move, copy, delete and run a declared
task, as one program with an MCP front end and a command line, **bounded
to trees you declare with no shell anywhere between it and the file**.
That is what stops an assistant reaching your source through quoting
rules that differ on every machine, and what makes a path outside the
boundary a refusal rather than a surprise.

```
$ fettle read ../secrets.txt
refused: the path is outside every declared tree; ask for the roots to see the boundary
```

Its page carries the install (including where to put the binary on
Windows and how to get it onto `PATH`), the registration for VS Code,
GitHub Copilot, Claude Code and Claude Desktop, `fettle doctor` to say
whether any of it took, and the settings that make it the *only* route to
the tree rather than merely an available one.

**`pick`**, [Picker](https://shoddymills.github.io/shoddy-fettler/pick.html),
is the same boundary applied to SQL Server, released from the same
repository: `SELECT` and `DESCRIBE` inside databases you declare, and
nothing else. No default database, no `USE`, no system catalog; tables,
views and columns scoped one by one; one statement through a parser gate
that fails closed; and the same disclosure screen over the rows coming out.
Its page carries the install, the registration and `pick doctor`.


---

### Build from source

For working on the language itself, or to get `mill` on your command line.
Requires the .NET 10 SDK. Build the mill (it is not committed), then run a
program and the tests:

```
./build.sh build                                   # the mill, under artifacts/ (./build.ps1 build on Windows)
./build.sh run tst/examples.shoddy                 # compile in memory and run
dotnet test src/Shoddy.Tests                       # the C# tests
```

Or use the build wrapper (`./build.sh <cmd>` on Linux/macOS/WSL,
`./build.ps1 <cmd>` on Windows), which bundles the common tasks: `build`,
`test` (the whole suite: the C# tests, every machine, every mill), `check`
(the fast verify gates), `prove` (the release proof: everything CI and the
release run that this machine can), `reproducible`, `run FILE`,
`weave FILE`, `machines`, `stage`, `vsix`, `install`, `all`, `clean`,
`help`.

`vsix` packages a self-contained VS Code extension: it stages the mill and
every machine into the package, so installing the `.vsix` needs only the
.NET 10 *runtime*: no SDK, no checkout, no `SHODDYLIB`.

The full toolchain (weaving to an assembly, building library machines, and
the Windows PowerShell notes) is in [the toolchain guide](https://shoddymills.github.io/shoddy/build.html).

---

### Documentation

The whole site is at **[shoddymills.github.io/shoddy](https://shoddymills.github.io/shoddy/)**.

**Learn**: [the front door](https://shoddymills.github.io/shoddy/index.html), every guide and
reference organized by what you came for &middot;
[the beginner's guide](https://shoddymills.github.io/shoddy/guide.html), which assumes no prior
knowledge &middot; [the tutorials](https://shoddymills.github.io/shoddy/tutorials/index.html), three
build-alongs starting from an empty folder &middot;
[grounding an assistant](https://shoddymills.github.io/shoddy/assistants.html), a standing
instructions file for Copilot or Claude.

**Reference**: [the specification](https://shoddymills.github.io/shoddy/spec.html), including the
concatenative core (Appendix A) and design rationale (Appendix B) &middot;
[the quick reference](https://shoddymills.github.io/shoddy/quickref.html), every builtin word, type
and syntax form on one page, plus a map of the machines &middot;
[errors and warnings](https://shoddymills.github.io/shoddy/errors.html), every message the toolchain
can raise, its cause, and broken and fixed code side by side &middot;
[the stack](https://shoddymills.github.io/shoddy/stack.html), the machine under the costume, watched
one word at a time.

**Set up and build**: [setup](https://shoddymills.github.io/shoddy/setup.html), two steps once per
machine &middot; [VS Code](https://shoddymills.github.io/shoddy/vscode.html), debugging, snippets and the
Run button &middot; [the toolchain](https://shoddymills.github.io/shoddy/build.html), every mill command,
wrapper and convention &middot; [hosting](https://shoddymills.github.io/shoddy/hosting.html), a mill inside
your own .NET app: ShoddyWeave in the csproj, ShoddyHost at runtime, the Reckoner as the worked
example.

**Also**: [the machines](https://shoddymills.github.io/shoddy/machines/index.html) and
[the mills](https://shoddymills.github.io/shoddy/mills/index.html), one page each &middot;
[the heritage of the name](https://shoddymills.github.io/shoddy/heritage.html) &middot;
[authorship](https://shoddymills.github.io/shoddy/authorship.html), who made
Shoddy and with what tools.

---

### Getting help, and what is new

- **[Discussions](https://github.com/shoddymills/shoddy/discussions)**: questions, ideas, and
  anything that does not fit an issue.
- **[Issues](https://github.com/shoddymills/shoddy/issues)**: bugs and feature requests.
- **[Releases](https://github.com/shoddymills/shoddy/releases)**: what changed in each version,
  with the `.vsix` to download. The notes are written per tag in
  [release-notes/](release-notes/); there is no separate changelog.

---

### Language at a glance

- Types: Number, String, Boolean, Quotation (closures), List, Array, and
  user records via `Type`; every field name becomes an accessor function
  (`Score(s)`), composable like any other (`Map(class, Score)`). No NULL:
  variant types (`Type Option = Some(v) | None`) make "maybe nothing" a
  value you pattern-match, not a check you can forget. Booleans are not
  numbers.
- Purity: no assignment, no `goto`, no `for`; `Print`/`Input`/`Rnd` are
  the only effects, kept at the edges by convention.
- `Select Case` matches values, ranges (`4 To 10`), comparisons
  (`Is >= 90`), and destructures records and variants (`Case Some(v)`,
  `Case None`) with `Where` guards.
- `Include "FILE.SHODDY"` splices files (include-once), resolved beside the
  including file, then `SHODDYLIB`, then the machine library beside the running
  mill, so a bare `Include "seq.shoddy"` works from any folder.
- Errors carry source line numbers; `Assert` and `Error` are built in.

---

### License

Shoddy is free and open source under the **[MIT License](LICENSE)**: use it
for anything, including commercially, with attribution.

Third-party dependencies and the historical/homage example programs (OREGON,
the Pac-Man, Space Invaders and five-letter word game homages, and a
neural-net reference) remain
under their own licenses and their owners' trademarks. The Colossal Cave
Adventure port ([mills/mungo-caverns/](mills/mungo-caverns/)) derives from
Crowther & Woods via Eric Raymond's Open Adventure and is **BSD-2-Clause**; see
its [LICENSE](mills/mungo-caverns/LICENSE) and
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

Contributions are welcome under the MIT License; see
[CONTRIBUTING.md](CONTRIBUTING.md) and the [Code of Conduct](CODE_OF_CONDUCT.md).
Maintainers: the branch-to-tag sequence is **[WORKFLOW.md](WORKFLOW.md)**, with
[RELEASING.md](RELEASING.md) as the reference behind it.
This project intends to join the [.NET Foundation](https://dotnetfoundation.org/).

Authorship, and the disclosure of which tools were used in the making of Shoddy
and how, is in **[AUTHORSHIP.md](AUTHORSHIP.md)**, stated at length, with the
development record and the legal position, on
[the Authorship page](https://shoddymills.github.io/shoddy/authorship.html).

---

### Status

The toolchain is real: a 100%-compiled .NET language.
Every program weaves to C# and compiles with Roslyn, either in memory
(`mill run`) or to an assembly on disk (`mill weave`), with tail-call
optimization, separately-compiled library machines, a self-hosted
standard library, golden fixtures graded byte-for-byte, and a conformance
suite any engine can copy and run.
The programs in `mills/` are not syntax demonstrations; they are
complete, working software.

Shoddy is young, and there is work still ahead. Types are checked
before anything is built: the mill infers the type of every `Def`, value
and field from the annotations written and the words called, refuses a
program with a type error and names its file, line and column, and
refuses a `Select Case` that misses a case of a sum type. Machine
manifests carry their words' types, so a program is checked against a
compiled machine without its source. `mill check` lists every type error
and builds nothing, and the VS Code extension shows them on save. A
weave-time linter adds stack-effect inference: branches must agree, call
sites are depth-checked against declared arities, and an unknown word is a
weave error rather than a runtime crash. Lint warnings never stop a build
(`--no-lint` silences them; `--lint-verbose` reports coverage). A REPL
and catchable errors remain ahead.
