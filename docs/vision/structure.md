Yes. In the stated generality, the ideal is impossible. The closest thing to a canonical answer is:

> **A staged, serializable test-plan IR with a statically discoverable spine, stable addresses, and explicit dynamic subtrees.**

The real distinction is not reflection versus first-class values. It is **the phase at which the topology of the test suite becomes reified data**.

Expecto reifies a `Test` tree, but only after arbitrary F# code has executed to construct that value. Its documentation accurately describes tests as values that can be composed, reduced, filtered, and otherwise transformed. ([GitHub][1]) An attribute framework reifies at least some of the topology earlier, in source syntax or compiled metadata. Reflection is merely one way to consume that earlier representation.

## Rider is doing less magic than it appears

Rider's documented behaviour is:

* Tests in currently open files are updated directly from source.
* Project-wide tests appear only after the project has been built.
* For NUnit, xUnit, and MSTest, post-build discovery can either scan metadata or launch the framework's discovery runner; metadata scanning is quicker but can miss tests whose parameters require framework hooks to execute. ([JetBrains][2])

So Rider does not claim exact, whole-solution, no-build discovery. It combines provisional source indexing with authoritative discovery from an existing build artifact.

## Why the unrestricted ideal is impossible

Suppose there were a total, exact source-level discoverer

```text
discover : Program -> Set<TestId>
```

for arbitrary suite constructors. Given an arbitrary program (P(x)), construct:

```text
suite(P, x) =
    run P(x)                 // may not terminate
    return [test "P halted" body]
```

Then `"P halted" ∈ discover(suite(P,x))` precisely when (P(x)) terminates. Such a discoverer would decide the halting problem.

Allowing the discoverer to return “unknown” avoids the contradiction, but loses exact discovery. Restricting suite construction to a strongly normalising total language makes discovery computable by normalisation, but that normalisation is still evaluation and can be arbitrarily expensive. Once suite construction can inspect files, environment variables, databases, or the network, the exact test set is not even a function of the source alone; it is a function of the source and the external world.

There is a second, independent limitation concerning individual selection. Suppose a dynamic suite is exposed as:

```text
Seq<TestId * TestBody>
```

A name is not automatically an address. To find test `k`, a runner may have to consume the sequence until it encounters `k`, and the generated body may close over values computed while producing the preceding elements. Guaranteed direct selection requires a stronger interface such as:

```text
enumerate : unit -> Seq<TestId * Metadata>
lookup    : TestId -> option<TestBody>
```

and some contract on the cost of `lookup`. You cannot derive an efficient index for an arbitrary generator merely from its enumeration interface.

Thus there are really two no-go results:

1. Arbitrary computation controlling topology is incompatible with exact, total static discovery.
2. Arbitrary enumeration is incompatible with guaranteed cheap random access.

## The canonical architecture

A well-factored framework would have an intermediate representation approximately like:

```text
type Plan =
    | Case     of TestId * Metadata * BodySymbol
    | Group    of TestId * Metadata * Plan list
    | Guarded  of PredicateIR * Plan
    | Family   of TestId * Metadata * KeyIndex * ParameterizedBodySymbol
    | Resource of ResourceSpec * Plan
    | Dynamic  of TestId * Metadata * FactorySymbol
```

A compiler plugin, macro, source generator, or language-level test declaration produces two artifacts:

```text
manifest   : Plan
dispatcher : TestId -> executable test body
```

The manifest is serializable and available to the IDE without executing test bodies. The dispatcher is generated code or a table in the test executable. This is essentially defunctionalisation: leaf closures become symbolic references plus generated entry points.

### Static composition remains first-class

`Plan` can still have all the pleasant Expecto-style operations:

```text
group
mapMetadata
tag
filterByMetadata
shard
fold
list
count
run
```

There can be multiple interpreters for the same plan: IDE listing, command-line listing, execution, documentation, sharding, impact analysis, and so forth.

The restriction is that the **construction of the static plan** cannot itself be unrestricted opaque host-language execution. It must occur in one of:

* A language-level declaration syntax.
* A quoted or macro-expanded DSL.
* A restricted total plan language.
* A compiler frontend which emits a manifest.
* A build-time generator, accepting that discovery then requires a build step.

Merely giving an ordinary runtime `Plan` type an `Applicative` instance is not sufficient. Host code can still say:

```fsharp
if queryProductionDatabase() then planA else planB
```

before producing the `Plan`. The staging or quotation boundary has to encompass that choice.

### Conditions should preserve topology

Instead of:

```text
if isLinux() then linuxTests else empty
```

the static language should represent:

```text
Guarded(IsLinux, linuxTests)
```

The IDE sees the subtree. At execution time it is run or marked skipped.

This is the selective-applicative point: all possible effects or tests remain statically visible, while runtime information may determine which ones execute. Selective applicative functors were introduced precisely as an intermediate abstraction where effects are declared statically but execution may branch conditionally. ([ACM Digital Library][3])

### Parameterised families need keys, not just sequences

For a finite literal table, the compiler can emit every case into the manifest. For large or runtime-backed families, a more useful abstraction is:

```text
Family {
    familyId
    enumerateKeys
    lookupKey
    body
}
```

A database-backed family might enumerate all primary keys for display but query one row by primary key when a particular case is selected. This is not something the framework can infer; the test author or provider must supply the index.

Stable parameter encodings are used in practice for this reason. Swift Testing, for example, supports macro-declared parameterised tests and has an argument-encoding protocol whose encoded values are required to be stable and unique so that an individual parameter case can be rerun. ([GitHub][4])

For property-based testing, the better model is usually one discovered property test plus a seed or recorded counterexample, rather than pretending that every generated sample is a separately discoverable test.

### Fixtures should also be reified

Discovery should not acquire a database connection, start a server, or compute some expensive shared fixture and then capture it in test closures. Instead:

```text
Resource(databaseSpec, subtree)
```

means “tests in this subtree require this resource”. After selection, the runner acquires only the resources on the path to selected leaves.

Otherwise, running a leaf necessarily entails replaying whatever computation produced its captured closure. Again, this is semantic rather than merely an implementation defect.

### Dynamic behaviour remains available, but visibly so

`Dynamic` is the honest escape hatch:

```text
Dynamic("tests from live customer schema", factory)
```

Before executing the factory, the IDE can display the dynamic root but not its exact descendants. The factory may accept a selector so that it can push selection into its own data source:

```text
expand : Selector -> DiscoveryContext -> RuntimePlan
```

This can make individual execution cheap where the provider supports it, but no generic complexity guarantee is possible.

A long-running discovery daemon can evaluate such factories once and cache the resulting index. However, sound invalidation then requires tracking every file, environment variable, database state, and other input consulted during discovery. At that point the framework has acquired the problems of a dynamic build system.

## The applicative/monadic interpretation is almost exact

At the suite-construction level:

* **Applicative/static:** the set of possible test nodes is known independently of runtime values.
* **Selective:** all possible nodes are known, but runtime values decide which branches execute.
* **Monadic/dynamic:** a runtime value determines what test nodes are constructed next.

This is the same boundary found in build systems. *Build Systems à la Carte* distinguishes applicative tasks with statically extractable dependencies from monadic tasks whose dependencies depend on intermediate values; the latter cannot be extracted statically and must be discovered by executing and tracking the task.

The important caveat is again staging: the applicative or selective discipline must govern the quoted plan language, not merely the resulting runtime datatype.

## How other ecosystems expose the boundary

### Go: probably the clearest honest compromise

Go has lexically recognisable top-level `TestXxx` functions and runtime-created subtests using `t.Run`. The tooling reflects the distinction exactly:

* `go test -list` lists only top-level tests, not subtests.
* Selecting `X/Y` runs possible parent `X` tests because they must execute to discover whether they create a matching `Y`.
* `go test` compiles the package and its test files into a test executable. ([Go Packages][5])

That is not a workaround for the problem; it is a very clean acknowledgement of it.

### JUnit: explicit static factories and dynamic descendants

JUnit distinguishes ordinary `@Test` methods from `@TestFactory` methods. A factory is statically discoverable, but the `DynamicNode`s it returns are generated at runtime; dynamic containers can form arbitrarily nested hierarchies and can be produced lazily or non-deterministically. ([JUnit User Guide][6])

This is essentially the `Dynamic` constructor above, although conventional IDE presentation sometimes obscures the distinction.

### Zig: the static extreme

Zig makes tests language-level top-level declarations. Its test filter affects the test build itself: only matching named test declarations are included. ([ziglang.org][7])

That gives excellent early selection and permits the compiler to avoid including unrelated test declarations, at the cost of not having arbitrary Expecto-like runtime composition of the test topology.

### Haskell Tasty: the value-oriented side with static anchors

Tasty has an explicit compositional `TestTree`, including an interpreter that lists test names. It also points to preprocessors and compiler plugins which collect top-level test bindings into a `TestTree`. ([GitHub][8])

This gives static discovery of the top-level anchors and runtime compositionality below them. It does not make an arbitrarily computed subtree statically knowable; it establishes exactly the static-spine/dynamic-subtree boundary.

## The resulting trilemma

You cannot simultaneously have all three:

1. Arbitrary host-language business logic determines the exact test topology.
2. A terminating, exact source-only listing of that topology.
3. Guaranteed direct execution of any generated leaf without evaluating unrelated topology logic.

You can obtain the second and third by restricting and reifying topology. You can retain the first by accepting runtime discovery, cached discovery, opaque dynamic roots, or selector-aware factories without generic guarantees.

So the canonical answer is:

> **Tests as data, but as data in an earlier staged description language—not merely as arbitrary runtime values.**

Reflection, macros, attributes, and source generators are implementation choices. The semantic dividing line is a statically reified and addressable test plan versus an opaque computation that happens to return one.

[1]: https://github.com/haf/expecto "GitHub - haf/expecto: A smooth testing lib for F#. APIs made for humans! Strong testing methodologies for everyone! · GitHub"
[2]: https://www.jetbrains.com/help/rider/Unit_Testing_in_Solution.html "Work with unit tests in project or solution | JetBrains Rider Documentation"
[3]: https://dl.acm.org/doi/10.1145/3341694?utm_source=chatgpt.com "Selective applicative functors | Proceedings of the ACM on ..."
[4]: https://github.com/swiftlang/swift-testing "GitHub - swiftlang/swift-testing: A modern, expressive testing package for Swift · GitHub"
[5]: https://pkg.go.dev/testing?utm_source=chatgpt.com "testing package"
[6]: https://docs.junit.org/6.1.3/writing-tests/dynamic-tests.html "Dynamic Tests :: JUnit User Guide"
[7]: https://ziglang.org/documentation/master/ "Documentation - The Zig Programming Language"
[8]: https://github.com/UnkindPartition/tasty/blob/master/README.md "tasty/README.md at master · UnkindPartition/tasty · GitHub"

