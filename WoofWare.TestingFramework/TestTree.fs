namespace WoofWare.TestingFramework

/// A runtime-discovered subtree, produced by the factory of a `Test.dynamic` node. These
/// exist only after the factory runs; tooling sees the dynamic root but not its descendants
/// until then.
[<RequireQualifiedAccess>]
type DynamicTree =
    /// `name` must be a valid test name (non-empty after trimming) and must be unique among
    /// its siblings; violations are reported as failed results at run time.
    | Case of name : string * body : TestBody
    | Group of name : string * children : DynamicTree list

/// A runtime-indexed family: cases whose keys can be enumerated for display, and any single
/// case of which can be resolved directly by key without enumerating the others.
///
/// Contract: `Resolve k` returns Some for exactly the keys `ListKeys` yields; the framework
/// cannot enforce that `Resolve` is cheap, but this interface at least makes direct access
/// representable. Both members are synchronous by design: `Resolve` should return a cheap
/// *recipe* for the case (a key, a row id), and any real I/O belongs in the family's
/// handler, which may be asynchronous.
type IndexedFamily<'input> =
    {
        ListKeys : unit -> (Segment * TestName) list
        Resolve : Segment -> 'input option
    }

/// Build-static code-declared test topology, produced by the combinators in `Test`. The
/// topology is inert data plus leaf bodies: constructing a tree executes nothing, and
/// discovery over it executes nothing.
type TestTree =
    internal
    | TCase of name : Segment * displayName : TestName * body : TestBody
    | TGroup of name : Segment * displayName : TestName * children : TestTree list
    | TGuarded of condition : Condition * tree : TestTree
    | TTagged of tag : Tag * tree : TestTree
    | TWithProvenance of provenance : Provenance * tree : TestTree
    | TIndexedFamily of
        name : Segment *
        displayName : TestName *
        listKeys : (unit -> (Segment * TestName) list) *
        runCase : (Segment -> TestBody option)
    | TDynamic of name : Segment * displayName : TestName * factory : (unit -> DynamicTree list)

[<RequireQualifiedAccess>]
module Test =

    /// Names declared in code are literals, so an invalid one is a programming error: fail
    /// fast at suite-construction time.
    let internal parseName (name : string) : Segment * TestName =
        match TestName.make name with
        | None -> invalidArg (nameof name) (sprintf "test name must be non-empty, but got %A" name)
        | Some display ->
            match Segment.make (TestName.toString display) with
            | None -> invalidArg (nameof name) "unreachable: a TestName is non-empty"
            | Some segment -> segment, display

    /// A single synchronous test. `name` (trimmed) is both the display name and the node's
    /// address segment; it must be non-empty (throws ArgumentException otherwise).
    let case (name : string) (body : unit -> TestOutcome) : TestTree =
        let segment, display = parseName name
        TestTree.TCase (segment, display, TestBody.ofSync body)

    /// A single test whose body is an F# asynchronous computation, started with the run's
    /// cancellation token.
    let caseAsync (name : string) (body : Async<TestOutcome>) : TestTree =
        let segment, display = parseName name
        TestTree.TCase (segment, display, TestBody.ofAsync body)

    /// A single test whose body is a task, receiving the run's cancellation token.
    let caseTask
        (name : string)
        (body : System.Threading.CancellationToken -> System.Threading.Tasks.Task<TestOutcome>)
        : TestTree
        =
        let segment, display = parseName name
        TestTree.TCase (segment, display, TestBody.ofTask body)

    /// A named group of subtrees.
    let group (name : string) (children : TestTree list) : TestTree =
        let segment, display = parseName name
        TestTree.TGroup (segment, display, children)

    /// Guards a subtree: the subtree remains visible to discovery, and at run time its tests
    /// execute iff the condition holds, otherwise reporting as skipped.
    let guarded (condition : Condition) (tree : TestTree) : TestTree = TestTree.TGuarded (condition, tree)

    /// Tags a subtree; the tag applies to every test beneath. Throws ArgumentException if
    /// `tag` is whitespace.
    let tag (tag : string) (tree : TestTree) : TestTree =
        match Tag.make tag with
        | None -> invalidArg (nameof tag) "tag must be non-empty"
        | Some t -> TestTree.TTagged (t, tree)

    /// Records where the root node of `tree` comes from.
    let withProvenance (provenance : Provenance) (tree : TestTree) : TestTree =
        TestTree.TWithProvenance (provenance, tree)

    let private indexedFamilyWith
        (name : string)
        (family : IndexedFamily<'input>)
        (bodyOf : 'input -> TestBody)
        : TestTree
        =
        let segment, display = parseName name

        let runCase (key : Segment) : TestBody option = family.Resolve key |> Option.map bodyOf

        TestTree.TIndexedFamily (segment, display, family.ListKeys, runCase)

    /// A runtime-indexed family node with a synchronous handler. Discovery can list keys on
    /// request; running one key resolves it directly via the family's index. The handler
    /// pairing is type-checked here and erased afterwards, so a family can use any input
    /// type.
    let indexedFamily (name : string) (family : IndexedFamily<'input>) (handler : 'input -> TestOutcome) : TestTree =
        indexedFamilyWith name family (fun input -> TestBody.ofSync (fun () -> handler input))

    /// As `indexedFamily`, with an asynchronous handler.
    let indexedFamilyAsync
        (name : string)
        (family : IndexedFamily<'input>)
        (handler : 'input -> Async<TestOutcome>)
        : TestTree
        =
        indexedFamilyWith name family (fun input -> TestBody.ofAsync (handler input))

    /// As `indexedFamily`, with a task-returning handler receiving the run's cancellation
    /// token.
    let indexedFamilyTask
        (name : string)
        (family : IndexedFamily<'input>)
        (handler : 'input -> System.Threading.CancellationToken -> System.Threading.Tasks.Task<TestOutcome>)
        : TestTree
        =
        indexedFamilyWith name family handler

    /// The honest escape hatch: a node whose descendants are known only by executing the
    /// factory. Discovery shows the root; running it expands the factory and executes the
    /// resulting tests.
    let dynamic (name : string) (factory : unit -> DynamicTree list) : TestTree =
        let segment, display = parseName name
        TestTree.TDynamic (segment, display, factory)

[<RequireQualifiedAccess>]
module Dynamic =
    /// A runtime-created test with a synchronous body.
    let case (name : string) (body : unit -> TestOutcome) : DynamicTree =
        DynamicTree.Case (name, TestBody.ofSync body)

    /// A runtime-created test whose body is an F# asynchronous computation.
    let caseAsync (name : string) (body : Async<TestOutcome>) : DynamicTree =
        DynamicTree.Case (name, TestBody.ofAsync body)

    /// A runtime-created test whose body is a task, receiving the run's cancellation token.
    let caseTask
        (name : string)
        (body : System.Threading.CancellationToken -> System.Threading.Tasks.Task<TestOutcome>)
        : DynamicTree
        =
        DynamicTree.Case (name, TestBody.ofTask body)

    let group (name : string) (children : DynamicTree list) : DynamicTree = DynamicTree.Group (name, children)
