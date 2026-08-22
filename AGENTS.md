# WoofWare.TestingFramework

A testing framework for .NET, written in F#. Currently a skeleton: the projects build, pack,
and run their tests, but the framework does not yet do anything.

## Projects

* `WoofWare.TestingFramework` — the library, `net10.0`, packable as a NuGet package.
* `WoofWare.TestingFramework.Test` — NUnit tests over it, `net10.0`.

`InternalsVisibleTo` is set from the library to the test project (`AssemblyInfo.fs`), so tests
may reach internals.

The solution file is `WoofWare.TestingFramework.slnx` (slnx format).

## Toolchain

The .NET SDK comes from the Nix devshell, so run `dotnet` as `nix develop -c dotnet ...` rather
than invoking `dotnet` directly.

```bash
nix develop -c dotnet build
nix develop -c dotnet test
nix develop -c dotnet test --no-build --filter "Name~TestName" --verbosity normal
nix develop -c dotnet fantomas .            # format; CI checks this
nix develop -c alejandra .                  # format the Nix; CI checks this
nix build --print-build-logs                # buildDotnetModule; runs the tests in checkPhase
```

`nix/deps.json` is the NuGet lockfile for `nix build`. Any change to a `PackageReference` or to
`.config/dotnet-tools.json` requires regenerating it, in the same commit:

```bash
nix build .#default.fetch-deps && ./result nix/deps.json
```

Nix reads the *git-tracked* tree, so a new file must be `git add`ed before any `nix` command can
see it — otherwise you get "Path ... is not tracked by Git".

## Versioning

Nerdbank.GitVersioning drives the package version from `WoofWare.TestingFramework/version.json`
plus git history. CI checks out with `fetch-depth: 0` so it has that history.

## Code style

* Functions should be fully type-annotated, including return types, to give the most helpful
  error messages on type mismatches.
* Qualify user-defined DU cases in `match` statements (`MyUnion.Case`, not `Case`), and *always*
  fully-qualify enum cases both when constructing and when matching.
* Docstrings say only what a *caller* needs. Anything a caller doesn't need is an inline comment.
* No backward-looking or review-focused narrative comments: don't describe what the code used to
  look like (that's what Git is for), and don't discuss alternatives that weren't taken.

## Testing

Property-based tests via FsCheck are strongly preferred over example-based ones. The house
pattern is a `[<Test>]`-attributed function that builds a local `property` function and hands it
to `Check.One (config, property)`, with `config` a module-level
`Config.QuickThrowOnFailure.WithMaxTest n`. Assertions come from `FsUnitTyped` (`shouldEqual`),
not from bare `Assert`. See `WoofWare.TestingFramework.Test/TestTestName.fs`.

When fixing a bug, write the failing test and *observe it fail* before fixing; when claiming a
test covers a failure mode, mutate the implementation and check the test actually goes red.

## Gotchas

* Never run the test suite as `dotnet test ... | grep ... | head -N`: `head` closes the pipe, so
  the reported exit code is head's (always 0) and the `Total tests:` summary — emitted last —
  is cut off. A run that looks green may have failed. Redirect to a file, then grep the file.
* `dotnet test --no-build` runs whatever is already in `bin/`. Reverting a source edit does not
  take effect until the next build, so when a suite fails on exactly the test you were poking,
  suspect the stale binary before suspecting the diff.
* BSD-style `sed -i '' 's/…/…/' file` fails in this harness's shell (the empty backup-suffix
  argument gets dropped, so sed consumes the script as the suffix). Use
  `rg -l <pat> | xargs perl -pi -e 's/…/…/g'` instead, and verify afterwards — a failed sed can
  still half-apply, so its error is not proof that nothing changed.
