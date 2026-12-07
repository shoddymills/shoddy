# The captures

What BASIC II did, read from jsbeeb's MODE 7 screen memory on
1 December 2026 and copied here from the planning folder's
`files/`, where `captures.md` says how they were made. Each `.txt` is
the screen as rows, trailing spaces cut, with the rows that scrolled
off kept in order above the rows still showing. Each `cap-*.bas` is
the program whose RUN gave the matching `.txt`; the `imm-*.txt` files
are the steps of `cap-immediate.md`, typed one line at a time.

The slice 2 files were made the same way on 2 December 2026. `vdu.txt`,
`scroll.txt` and `vdu22.txt` are MODE 7 screens. The rest are bitmap
modes, which cannot be read as text: each holds the start address from
`&350`, then any bytes the program stored from `&2800`, then the screen
memory as the rows of sixteen bytes that hold a byte that is not zero,
read while the program waited at `GET`.

`tests-captures.shoddy` replays each one on the mill and compares row
by row, the bitmap ones against the mill's memory read the same way. The
mill is told `PAGE=&1900` first, because the emulator had a DFS and the
mill has none. `asm.txt` waits for slice 4.
