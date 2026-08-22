namespace WoofWare.TestingFramework.Example

open WoofWare.TestingFramework

/// The whole test suite, demonstrating each grade of topology the framework distinguishes:
///
/// * project-static: the "Golden" file family — one test per file matching a glob, whose
///   topology is derivable from the declaration plus a directory listing (`--write-manifest`
///   emits it; no build or test-code execution is needed to know these tests exist);
/// * build-static: ordinary code-declared cases and groups;
/// * runtime-indexed: the "squares" family — keys are enumerable for display, and any single
///   key resolves directly without touching the others;
/// * runtime-opaque: the dynamic node — descendants are honestly unknown until its factory
///   runs.
[<RequireQualifiedAccess>]
module ExampleSuite =

    // These literals are part of the suite's identity; an invalid one is a programming
    // error, so fail fast at startup.
    let private familyId (s : string) : FamilyId =
        match FamilyId.make s with
        | Some f -> f
        | None -> failwith "invalid family id literal"

    let private path (s : string) : TestPath =
        match TestPath.parse s with
        | Some p -> p
        | None -> failwith "invalid path literal"

    let private glob (s : string) : GlobPattern =
        match GlobPattern.parse s with
        | Ok g -> g
        | Error e -> failwith (GlobParseError.describe e)

    let private shouldEqual (expected : 'a) (actual : 'a) : TestOutcome =
        if actual = expected then
            TestOutcome.Passed
        else
            TestOutcome.Failed $"expected %A{expected} but got %A{actual}"

    /// Golden-file handler: each case file holds an expression on its first line and the
    /// expected value on its second. Running one case reads exactly that file; discovery
    /// reads none of them.
    let private goldenHandler (case : FileCase) : TestOutcome =
        match System.IO.File.ReadAllLines case.FullPath with
        | [||]
        | [| _ |] ->
            TestOutcome.Failed (
                sprintf
                    "case file '%s' must contain an expression line and an expected-value line"
                    case.ProjectRelativePath
            )
        | lines ->
            match System.Int32.TryParse (lines.[1]) with
            | false, _ -> TestOutcome.Failed (sprintf "expected-value line %A is not an integer" lines.[1])
            | true, expected -> Calculator.eval lines.[0] |> shouldEqual (Ok expected)

    /// Every file matching Cases/**/*.txt is one test, mounted under "Golden" in the plan.
    /// Add a file and a test exists; delete it and the test is gone. Identity is the file's
    /// path, so renaming a file renames the test but editing its contents does not.
    let private goldenDeclaration : FileFamilyDeclaration =
        FileFamilyDeclaration.create (familyId "calculator-golden") (path "Golden") (glob "Cases/**/*.txt")

    /// The handler registry is independent of topology: this handler serves the declaration
    /// above and any pre-generated manifest that references its family. The location makes
    /// the handler separately addressable in each case's provenance ("go to
    /// implementation"), alongside the case's input file and the declaration.
    let private goldenRegistration : FamilyHandlerRegistration =
        { FamilyHandlerRegistration.create (familyId "calculator-golden") goldenHandler with
            HandlerLocation =
                Some
                    {
                        File = "WoofWare.TestingFramework.Example/Suite.fs"
                        Range = None
                    }
        }

    /// A runtime-indexed family: the keys 0..9, each testing that squaring via the
    /// calculator agrees with integer multiplication. `Resolve` never enumerates: running
    /// "squares/7" consults only key 7.
    let private squares : IndexedFamily<int> =
        {
            ListKeys =
                fun () ->
                    [ 0..9 ]
                    |> List.map (fun n ->
                        let segment =
                            match Segment.make (string n) with
                            | Some s -> s
                            | None -> failwith "invalid key literal"

                        let display =
                            match TestName.make (sprintf "%d squared" n) with
                            | Some d -> d
                            | None -> failwith "invalid display literal"

                        segment, display
                    )
            Resolve =
                fun key ->
                    match System.Int32.TryParse (Segment.toString key) with
                    | true, n when 0 <= n && n <= 9 -> Some n
                    | _, _ -> None
        }

    let private unitTests : TestTree =
        Test.tag
            "fast"
            (Test.group
                "unit"
                [
                    Test.case
                        "addition commutes on small naturals"
                        (fun () ->
                            let mismatches =
                                List.allPairs [ 0..5 ] [ 0..5 ]
                                |> List.filter (fun (a, b) ->
                                    Calculator.eval (sprintf "%d + %d" a b)
                                    <> Calculator.eval (sprintf "%d + %d" b a)
                                )

                            mismatches |> shouldEqual []
                        )
                    Test.case
                        "multiplication binds tighter than addition"
                        (fun () -> Calculator.eval "2 + 3 * 4" |> shouldEqual (Ok 14))
                    // Bodies can be authored synchronously (above), as F# async, or as
                    // tasks; all three adapt onto the same canonical body type.
                    Test.caseAsync
                        "addition works from an async computation"
                        (async {
                            do! Async.SwitchToThreadPool ()
                            return Calculator.eval "20 + 3" |> shouldEqual (Ok 23)
                        })
                    Test.caseTask
                        "multiplication works from a task"
                        (fun ct ->
                            System.Threading.Tasks.Task.Run<TestOutcome> (
                                (fun () -> Calculator.eval "6 * 7" |> shouldEqual (Ok 42)),
                                ct
                            )
                        )
                    Test.case
                        "malformed input is rejected"
                        (fun () ->
                            match Calculator.eval "1 +", Calculator.eval "(1", Calculator.eval "1 ~ 2" with
                            | Error _, Error _, Error _ -> TestOutcome.Passed
                            | a, b, c -> TestOutcome.Failed (sprintf "expected three errors, got %A / %A / %A" a b c)
                        )
                ])

    /// The honest escape hatch: these cases exist only once the factory has run. (Here the
    /// factory is a cheap local computation; in real use it might query a database — which
    /// is exactly why tooling cannot know the descendants ahead of time.)
    let private dynamicTests : TestTree =
        Test.dynamic
            "commutativity-samples"
            (fun () ->
                List.allPairs [ 1 ; 7 ; 12 ] [ 3 ; 5 ]
                |> List.map (fun (a, b) ->
                    Dynamic.case
                        (sprintf "%d * %d commutes" a b)
                        (fun () ->
                            Calculator.eval (sprintf "%d * %d" a b)
                            |> shouldEqual (Calculator.eval (sprintf "%d * %d" b a))
                        )
                )
            )

    /// Guarded subtrees stay visible everywhere: on other platforms or without the
    /// environment variable they report as skipped rather than vanishing.
    let private guardedTests : TestTree list =
        [
            Test.guarded
                (Condition.OnPlatform Platform.Windows)
                (Test.case
                    "backslash is rejected on windows too"
                    (fun () ->
                        match Calculator.eval "1 \\ 2" with
                        | Error _ -> TestOutcome.Passed
                        | Ok v -> TestOutcome.Failed (sprintf "expected an error, got %d" v)
                    ))
            Test.guarded
                (Condition.EnvironmentVariableSet "EXAMPLE_STRESS")
                (Test.tag
                    "slow"
                    (Test.case
                        "exhaustive small-expression sweep"
                        (fun () ->
                            let mismatches =
                                List.allPairs [ 0..30 ] [ 0..30 ]
                                |> List.filter (fun (a, b) -> Calculator.eval (sprintf "%d * %d" a b) <> Ok (a * b))

                            mismatches |> shouldEqual []
                        )))
        ]

    let suite : TestSuiteDefinition =
        {
            Tree =
                [
                    yield unitTests
                    yield
                        Test.indexedFamily
                            "squares"
                            squares
                            (fun (n : int) -> Calculator.eval (sprintf "%d * %d" n n) |> shouldEqual (Ok (n * n)))
                    yield dynamicTests
                    yield! guardedTests
                ]
            Handlers = [ goldenRegistration ]
            FileFamilies = [ goldenDeclaration ]
        }
