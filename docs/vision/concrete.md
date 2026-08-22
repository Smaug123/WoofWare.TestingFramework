Yes. Your motivating example is substantially easier than arbitrary dynamic topology, because it is not really runtime-dynamic at all:

> “Every file matching this project-relative glob denotes one test” is **project-evaluation-static**.

The test set depends on the evaluated project and filesystem, but not on compiling or executing the test assembly. MSBuild already has first-class item lists, wildcard includes, and `EmbeddedResource` items. You are taking information known at project evaluation, throwing that information away when producing an assembly, and then reconstructing it through an opaque NUnit callback. ([Microsoft Learn][1])

## Discovery should have more than two phases

I would model at least these grades of knowledge:

| Grade           | Example                                                           | Tooling behaviour                                           |
| --------------- | ----------------------------------------------------------------- | ----------------------------------------------------------- |
| Source-static   | An ordinary named test declaration                                | Discover from syntax                                        |
| Project-static  | One test per file matching an MSBuild item/glob                   | Evaluate the project and scan files; no compilation         |
| Build-static    | Tests emitted by a generator or custom target                     | Discover from a generated manifest after build              |
| Runtime-indexed | Cases come from a service that supports `listKeys` and `getByKey` | Expand when requested; run one case directly                |
| Runtime-opaque  | Arbitrary code returns a test tree                                | Display a placeholder root; execute it to learn descendants |

The key property is that a dynamic subtree should not contaminate its siblings. A group can contain 500 statically known tests and one opaque dynamic node, and the IDE should show precisely that.

Your file tests belong in the second row. Directory enumeration is still computation, of course, but it is cheap, isolated discovery computation—not arbitrary business logic or assembly initialization.

## A concrete .NET architecture

I would split the system into a **plan compiler**, an **execution framework**, and IDE-specific **plan consumers**.

### 1. A custom project item denotes file-backed tests

The user-facing project might contain:

```xml
<ItemGroup>
  <TestFile Include="Cases/**/*.json"
            Family="parser-golden"
            Group="Parser/Golden"
            Embed="true" />
</ItemGroup>
```

A package-provided `.props`/`.targets` layer would give `TestFile` its semantics:

* Expand the glob as an MSBuild item.
* Include each item as an embedded resource when `Embed="true"`.
* Produce a deterministic test-plan manifest.
* Optionally copy files rather than embedding them.
* Track the inputs incrementally.

The manifest might contain:

```json
{
  "uid": "Parser/Golden/expressions/arithmetic-01.json",
  "parentUid": "Parser/Golden",
  "displayName": "expressions/arithmetic-01.json",
  "family": "parser-golden",
  "inputKey": "Cases/expressions/arithmetic-01.json",
  "sourcePath": "Cases/expressions/arithmetic-01.json",
  "traits": {}
}
```

The stable identity should come from the family ID plus canonical project-relative path—not from array position or display name. Changing the file contents preserves test identity; renaming it creates a new test identity.

The F# code then registers only the **handler**, not the topology:

```fsharp
let handlers =
    TestHandlers.create [
        "parser-golden", GoldenTests.run
    ]
```

Reflection for finding that one handler would be unobjectionable, although explicit registration gives simpler semantics. The important point is that startup does not execute `GoldenTests.run`, inspect every resource, or construct every test closure.

A build-time validator could check that every `Family` has exactly one registered handler. For an initial F# implementation, a runtime registry check would probably be sufficient.

### 2. The core IR is compositional

The framework’s actual core could look roughly like:

```fsharp
type TestPlan =
    | Case of CaseDescriptor
    | Group of GroupDescriptor * TestPlan list
    | Family of FamilyDescriptor * CaseIndex
    | Guarded of ConditionDescriptor * TestPlan
    | Dynamic of DynamicDescriptor
```

The critical interface is not merely enumeration:

```fsharp
type CaseIndex =
    abstract ListCases :
        ProjectSnapshot -> seq<CaseDescriptor>

    abstract Resolve :
        CaseId * RuntimeSnapshot -> CaseInput
```

For the file provider:

* `ListCases` expands the glob.
* `CaseId` encodes the project-relative path.
* `Resolve` directly maps that path to one embedded resource or physical file.

Consequently, selecting one test does not require constructing or traversing all the other cases. This is the distinction between an enumerable family and an **indexed family**.

The same IR can support Expecto-like operations:

```fsharp
Plan.group
Plan.tag
Plan.mapMetadata
Plan.filter
Plan.shard
Plan.guard
Plan.fold
```

But the source of a live-discoverable plan must be a declarative frontend—MSBuild items, a restricted DSL, recognised syntax, or generated metadata. An arbitrary F# value remains available through `Dynamic`, with honestly weaker tooling.

### 3. Microsoft.Testing.Platform is a good execution substrate

A native Microsoft.Testing.Platform framework can publish a tree of `TestNode`s with parent relationships. MTP explicitly requires stable unique node IDs, and its documentation identifies precise single-test targeting as one of the reasons those IDs matter. It also has UID-list and tree-based execution filters. ([Microsoft Learn][2])

The MTP implementation would therefore:

1. Read the built manifest.
2. Publish its groups, families, and cases as `TestNode`s.
3. Receive the selected UID or tree filter.
4. Look up only the selected manifest entries.
5. Resolve their handler and input.
6. Execute them and publish results.

This is almost exactly the execution model MTP is intended to support: the framework owns discovery and execution, while the platform transports requests, test nodes, and results. ([Microsoft Learn][2])

For a file test, running one leaf could be essentially:

```text
UID
  -> manifest entry
  -> family handler
  -> embedded resource logical name
  -> execute
```

No `TestCaseSource`, no arbitrary suite construction, and no eager opening or parsing of unrelated files.

## The Rider component is unavoidable for no-build discovery

There is one important platform limitation: Rider’s generic Microsoft.Testing.Platform support currently discovers custom-framework tests only after the test project has been built. The same is true of Rider’s generic VSTest support. ([JetBrains][3])

Therefore a NuGet package containing only an MTP framework cannot give you the full live experience. To show file-derived cases before compilation, the project needs a Rider/ReSharper test-provider plugin.

That is feasible rather than speculative. The ReSharper Platform SDK exposes custom unit-test providers through `IUnitTestProvider`, custom test elements through `IUnitTestElement`, and project/source explorers for constructing the IDE-side tree. Its .NET test integration also describes mapping runner IDs to IDE test elements. ([JetBrains][4])

The Rider plugin would:

* Recognise projects using the framework.
* Read the evaluated `TestFile` items—or the framework-owned glob declarations.
* Watch the relevant directories.
* Create an IDE test element per matching file.
* Use exactly the same stable UID algorithm as the build manifest.
* Make the data file the navigation location.
* When a leaf is run, build the project and pass that UID to MTP.
* Reconcile the provisional project-static tree against the authoritative built manifest.

That last reconciliation matters for conditional MSBuild properties, target frameworks, imports, and generated inputs. The IDE-side plan is “true for this design-time project snapshot”; the built manifest is “true for this concrete build configuration”.

No compilation is required to notice a newly created file. Some form of project evaluation and filesystem watching is unavoidable, but that is precisely the kind of bounded work an IDE should be doing.

## Why `TestCaseSource` is intrinsically the wrong contract

NUnit’s `TestCaseSource` tells consumers only that some field, property, or method supplies an enumerable of arguments. It does not say:

* What external inputs control the enumeration.
* Whether enumeration is pure.
* Whether it terminates.
* Whether cases have stable keys.
* Whether an individual key can be resolved directly.
* Whether the source is actually just an MSBuild glob.

That information simply is not present in NUnit’s model. ([NUnit Docs][5])

Rider therefore has two imperfect strategies:

* Inspect assembly metadata, which is fast but cannot generally expand framework hooks and dynamic parameter sources.
* Launch NUnit discovery, which is more accurate but requires the built artifact and executes NUnit’s discovery machinery.

JetBrains documents exactly that trade-off and warns that metadata discovery can miss tests whose parameters require NUnit hooks. ([JetBrains][6])

So Rider’s poor handling of your source is not merely a deficient symbolic evaluator. There is no contractually valid symbolic interpretation of an arbitrary `TestCaseSource`. It can only special-case common shapes or execute it.

You could invent an NUnit extension such as:

```fsharp
[<FileCases("Cases/**/*.json")>]
let goldenTest file = ...
```

and write a Rider plugin that understands it. But once you have introduced:

* A separate static topology declaration.
* A manifest generator.
* Stable IDs.
* An IDE plugin.
* Custom selective execution.

NUnit is mostly acting as an assertion and lifecycle library underneath your own test framework. A native MTP implementation would be cleaner.

## Dynamic cases still fit naturally

The framework can retain an explicit spectrum:

```fsharp
staticCase
fileFamily
generatedFamily
indexedDynamicFamily
opaqueDynamicGroup
```

An indexed runtime family could expose:

```fsharp
type DynamicIndex =
    abstract ListKeys : CancellationToken -> IAsyncEnumerable<CaseKey * Metadata>
    abstract Resolve : CaseKey -> CancellationToken -> Task<CaseInput>
```

For example, a database-backed test family could list primary keys during expanded discovery and fetch one row directly when selected. The framework cannot guarantee that implementation is cheap, but the API at least makes random access representable.

An opaque dynamic group instead says:

> “This node contains tests, but the framework has no static or indexed representation of them.”

Before execution, Rider displays the node itself. Running it executes its internal twenty tests. They can still be reported as child results during the run, but cannot be independently selected beforehand.

## Existing components show that this is practical

TUnit demonstrates that a source-generated test framework built directly on MTP is practical: its current design performs compile-time test discovery and uses generated registration rather than runtime reflection. ([TUnit][7])

It does not by itself supply the architecture described here: Rider’s generic MTP integration still has the post-build discovery boundary, and a Roslyn-centred approach is not the natural foundation for an F#-first framework. Visual Studio’s own live source discovery is likewise tied to Roslyn, limited to C# and Visual Basic, and restricted to its recognised frameworks. ([JetBrains][3])

The pieces nevertheless exist:

* MSBuild project items for project-static topology.
* A serializable test-plan manifest.
* MTP trees, stable IDs, and selected-test filters.
* Public Rider/ReSharper unit-test provider APIs.
* Runtime dynamic escape hatches.

## Practical verdict

I think this is entirely feasible in .NET. The runtime framework is probably the smaller part. The real work is defining a stable manifest protocol and maintaining the Rider integration.

For your specific use case, an effective first version would need only four components:

1. A custom `TestFile` MSBuild item and manifest-producing target.
2. A small F# handler registry.
3. A native MTP framework that executes manifest cases by stable UID.
4. A Rider backend plugin that expands the same project items before build.

That would give you:

* Adding a file automatically creates a visible test.
* Double-clicking the test navigates to the data file.
* Running one file test builds and executes only that case.
* No arbitrary code runs merely to list tests.
* Ordinary static tests and file families compose into one plan.
* Truly dynamic suites remain available as explicit opaque or indexed nodes.

The conceptual product is not “another attribute framework”; it is a **phase-aware test-plan compiler with MTP and IDE interpreters**. NUnit currently forces your project-static topology through a runtime-shaped hole, which is why the result feels so unsatisfactory.

[1]: https://learn.microsoft.com/en-us/visualstudio/msbuild/common-msbuild-project-items?view=visualstudio&utm_source=chatgpt.com "Common MSBuild Project Items - Microsoft Learn"
[2]: https://learn.microsoft.com/en-us/dotnet/core/testing/microsoft-testing-platform-architecture-test-framework "Build a test framework for Microsoft.Testing.Platform (MTP) - .NET | Microsoft Learn"
[3]: https://www.jetbrains.com/help/rider/Reference__Options__Tools__Unit_Testing__Testing_Platform.html "Testing Platform | JetBrains Rider Documentation"
[4]: https://www.jetbrains.com/help/resharper/sdk/UnitTest.html?utm_source=chatgpt.com "Unit Test Framework Support | ReSharper Platform SDK - JetBrains"
[5]: https://docs.nunit.org/articles/nunit/writing-tests/attributes/testcasesource.html "TestCaseSource | NUnit Docs"
[6]: https://www.jetbrains.com/help/rider/Reference__Options__Tools__Unit_Testing__NUnit.html?utm_source=chatgpt.com "NUnit | JetBrains Rider Documentation"
[7]: https://tunit.dev/?utm_source=chatgpt.com "TUnit: Fast, modern .NET testing"

