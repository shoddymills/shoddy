#!/usr/bin/env pwsh
# Build / run the sophie mill (Windows).
# Unix users: use build.sh (same commands).
#
#   ./build.ps1 run              BBC BASIC II, in a window
#   ./build.ps1 test             the headless suite: no window needed
#   ./build.ps1 dump NAME        run the BASIC text file NAME with no window
#                                and write the state to NAME.dump.txt
#   ./build.ps1 build            weave the program into bin/
#
# run is LIVE: it launches from wherever you actually typed .\build.ps1,
# so a file name given to SAVE or LOAD at the prompt resolves against
# your own shell. test stays pinned to this directory: it reads the
# mill's own fixtures under files/.
#
# The test target needs NOTHING - no window, no sound device, no
# network. Everything between a typed line and the bytes it produces is
# pure, which is the whole reason sophie-core.shoddy and sophie.shoddy
# are separate files.
[CmdletBinding()]
param(
    [Parameter(Position = 0)][string]$Command = 'run',
    [Parameter(Position = 1)][string]$Name = ''
)

$ErrorActionPreference = 'Stop'
$OrigLocation = Get-Location

# Push rather than Set. Set-Location changes the SESSION's directory, not a
# scope's, so a mill script run from the repo root - which is how
# ../../build.ps1 runs every mill - would leave the caller's shell parked in
# the mill's folder after it finished. The finally runs on `exit` too, so
# every path out of the switch below restores where you were.
Push-Location $PSScriptRoot
try {
    $MillDir = $PSScriptRoot
    . (Join-Path $MillDir '../../scripts/shoddy-mill-common.ps1')

    switch ($Command) {
        'run' {
            Assert-Mill
            Invoke-Live $OrigLocation { & $Mill run (Join-Path $MillDir 'sophie.shoddy') }
            exit $LASTEXITCODE
        }
        'test' {
            Assert-Mill
            Invoke-Native { $null | & $Mill run test.shoddy }
            exit $LASTEXITCODE
        }
        'dump' {
            Assert-Mill
            Invoke-Live $OrigLocation { & $Mill run (Join-Path $MillDir 'sophie-dumptool.shoddy') $Name }
            exit $LASTEXITCODE
        }
        'build' {
            Invoke-Weave sophie.shoddy
            Write-Host 'woven into bin/'
        }
        default {
            [Console]::Error.WriteLine('usage: ./build.ps1 [run|test|dump NAME|build]')
            exit 2
        }
    }

    # Branches that run no native command leave $LASTEXITCODE at whatever
    # the last one set, so a target like build could report a failure it
    # had nothing to do with. The .sh twin's case arm returns 0 here.
    exit 0
}
finally { Pop-Location }
