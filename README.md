# WoofWare.TestingFramework

A testing framework for .NET, written in F#, built around one idea: **test topology should be
data, reified at the earliest possible phase**. Static manifests allow test discovery even
without a build; you need to build or run code only if what you've written truly is so
dynamic that it requires it. (Background: the transcripts in `docs/vision/`.)

## The phases of knowledge

| Grade | Example | How tools learn about it |
| --- | --- | --- |
| Project-static | one test per file matching a glob | generate/read a manifest; no compilation |
| Build-static | tests declared in code with `Test.case`, `Test.group` | load the assembly's declared suite |
| Runtime-indexed | an `IndexedFamily` with `ListKeys`/`Resolve` | enumerate on request; run one key directly |
| Runtime-opaque | `Test.dynamic` with an arbitrary factory | a visible root; execute the factory to learn descendants |

A dynamic subtree never contaminates its siblings: a group can hold five hundred statically
known tests and one opaque dynamic node, and tooling sees precisely that.

## Sketch

```fsharp
let suite : TestSuiteDefinition =
    {
        Tree =
            [
                Test.case "arithmetic works" (fun () -> TestOutcome.Passed)
                Test.guarded
                    (Condition.OnPlatform Platform.Linux)
                    (Test.group "linux-only" [ (* visible everywhere, skipped elsewhere *) ])
            ]
        // Handlers are registered independently of topology: one handler can serve
        // several declarations and any pre-generated manifest naming its family.
        Handlers = [ FamilyHandlerRegistration.create golden (fun case -> runGolden case.FullPath) ]
        // Every file matching the glob is one test, discoverable from the declaration
        // alone: no build, no reflection, no code execution.
        FileFamilies = [ FileFamilyDeclaration.create golden goldenGroup casesGlob ]
    }

[<EntryPoint>]
let main argv = TestProgram.run suite argv
// ... or, referencing WoofWare.TestingFramework.Mtp, hand the command line to
// Microsoft.Testing.Platform (which is what IDEs and `dotnet test` speak):
// let main argv = TestPlatform.run suite argv
```

`myTests --list` shows the whole plan without executing a single test body;
`myTests --write-manifest plan.json` emits the project-static topology for other tools;
`myTests --id Golden/arithmetic/addition.json` builds nothing else and runs exactly that
case. Every test has a stable hierarchical id and carries provenance: the data file that is
the case, the declaration that brought the family into existence, and the handler that
executes it are three separately addressable places.

## Microsoft.Testing.Platform

`WoofWare.TestingFramework.Mtp` runs the same suite as a native
[Microsoft.Testing.Platform](https://learn.microsoft.com/en-us/dotnet/core/testing/microsoft-testing-platform-intro)
test framework: discovery publishes the plan as a uid-stable node tree (`--list-tests`),
`--filter-uid` runs exactly the selected subtrees (an indexed key resolves directly,
without enumerating its family), and a mistyped or unmatched selection fails the run
rather than reporting a green zero-test result. Every node's uid is `/` plus its stable
id, so platform uids, manifest ids, and `--id` selectors all name the same tests.

## Worked example

[`WoofWare.TestingFramework.Example`](WoofWare.TestingFramework.Example/) is a complete
consumer project — a small calculator tested through golden files, code-declared cases, an
indexed family, a dynamic node, and guards — with a README walking through every
interaction mode. (This repository's own tests use NUnit, to avoid the bootstrapping
problem; the example is the canonical demonstration of the framework in use.)

## Licence

MIT; see [LICENCE.md](LICENCE.md).
