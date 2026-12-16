# The example programs

`examples/` holds BASIC programs written for this mill, one per file,
as the lines a user would type. Beside each `NAME.bas` sits `NAME.out`:
the rows sophie produced the first time the suite ran it. Where a
program asks with `INPUT`, `NAME.in` holds the answers, one per line,
typed as the program asks for them.

## How a golden is made

`test.shoddy` (through `tests-examples.shoddy`) types the program into a
fresh machine, clears the record, types `LIST` and then `RUN`, answers
every `INPUT` from `NAME.in`, and folds everything the machine put out
onto a screen of 40 columns and 25 rows: the rows that scrolled off the
top first, then the screen, each row trimmed on the right and the blank
tail cut. That fold is the golden.

When `NAME.out` is missing the suite writes it and says so. When it is
present the suite compares row by row and reports the first row that
differs. Every golden was written by sophie itself; nothing here came
from another machine.

## To regenerate a golden

Delete `NAME.out` and run the suite:

    ./build.ps1 test

Read the new file before keeping it. A golden that changed is either a
change you meant or a bug.

## To add an example

Write `NAME.bas`, add `NAME.in` if it asks for input, add the name to
`ExampleNames` in `tests-examples.shoddy`, and run the suite.
