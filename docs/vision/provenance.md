Exactly. The mistake would be to require every test case to have **one canonical source location**. For generated tests, “where this test is defined” is naturally a small provenance graph.

For your file-backed example, a test case exists because of three things:

```text
D: <TestFile Include="Cases/**/*.json" Family="golden" />
F: Cases/arithmetic/addition.json
H: GoldenTests.run
```

Informally:

```text
D matches F       H implements family "golden"
------------------------------------------------
test "golden:Cases/arithmetic/addition.json" exists
```

The test is not defined solely at `D`, `F`, or `H`; it is defined by that derivation.

## Make provenance part of the test-plan IR

A statically discoverable case should carry source information explicitly:

```fsharp
type SourceSpan =
    { File: string
      StartLine: int
      StartColumn: int
      EndLine: int
      EndColumn: int }

type OriginRole =
    | CaseInput
    | FamilyDeclaration
    | TestImplementation
    | GeneratorInvocation
    | GeneratorDefinition

type TestOrigin =
    { Role: OriginRole
      Location: SourceSpan
      Description: string option }

type CaseDescriptor =
    { Id: TestId
      DisplayName: string
      RuntimeInputKey: string
      PrimaryOrigin: TestOrigin
      RelatedOrigins: TestOrigin list }
```

For the file case:

```text
Primary:
  CaseInput
  Cases/arithmetic/addition.json

Related:
  FamilyDeclaration
  Tests.fsproj, span of <TestFile Include="Cases/**/*.json" ... />

  TestImplementation
  GoldenTests.fs, span of GoldenTests.run
```

The manifest should preserve both the source locator and the runtime locator:

```json
{
  "id": "golden:Cases/arithmetic/addition.json",
  "input": {
    "sourcePath": "Cases/arithmetic/addition.json",
    "resourceName": "MyTests.Cases.arithmetic.addition.json"
  },
  "origins": {
    "primary": {
      "role": "case-input",
      "file": "Cases/arithmetic/addition.json"
    },
    "declaration": {
      "file": "Tests.fsproj",
      "range": {
        "startLine": 14,
        "startColumn": 3,
        "endLine": 16,
        "endColumn": 18
      }
    },
    "implementation": {
      "file": "GoldenTests.fs",
      "symbol": "MyTests.GoldenTests.run"
    }
  }
}
```

The embedded-resource name is an execution detail. The original project item path remains the navigation target.

## What “Go to source” should do

For a leaf file-backed test, the default action should open the data file. That is the part which distinguishes this test from every sibling.

The IDE should additionally expose:

* **Go to family declaration** → the `<TestFile Include="…">` item or static DSL expression.
* **Go to implementation** → `GoldenTests.run`.
* **Show test input** → generally the same as the primary location, but potentially a custom editor for binary inputs.

For the family/group node itself, “Go to source” should open the glob declaration. For a conventional source-static test, the primary and implementation origins coincide, so the normal one-location behaviour falls out as a special case.

This is arguably better than current parameterised-test navigation, where every generated case commonly takes you to the same test method even though the thing you need to edit is a particular data row or input file.

It also resolves an ambiguity between editing and debugging:

* “Why did this particular case fail?” usually means opening its data file.
* “What code executes this case?” means opening the shared implementation.
* A breakpoint naturally belongs in the implementation, not the data file.

Those should not be forced into the same operation.

## File-per-test is the simplest case

When one physical file denotes one test, the entire file is a perfectly good source span. The IDE can:

1. Compute the test ID from the logical project-relative path.
2. Add a run/debug gutter marker to that file.
3. Show its last test status there.
4. Navigate from Test Explorer directly to the file.
5. Remove the test immediately when the file is deleted or ceases to match the glob.

No build is needed for any of that. The Rider-side provider has the glob declaration and the matching file path already.

A linked file needs two paths:

```text
logical path:  Cases/arithmetic/addition.json
physical path: ../../shared-test-data/arithmetic/addition.json
```

The logical path should normally determine test identity and hierarchy; the physical path determines editor navigation.

## A manifest containing many tests

Suppose instead there is one YAML file:

```yaml
cases:
  - id: addition
    input: "1 + 2"
    expected: 3

  - id: multiplication
    input: "3 * 4"
    expected: 12
```

The manifest parser should produce a source span for each mapping node:

```text
calculator.yaml:2:3–5:16  -> calculator:addition
calculator.yaml:7:3–10:17 -> calculator:multiplication
```

Then each leaf navigates to its precise entry. This requires a proper parser retaining token positions, but no execution of test code.

The same principle applies to CSV rows, Markdown scenarios, snapshots, or a custom DSL. A provider’s discovery result should be something like:

```fsharp
type StaticCaseProvider =
    abstract Discover:
        ProjectSnapshot ->
            seq<TestId * Metadata * SourceSpan * RuntimeInputKey>
```

Source provenance is part of the provider contract, not something the IDE attempts to recover afterwards.

## Includes, templates and generated manifests

Once the static test language has includes, templates, loops, or macros, the right model is a compiler source map.

For example:

```yaml
include: common-arithmetic-cases.yaml
instantiate:
  template: binary-operator
  operators: ["+", "-", "*"]
```

A generated test might retain an expansion stack:

```text
Primary input:
  common-arithmetic-cases.yaml:18

Instantiation site:
  calculator-tests.yaml:4

Template definition:
  templates.yaml:27

Implementation:
  GoldenTests.fs:42
```

This is analogous to macro diagnostics: “the problematic construct came from here, expanded here, using this definition”. There still may not be one uniquely correct location, but every relevant location is statically available.

Compositionality then needs a simple provenance discipline:

* `group` introduces or preserves a declaration origin.
* `mapMetadata` preserves all origins.
* `filter` preserves origins of retained nodes.
* `instantiate` adds an expansion frame.
* `include` preserves the included node’s primary origin and adds the include site.
* `Dynamic` terminates the static provenance chain at the dynamic root.

So the test-plan compiler is also a source-map compiler.

## The dynamic boundary remains honest

For:

```fsharp
dynamicTests (fun () ->
    querySomething ()
    |> Seq.map makeTest)
```

before executing the function, the framework can only navigate to the `dynamicTests` invocation or the factory function. There is no leaf to navigate to yet.

After runtime discovery, the factory may optionally attach origins:

```fsharp
makeRuntimeCase
    id
    body
    [ Origin.caseInput "/some/generated/file.json" ]
```

That permits post-discovery navigation, but it cannot provide pre-build or pre-execution guarantees.

The resulting rule is clean:

> Every statically known test node must carry static provenance. A dynamic node must carry provenance for its static root; dynamically created descendants may supply their own provenance when created.

This avoids pretending that all cases are equally statically knowable.

## How this maps onto .NET tooling

Microsoft.Testing.Platform has a `TestFileLocationProperty` containing a file path and line-position span, specifically intended to tell an IDE where a test node is located. That gives a standard transport for the **primary** origin. ([Microsoft Learn][1])

A richer origin graph would likely be framework metadata plus Rider-plugin state, because the standard test-location property represents one location. Generic MTP consumers could still navigate to the primary data file; the custom Rider integration could expose alternate navigation to the declaration and implementation.

On the Rider side, a custom ReSharper test provider constructs IDE test elements while analysing project/source structure through its PSI-based exploration APIs. That is the appropriate layer to associate a test element with the data file, the project declaration, and the F# handler symbol. ([JetBrains][2])

Before build, the Rider plugin would derive:

```text
test ID             from family ID + logical file path
primary location    from matched file
family location     from the project item / static DSL
implementation      from explicit family-handler registration in F# source
```

After build, the MTP manifest reports the same ID and primary location. The two representations reconcile by stable ID.

An explicit handler declaration might look like:

```fsharp
[<TestFamilyHandler("golden")>]
let runGolden (input: EmbeddedTestFile) =
    // ...
```

The attribute is not being used to discover leaf topology. It only gives the IDE and build tooling a statically indexable association:

```text
family "golden" -> symbol GoldenTests.runGolden
```

The leaves still come from project items. Consequently, Rider never has to execute `runGolden` to discover or locate them.

## The user-facing result

For:

```xml
<TestFile Include="Cases/**/*.json"
          Family="golden" />
```

and:

```text
Cases/
  arithmetic/
    addition.json
    subtraction.json
```

Rider would display:

```text
Golden
  arithmetic
    addition
    subtraction
```

Navigating:

```text
addition        -> Cases/arithmetic/addition.json
Golden          -> the <TestFile ... /> declaration
Go to handler   -> GoldenTests.runGolden
```

The central design principle is therefore:

> **Test identity, execution location, and source provenance are separate concepts.**

Runtime-generated frameworks tend to conflate them because all they have is a method and an object produced during discovery. A static manifest framework can do better by recording the derivation of each case as first-class data.

[1]: https://learn.microsoft.com/en-us/dotnet/api/microsoft.testing.platform.extensions.messages.testfilelocationproperty?view=mtp-dotnet-api-2.0&utm_source=chatgpt.com "TestFileLocationProperty Class (Microsoft.Testing.Platform ..."
[2]: https://www.jetbrains.com/help/resharper/sdk/UnitTest.html?utm_source=chatgpt.com "Unit Test Framework Support | ReSharper Platform SDK"

