# Contributing

Speaker Buddy is maintained by one person. Bug reports, ideas and pull requests are welcome.
Please write in English.

## Report a bug or suggest an improvement

Open a [GitHub issue](https://github.com/tkronawitter/speaker-buddy/issues). For a bug, say what
you did, what you expected and what happened, and name the version. The program log helps: "Open
log" in the tray menu. The log can contain names of your presentation files, so remove what you do
not want to publish.

Do not report security problems in an issue. Use the private way described in
[SECURITY.md](SECURITY.md).

## Propose a change

1. For anything larger than a small fix, open an issue first, so the maintainer and you can agree on the
   approach.
2. Fork the repository, make your change on a branch and open a pull request against `main`.
3. The checks `laptop`, `laptop-app`, `firmware-host` and `firmware-build` must pass. On your first
   pull request they start only after the maintainer approves the run. The branch must be up to date
   with `main`; use "Update branch" on the pull request if GitHub asks for it.
4. The maintainer reviews the change and merges it by squash.

## What makes a change acceptable

- New functionality and bug fixes come with automated tests: xUnit tests in `laptop/tests` for the
  laptop program, C host tests in `firmware/test/host` for the logic in
  `firmware/components/timer_core`. Code that only runs on the board is tested there; say in the
  pull request what you tried.
- The C# build has no warnings (CI builds with `-warnaserror`) and
  `dotnet format laptop/SpeakerBuddy.sln --verify-no-changes` passes. The host tests of the C logic
  compile with warnings as errors.
- After a change to a `PackageReference`, the updated `packages.lock.json` files are committed.
- The firmware contains no radio code.
- The README and `docs/protocol.md` are updated when behaviour or the serial protocol changes.

How to build and test is described in the README under
[For developers](README.md#for-developers).

Your contribution is released under the [MIT license](LICENSE) of this project.
