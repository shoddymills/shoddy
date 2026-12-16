# The Shoddy conformance suite

Each case is a Shoddy program beside the result it must give. An engine that
gives every result gives Shoddy's answers. Copy this folder and run the cases
with your own engine. Nothing in it depends on the engine in this repository.

## Layout

- There is one folder for each story of the feature that made the suite:
  `s01`, `s02` and so on.
- A case is two files with one name. `NAME.shoddy` is the program, and
  `NAME.expect` says how to run it and what it must give.
- `NAME` begins with the number of the criterion the case proves.
  `S4_3_mod_sign` proves criterion S4.3.
- `criteria.txt` lists every criterion and says how each one is proved.

A program includes only machines of the standard library, and reads no file
it did not write itself.

## The expect file

```
needs: file net
flags: --allow-net
args: alpha "two words"
env: NAME=value
limit: 30
exit: 1
--- input
first line
--- output
3
--- stop
ERROR (line 4): MOD: division by zero
```

The labelled lines come first, in any order. Only `exit` must be there.

| Line | Meaning |
|---|---|
| `needs:` | What the host must have for the case to run: any of `file`, `net`, `scribbler`, `buzzer`, `terminal`, `clock` and `random`. An engine without one of them leaves the case out, and says so by name. |
| `flags:` | Flags for the mill, given before the file name. |
| `args:` | The program's arguments, split at spaces. Double quotes keep the spaces inside one argument. |
| `env:` | One environment variable, written `NAME=value`. The line may be repeated. |
| `limit:` | The seconds each process of the case may run. It is ten when the line is absent. |
| `exit:` | The exit code. |

The parts follow, each under a line of its own.

| Part | Meaning |
|---|---|
| `--- input` | The bytes the program is given on standard input. |
| `--- output` | The bytes the program must write to standard output. |
| `--- stop` | The whole of standard error, for a program that stops. |
| `--- refusal` | The whole of standard error, for a program the mill refuses to build. A case has `stop` or `refusal`, never both. |

A part that is absent is empty. So a case with no `stop` part must write
nothing to standard error, and a warning fails it.

A part runs to the next line that begins with `--- `, or to the end of the
file. Its last line end belongs to it. Write `--- output, no final line end`
when the text does not end with a line end. The text of a part cannot hold a
line that begins with `--- `.

`needs: terminal` means the case reads keys or needs a real terminal. `Print`,
`Write`, `Input` and `InputLine` on the standard streams need nothing.

## Running a case

1. Make an empty folder, copy `NAME.shoddy` into it and make it the working
   folder.
2. Set the variables of the `env` lines. Set no other variable that changes
   what the engine does.
3. Run the program with the flags and the arguments. Write the input part to
   its standard input, then close it.
4. End the process if it runs past the limit. The case has then failed.
5. Compare the exit code, standard output and standard error with the file.

Standard output is compared byte for byte. In standard error a carriage return
before a line feed is dropped, and the path of the working folder is removed
from the front of a file name. So a message names `NAME.shoddy`, and not the
folder the program was copied to.

A refused program must also write nothing to standard output and build
nothing.

## criteria.txt

Each line is the number of a criterion, then how it is proved once its story
is built. `case` means a case of this suite, named for the criterion. `engine`
means a test of the engine itself, for what a program cannot observe: a limit,
a cost, a second run, a peer on the network. An engine that takes this suite
writes its own test for each `engine` line.

## How this repository runs it

The runner is in `src/Shoddy.Tests/Conformance`, and `./build.ps1 test` runs
it. It runs each case four ways, each in a process of its own: under
`mill run` and as a woven program, each with the standard library as compiled
machines and as source. A case passes when all four give the result in its
expect file.

The flags of a case go before the program file, to `mill run` and to
`mill weave` alike, so a case with `--allow-net` runs with the network on
under the mill and is woven with the network granted. No environment
variable grants anything, and the runner removes every `SHODDY` variable of
its own host before it starts a case.
