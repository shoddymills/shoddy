# Contributing to Shoddy

Thanks for your interest in improving the Shoddy language, its machines
(standard library), and the VS Code extension. Contributions of all
sizes (bug reports, docs, tests, machines, and compiler work) are
welcome.

## License of contributions

Shoddy is released under the [MIT License](LICENSE). By submitting a
contribution, you agree that your contribution is licensed under the same
MIT License, and you certify that you have the right to submit it under
that license (see the [Developer Certificate of Origin](https://developercertificate.org/)).

## How to contribute

1. Open an issue to discuss anything non-trivial before you start.
2. Fork, branch, and make your change.
3. Build and run the tests locally, from a PowerShell 7 (`pwsh`) prompt on
   Windows, macOS or Linux, with the .NET 10 SDK installed:
   ```
   ./build.ps1 build                    # the mill, under artifacts/
   dotnet test src/Shoddy.Tests         # the C# tests
   ./build.ps1 run tst/libtest.shoddy   # ends: ALL ASSERTIONS PASSED
   ```
   `./build.ps1 test` runs the whole suite (the C# tests, every machine,
   every mill) and `./build.ps1 check` runs the same six fast verify
   gates CI's checks job runs on your pull request, read-only.
   `./build.ps1 prove` runs everything CI does that your machine can, as CI
   runs it, and is what a maintainer runs before a pull request. All three
   are optional for a contributor, since CI is the arbiter either way.
4. Keep the golden fixtures (`tst/golden/`) authoritative; if your change
   alters output intentionally, update the fixtures in the same PR and
   explain why.
5. Open a pull request describing the change and the motivation.

## Code of Conduct

This project has adopted a [Code of Conduct](CODE_OF_CONDUCT.md). By
participating, you are expected to uphold it.
