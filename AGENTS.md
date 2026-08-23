# WoofWare.TestingFramework

A testing framework for .NET, written in F#. The guiding idea (see `docs/vision/`): test
topology should be reified as data at the earliest possible phase, so that static manifests
allow discovery without a build; you pay for building or running code only when the topology
truly is dynamic.

## Architecture

The library is a phase-aware test-plan engine. Compile order in the `.fsproj` is the
dependency order:

* Addresses: `TestName`, `TestId` (`Segment`/`TestPath`/`TestId` — stable, hierarchical,
  canonically string-encoded), `Tag`.
* Data IRs: `Provenance` (origin roles per `docs/vision/provenance.md`), `Condition`
  (serializable guard predicates, evaluated purely against a captured
  `ConditionEnvironment`), `Glob`, `Manifest` (the serializable project-static topology;
  hand-rolled System.Text.Json wire format, versioned).
* Frontends: `ManifestGeneration` (glob declarations + directory listing → manifest; pure
  core, filesystem shell) and `TestTree` (`Test.*` combinators for build-static code-declared
  topology: cases, groups, guards, tags, indexed families, opaque dynamic roots). Bodies
  have one canonical form — `TestBody = CancellationToken -> Task<TestOutcome>` — with
  synchronous, F# `Async`, and `Task` authoring adapters (`Test.case`/`caseAsync`/`caseTask`
  and the handler/dynamic equivalents): the authoring style is sugar, not architecture.
* Engine: `Binding` (`Engine.bind` merges code tree + manifests by stable id, validates
  handlers/duplicates, reports *all* errors), `Discovery` (lists topology, executes no test
  bodies), `Runner` (selection by subtree/tag; unmet guards report Skipped, preserving
  topology; indexed keys resolve directly without enumeration; dynamic factories run only
  when selected; `runCancellable` hands a token to every body, and an interrupted run is
  flagged rather than mistaken for a complete one; `runObserved` streams a `RunEvent` per
  test start/finish, and the report is exactly the fold of those events), `TestProgram`
  (console entry point: `--list`, `--write-manifest`,
  `--verify-manifest`, `--manifest`, `--id`, `--tag`, `--root`; exit codes 0/1/2).
  `ManifestDiff` backs `--verify-manifest`: its diff is empty iff the manifests are equal,
  so committed manifests can be machine-checked for freshness (lockfile discipline).

The `WoofWare.TestingFramework.Mtp` assembly adapts the engine to
Microsoft.Testing.Platform, keeping the core free of the platform dependency. `MtpMapping`
is the pure half (uids are `/` + the id's canonical encoding — total, since `TestNodeUid`
rejects blank strings; discovered forests flatten parents-first; run events map one-to-one
onto node updates); `WoofWareTestFramework`/`TestPlatform.run` are the shell. Runnable
nodes carry test states, groups are structure-only nodes with no state property, and
session-fatal problems (bind failure, invalid/unmatched selection) become error nodes with
`//`-prefixed uids — never exceptions, which the platform would turn into a process abort.
The manifest verbs delegate to the classic `TestProgram` command line; `--root` and
`--manifest` are registered as platform options.

Key invariants, all property-tested: id/manifest/glob round-trips are exact; discovery and
binding never execute test bodies or dynamic factories; running a selection executes exactly
the selected bodies exactly once; an explicit selector that matches nothing fails the run;
manifest input paths cannot escape their root; indexed and dynamic expansions are validated
in full before anything in them executes.

## Projects

* `WoofWare.TestingFramework` — the library, `net8.0`, packable as a NuGet package.
* `WoofWare.TestingFramework.Test` — NUnit tests over it, `net10.0`, hosted on
  Microsoft.Testing.Platform via `EnableNUnitRunner`. (The framework's own tests
  deliberately use NUnit rather than the framework itself, to avoid bootstrapping.)
* `WoofWare.TestingFramework.Mtp` — the Microsoft.Testing.Platform adapter, `net8.0`,
  packable as a second NuGet package. It depends on Microsoft.Testing.Platform.MSBuild and
  ships buildTransitive props and targets: entry-point generation off (the consumer writes
  `main`), `TestingPlatformDotnetTestSupport` on, and the generated
  `SelfRegisteredExtensions.fs` moved to the front of `@(Compile)` — appended, as the
  platform leaves it, it would land after the consumer's `Program.fs` and break F#'s
  entry-point-last rule. That generated type is the only registrar of
  `@(TestingPlatformBuilderHook)` extensions, so `TestPlatform.run` takes it as an
  argument rather than hand-registering a subset; that is what makes `dotnet test` work on
  the .NET 8/9 SDKs (the MSBuild extension owns `--internal-msbuild-node`) and what lets a
  consumer's own extension packages register. Packaged props and targets do not flow
  through ProjectReference, so this repo's own consumers `<Import>` them directly.
* `WoofWare.TestingFramework.Example` — a worked example consumer (`net10.0`, not packed,
  not built by `nix build`): a small calculator tested via golden files, code-declared
  cases, an indexed family, a dynamic node, and guards. CI runs it. It uses only the
  library's public API, so it doubles as a check on the API surface.
* `WoofWare.TestingFramework.Example.Mtp` — the same example suite behind the
  Microsoft.Testing.Platform entry point (`TestPlatform.run`); CI runs it too. It imports
  the adapter's packaged props and targets, so CI exercises them.

`InternalsVisibleTo` is set from the library and from the Mtp assembly to the test project
(`AssemblyInfo.fs`), so tests may reach internals.

The solution file is `WoofWare.TestingFramework.slnx` (slnx format).

## Toolchain

The .NET SDK comes from the Nix devshell, so run `dotnet` as `nix develop -c dotnet ...` rather
than invoking `dotnet` directly.

The test suite runs on Microsoft.Testing.Platform, not VSTest: `global.json` sets
`test.runner`, and the test project sets `EnableNUnitRunner`, so `NUnit3TestAdapter` is
hosted inside `WoofWare.TestingFramework.Test`'s own executable with no separate test-host
process. Consequences for the command line: a project is named with `--project` (a
positional path is rejected outright), the VSTest-only options are gone (`--logger`,
`--blame`, `--collect` — passing one fails with exit code 5), `--output Detailed` is what
prints a line per test (`--verbosity` is now MSBuild's), and `--filter` keeps the VSTest
`Name~`/`FullyQualifiedName~` syntax via the VSTestBridge. A bare `dotnet test` at the
repo root runs every Microsoft.Testing.Platform application in the solution — the NUnit
suite *and* `WoofWare.TestingFramework.Example.Mtp` (the adapter library itself opts out
with `IsTestingPlatformApplication=false`).

```bash
nix develop -c dotnet build
nix develop -c dotnet test
nix develop -c dotnet test --project WoofWare.TestingFramework.Test/WoofWare.TestingFramework.Test.fsproj --no-build --filter "Name~TestName"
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
  the reported exit code is head's (always 0) and the `Test run summary:` block — emitted last —
  is cut off. A run that looks green may have failed. Redirect to a file, then grep the file for
  `Test run summary|^ *(total|failed|succeeded|skipped):`. Add `--no-progress --no-ansi` when
  capturing to a file, or the progress line's escape sequences land in it.
* `dotnet test --no-build` runs whatever is already in `bin/`. Reverting a source edit does not
  take effect until the next build, so when a suite fails on exactly the test you were poking,
  suspect the stale binary before suspecting the diff.
* `UseAppHost` is off repo-wide (`Directory.Build.props`). The apphost is a native launcher
  that starts under the *host* dynamic loader and then dlopens the SDK's `libhostfxr`; with the
  Nix SDK on a non-Nix host (CI's Ubuntu runner) the two glibcs disagree and `dotnet run` dies
  before any managed code runs. Without the apphost, `dotnet run` goes through the muxer and
  stays inside the SDK's own closure. Don't re-enable it.
* BSD-style `sed -i '' 's/…/…/' file` fails in this harness's shell (the empty backup-suffix
  argument gets dropped, so sed consumes the script as the suffix). Use
  `rg -l <pat> | xargs perl -pi -e 's/…/…/g'` instead, and verify afterwards — a failed sed can
  still half-apply, so its error is not proof that nothing changed.
