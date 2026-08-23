# Worked example

A complete consumer of WoofWare.TestingFramework: a tiny calculator
(`Calculator.fs`) tested by a suite (`Suite.fs`) that exercises every grade of
test topology, wired to a `main` in `Program.fs` of exactly one call.

## What the suite demonstrates

| Grade | Where | What you get |
| --- | --- | --- |
| Project-static | the `calculator-golden` file family over `Cases/**/*.txt` | every case file is a test, discoverable from the glob declaration plus a directory listing — add `Cases/parens/deep.txt` and a test exists, no rebuild of anything needed to *know* that |
| Build-static | the `unit` group | ordinary code-declared cases, tagged `fast` |
| Runtime-indexed | the `squares` indexed family | keys enumerable for display (`--list --expand`); running `--id squares/7` resolves key 7 directly, never enumerating the rest |
| Runtime-opaque | the `commutativity-samples` dynamic node | listed as an opaque root; its factory runs only when you actually run it |
| Guards | the Windows-only case and the `EXAMPLE_STRESS` sweep | visible in every listing, reported as skipped (never silently dropped) where the condition fails |

Bodies can be authored synchronously, as F# `async` computations, or as `Task`s — the
`unit` group shows all three (`Test.case`, `Test.caseAsync`, `Test.caseTask`); handlers
likewise (`FamilyHandlerRegistration.create`/`createAsync`/`createTask`). All styles adapt
onto one canonical body type, `CancellationToken -> Task<TestOutcome>`.

## Try it

From the repository root:

```bash
# The whole plan, without executing a single test body:
nix develop -c dotnet run --project WoofWare.TestingFramework.Example -- --list

# ...with indexed families expanded:
nix develop -c dotnet run --project WoofWare.TestingFramework.Example -- --list --expand

# Run everything (the guarded tests report as skipped):
nix develop -c dotnet run --project WoofWare.TestingFramework.Example

# Run exactly one golden file, one indexed key, or one tag:
nix develop -c dotnet run --project WoofWare.TestingFramework.Example -- --id "Golden/parens/grouping.txt"
nix develop -c dotnet run --project WoofWare.TestingFramework.Example -- --id "squares/7"
nix develop -c dotnet run --project WoofWare.TestingFramework.Example -- --tag fast

# Run the guarded sweep by satisfying its guard:
EXAMPLE_STRESS=1 nix develop -c dotnet run --project WoofWare.TestingFramework.Example -- --id "exhaustive small-expression sweep"

# Emit the project-static manifest (what an IDE would read instead of building),
# then drive a run from it:
nix develop -c dotnet run --project WoofWare.TestingFramework.Example -- \
    --write-manifest plan.json --root WoofWare.TestingFramework.Example
nix develop -c dotnet run --project WoofWare.TestingFramework.Example -- \
    --manifest plan.json --root WoofWare.TestingFramework.Example --id "Golden/arithmetic/addition.txt"

# If you commit the manifest, keep it honest the way you would a lockfile:
# exit 0 iff plan.json is exactly what --write-manifest would emit now,
# exit 1 with a per-test drift report otherwise.
nix develop -c dotnet run --project WoofWare.TestingFramework.Example -- \
    --verify-manifest plan.json --root WoofWare.TestingFramework.Example
```

Exit codes: 0 on success, 1 if any test failed, 2 for usage/generation/binding errors.

## The same suite under Microsoft.Testing.Platform

`WoofWare.TestingFramework.Example.Mtp` is the identical suite behind the other entry
point: `TestPlatform.run` (from `WoofWare.TestingFramework.Mtp`) instead of
`TestProgram.run`. It is handed `SelfRegisteredExtensions.AddSelfRegisteredExtensions`,
the registrar Microsoft.Testing.Platform.MSBuild generates into the project, which
registers every Microsoft.Testing extension package the project references. The platform owns the command line — which is what IDEs and
`dotnet test` speak — and every test keeps the same stable id, prefixed with `/`:

```bash
# Discovery (the platform's --list-tests):
nix develop -c dotnet run --project WoofWare.TestingFramework.Example.Mtp -- --list-tests

# Run everything:
nix develop -c dotnet run --project WoofWare.TestingFramework.Example.Mtp

# Run exactly one test by uid (how an IDE runs the test you clicked):
nix develop -c dotnet run --project WoofWare.TestingFramework.Example.Mtp -- \
    --filter-uid "/Golden/arithmetic/addition.txt"

# The manifest verbs work unchanged (they delegate to the classic command line):
nix develop -c dotnet run --project WoofWare.TestingFramework.Example.Mtp -- \
    --write-manifest plan.json --root WoofWare.TestingFramework.Example

# Or drive it through dotnet test (the repo's global.json selects the
# Microsoft.Testing.Platform runner; arguments after -- reach the test executable):
nix develop -c dotnet test --project WoofWare.TestingFramework.Example.Mtp
nix develop -c dotnet test --project WoofWare.TestingFramework.Example.Mtp -- \
    --filter-uid "/Golden/arithmetic/addition.txt"
```

`Program.fs` defaults `--root` to the executable's directory (the `Cases/` tree is
copied to the output directory), so plain `dotnet run` works from anywhere; an
explicit `--root` or `--manifest` overrides that.
