#!/usr/bin/env bash
# Build / run the sophie mill (Unix: Linux / macOS / WSL).
# Windows users: use build.ps1 (same commands).
#
#   ./build.sh run              BBC BASIC II, in a window
#   ./build.sh test             the headless suite: no window needed
#   ./build.sh dump NAME        run the BASIC text file NAME with no window
#                               and write the state to NAME.dump.txt
#   ./build.sh build            weave the program into bin/
#
# run is LIVE: it launches from wherever you actually typed ./build.sh,
# so a file name given to SAVE or LOAD at the prompt resolves against
# your own shell. test stays pinned to this directory: it reads the
# mill's own fixtures under files/.
#
# The test target needs NOTHING - no window, no sound device, no
# network. Everything between a typed line and the bytes it produces is
# pure, which is the whole reason sophie-core.shoddy and sophie.shoddy
# are separate files.
set -euo pipefail
ORIG_DIR=$(pwd)
cd "$(dirname "$0")"
. ../../scripts/shoddy-mill-common.sh

case "${1:-run}" in
    run)
        ensure_mill
        run_live "$MILL" run "$MILL_DIR/sophie.shoddy"
        ;;
    test)
        ensure_mill
        "$MILL" run test.shoddy < /dev/null
        ;;
    dump)
        ensure_mill
        run_live "$MILL" run "$MILL_DIR/sophie-dumptool.shoddy" "${2:-}"
        ;;
    build)
        weave_and_move sophie.shoddy
        echo "woven into bin/"
        ;;
    *)
        echo "usage: ./build.sh [run|test|dump NAME|build]" >&2
        exit 2
        ;;
esac
