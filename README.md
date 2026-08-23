# WoofWare.TestingFramework

A testing framework for .NET, written in F#.

The distinguishing idea is to make the framework as static as possible, with pay-as-you-go dynamism, so you don't need to build or run code unless your tests actually declare that they use that dynamism.

For GPT-5.6 Sol Pro transcripts which informed the design, see `docs/vision/`.

## Phases of test discovery

| Grade | Example | How tools learn about it |
| --- | --- | --- |
| Project-static | one test per file matching a glob | generate/read a manifest; no compilation |
| Build-static | tests declared in code with `Test.case`, `Test.group` | load the assembly's declared suite |
| Runtime-indexed | an `IndexedFamily` with `ListKeys`/`Resolve` | enumerate on request; run one key directly |
| Runtime-opaque | `Test.dynamic` with an arbitrary factory | a visible root; execute the factory to learn descendants |

A dynamic subtree never contaminates its siblings: a group can hold five hundred statically
known tests and one opaque dynamic node, and tooling sees precisely that.

## Sketch

This example defines a test suite using several different "sources".

```fsharp
let suite : TestSuiteDefinition =
    {
        Tree =
            // Some test cases which are just bog-standard "run some code".
            // These entries are added to the test topology directly and
            // also they specify how to run them.
            [
                Test.case "arithmetic works" (fun () -> TestOutcome.Passed)
                Test.guarded
                    (Condition.OnPlatform Platform.Linux)
                    (Test.group "linux-only" [
                        // Test cases defined in this list are visible everywhere,
                        // but are skipped on non-Linux platforms when a run is requested.
                    ])
            ]

        FileFamilies =
            // You can generate tests by interpreting static data files with arbitrary
            // logic. For example, perhaps your project is "an F# compiler", the files
            // are "some text files containing clean F# source", and the test is
            // "compilation of this string as F# source code is successful".
            [
                // Every file matching `casesGlob` is registered as part of `golden`.
                // The interpretation/execution of those tests is governed by `Handlers`:
                // we have added these tests to the topology, but not yet specified how
                // to run them.
                FileFamilyDeclaration.create golden goldenGroup casesGlob
            ]

        // Handlers are registered independently of topology: one handler can serve
        // several declarations and any pre-generated manifest naming its family.
        Handlers =
            [
                // The framework invokes this handler when it's asked to run a test from
                // the `golden` family.
                FamilyHandlerRegistration.create golden (fun case -> runGolden case.FullPath)
            ]

    }

[<EntryPoint>]
let main argv = TestProgram.run suite argv
// ... or, referencing WoofWare.TestingFramework.Mtp, hand the command line to
// Microsoft.Testing.Platform (which is what IDEs and `dotnet test` speak). The
// SelfRegisteredExtensions type is generated into your project by
// Microsoft.Testing.Platform.MSBuild; passing it registers every Microsoft.Testing
// extension package you reference, so `--report-trx` and friends work:
// let main argv = TestPlatform.run SelfRegisteredExtensions.AddSelfRegisteredExtensions suite argv
```

`myTests --list` shows the whole plan without executing a single test body;
`myTests --write-manifest plan.json` emits the project-static topology for other tools;
`myTests --id Golden/arithmetic/addition.json` constructs the test topology (only constructing as much of the dynamic graph as is necessary to locate the test) and runs the test.

Every test has a stable hierarchical id.

Tests have provenance, so that tooling can meaningfully "go to definition".
For example, when constructing tests automatically from static data files, WoofWare.TestingFramework is capable of individually tracking:
* the data file that is a case (this happens automatically),
* the declaration that brought the family into existence (if you populate `FileFamilyDeclaration.DeclarationOrigin`),
* the handler that executes it (if you populate `FamilyHandlerRegistration.HandlerLocation`).

## Microsoft.Testing.Platform

`WoofWare.TestingFramework.Mtp` runs the same suite, but as a native
[Microsoft.Testing.Platform](https://learn.microsoft.com/en-us/dotnet/core/testing/microsoft-testing-platform-intro)
test framework: discovery publishes the plan as a uid-stable node tree (`--list-tests`),
`--filter-uid` runs exactly the selected subtrees (an indexed key resolves directly,
without enumerating its family), and a mistyped or unmatched selection fails the run
rather than reporting a green zero-test result. Every node's uid is `/` plus its stable
id, so platform uids, manifest ids, and `--id` selectors all name the same tests.

`dotnet test` works out of the box: the package carries the
Microsoft.Testing.Platform MSBuild wiring, so a test project needs only the package
reference and the three-line `main`. On the .NET 10+ SDK, put

```json
{ "test": { "runner": "Microsoft.Testing.Platform" } }
```

in `global.json` (the SDK's older VSTest-based `dotnet test` refuses
Microsoft.Testing.Platform applications rather than silently running zero tests); on
.NET 8/9 SDKs the package's defaults route `dotnet test` through the VSTest bridge
instead. Arguments after `--` reach the test executable:
`dotnet test -- --filter-uid "/Golden/arithmetic/addition.txt"`.

## Worked example

[`WoofWare.TestingFramework.Example`](WoofWare.TestingFramework.Example/) is a complete
consumer project — a small calculator tested through golden files, code-declared cases, an
indexed family, a dynamic node, and guards.
(This repository's own tests use NUnit, to avoid the bootstrapping problem;
the example is the canonical demonstration of the framework in use.)

## Licence

MIT; see [LICENCE.md](LICENCE.md).

## Slop status

100% vibecoded (by Claude Fable 5, at the time of writing).
