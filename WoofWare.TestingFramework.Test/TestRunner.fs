namespace WoofWare.TestingFramework.Test

open FsCheck
open FsCheck.FSharp
open FsUnitTyped
open NUnit.Framework
open WoofWare.TestingFramework

[<TestFixture>]
[<Parallelizable(ParallelScope.All)>]
module TestRunner =

    let private propertyConfig : Config = Config.QuickThrowOnFailure.WithMaxTest 200

    let private env : ConditionEnvironment =
        {
            Platform = Platform.Linux
            EnvironmentVariables = Map.ofList [ "SET_VAR", "value" ]
        }

    let private suiteOf (tree : TestTree list) : TestSuiteDefinition =
        { TestSuiteDefinition.empty with
            Tree = tree
        }

    let private bind (tree : TestTree list) : BoundPlan =
        match Engine.bind (suiteOf tree) [] with
        | Ok plan -> plan
        | Error errors -> failwith (errors |> List.map BindError.describe |> String.concat "; ")

    let private seg (s : string) : Segment =
        match Segment.make s with
        | Some seg -> seg
        | None -> failwith "bad segment"

    let private name (s : string) : TestName =
        match TestName.make s with
        | Some n -> n
        | None -> failwith "bad name"

    let private id' (s : string) : TestId =
        match TestId.parse s with
        | Some id -> id
        | None -> failwith "bad id"

    let private tag' (s : string) : Tag =
        match Tag.make s with
        | Some t -> t
        | None -> failwith "bad tag"

    let private resultIds (report : RunReport) : string list =
        report.Results |> List.map (fun r -> TestId.toString r.Id)

    [<Test>]
    let ``running everything runs every case exactly once`` () : unit =
        let property (s : GeneratedSuite) : unit =
            let report = Runner.run env Selection.All (bind s.Tree)

            resultIds report
            |> List.sort
            |> shouldEqual (s.Cases |> List.map (fst >> TestId.toString) |> List.sort)

            for r in report.Results do
                r.Outcome |> shouldEqual TestOutcome.Passed

            for (_, counter) in s.Cases do
                counter.Value |> shouldEqual 1

        Check.One (propertyConfig, Prop.forAll (Arb.fromGen SuiteGenerators.suite) property)

    [<Test>]
    let ``selecting one case runs exactly that case`` () : unit =
        let property (s : GeneratedSuite, focus : TestId) : unit =
            let report = Runner.run env (Selection.Subtrees [ focus ]) (bind s.Tree)
            resultIds report |> shouldEqual [ TestId.toString focus ]

            for (id, counter) in s.Cases do
                counter.Value |> shouldEqual (if id = focus then 1 else 0)

        Check.One (propertyConfig, Prop.forAll (Arb.fromGen SuiteGenerators.suiteWithFocus) property)

    [<Test>]
    let ``selecting an ancestor runs exactly the subtree's cases`` () : unit =
        let property ((s, focus) : GeneratedSuite * TestId, prefixLength : int) : unit =
            let segments = TestId.segments focus
            let prefixLength = 1 + (abs prefixLength % List.length segments)

            let ancestor =
                match TestPath.ofSegments (List.truncate prefixLength segments) with
                | Some p -> TestId.ofPath p
                | None -> failwith "unreachable: prefixLength >= 1"

            let expected =
                s.Cases |> List.filter (fun (id, _) -> TestId.isAncestorOrSelf ancestor id)

            let report = Runner.run env (Selection.Subtrees [ ancestor ]) (bind s.Tree)

            resultIds report
            |> List.sort
            |> shouldEqual (expected |> List.map (fst >> TestId.toString) |> List.sort)

            for (id, counter) in s.Cases do
                counter.Value
                |> shouldEqual (if TestId.isAncestorOrSelf ancestor id then 1 else 0)

        let arb =
            Arb.fromGen (
                gen {
                    let! s = SuiteGenerators.suiteWithFocus
                    let! n = Gen.choose (0, 5)
                    return s, n
                }
            )

        Check.One (propertyConfig, Prop.forAll arb property)

    [<Test>]
    let ``an unmet guard skips without executing, preserving topology`` () : unit =
        let executed = ref 0

        let body : unit -> TestOutcome =
            fun () ->
                executed.Value <- executed.Value + 1
                TestOutcome.Passed

        let tree =
            [
                Test.guarded (Condition.EnvironmentVariableSet "UNSET_VAR") (Test.case "guarded" body)
                Test.guarded (Condition.EnvironmentVariableSet "SET_VAR") (Test.case "runs" body)
            ]

        let report = Runner.run env Selection.All (bind tree)

        match report.Results with
        | [ skipped ; ran ] ->
            TestId.toString skipped.Id |> shouldEqual "guarded"

            match skipped.Outcome with
            | TestOutcome.Skipped reason -> reason.Contains "UNSET_VAR" |> shouldEqual true
            | other -> failwith (sprintf "expected Skipped, got %A" other)

            ran.Outcome |> shouldEqual TestOutcome.Passed
        | other -> failwith (sprintf "expected two results, got %A" other)

        executed.Value |> shouldEqual 1

    [<Test>]
    let ``a guard on a group applies to the whole subtree`` () : unit =
        let tree =
            [
                Test.guarded
                    (Condition.OnPlatform Platform.Windows)
                    (Test.group "g" [ Test.case "a" (fun () -> TestOutcome.Passed) ])
            ]

        let report = Runner.run env Selection.All (bind tree)

        match report.Results with
        | [ result ] ->
            TestId.toString result.Id |> shouldEqual "g/a"

            match result.Outcome with
            | TestOutcome.Skipped _ -> ()
            | other -> failwith (sprintf "expected Skipped, got %A" other)
        | other -> failwith (sprintf "expected one result, got %A" other)

    [<Test>]
    let ``an exception escaping a body becomes a Failed outcome`` () : unit =
        let tree =
            [
                Test.case "throws" (fun () -> failwith "kaboom")
                Test.case "fine" (fun () -> TestOutcome.Passed)
            ]

        let report = Runner.run env Selection.All (bind tree)

        match report.Results with
        | [ threw ; fine ] ->
            (match threw.Outcome with
             | TestOutcome.Failed message -> message.Contains "kaboom" |> shouldEqual true
             | other -> failwith (sprintf "expected Failed, got %A" other))

            fine.Outcome |> shouldEqual TestOutcome.Passed
        | other -> failwith (sprintf "expected two results, got %A" other)

    [<Test>]
    let ``tag selection selects the tagged subtree`` () : unit =
        let tree =
            [
                Test.tag "smoke" (Test.group "g" [ Test.case "a" (fun () -> TestOutcome.Passed) ])
                Test.case "untagged" (fun () -> TestOutcome.Passed)
            ]

        let report = Runner.run env (Selection.Tagged (tag' "smoke")) (bind tree)
        resultIds report |> shouldEqual [ "g/a" ]

    [<Test>]
    let ``selecting the family root enumerates and runs every key`` () : unit =
        let familyDef : IndexedFamily<string> =
            {
                ListKeys = fun () -> [ seg "k1", name "k1" ; seg "k2", name "k2" ]
                Resolve =
                    fun key ->
                        match Segment.toString key with
                        | "k1" -> Some "one"
                        | "k2" -> Some "two"
                        | _ -> None
            }

        let ran = ref []

        let handler (input : string) : TestOutcome =
            ran.Value <- input :: ran.Value
            TestOutcome.Passed

        let tree = [ Test.indexedFamily "fam" familyDef handler ]
        let report = Runner.run env Selection.All (bind tree)
        resultIds report |> List.sort |> shouldEqual [ "fam/k1" ; "fam/k2" ]
        ran.Value |> List.sort |> shouldEqual [ "one" ; "two" ]

    [<Test>]
    let ``selecting one key resolves directly without enumerating`` () : unit =
        let listed = ref 0

        let familyDef : IndexedFamily<string> =
            {
                ListKeys =
                    fun () ->
                        listed.Value <- listed.Value + 1
                        [ seg "k1", name "k1" ; seg "k2", name "k2" ]
                Resolve =
                    fun key ->
                        match Segment.toString key with
                        | "k1" -> Some "one"
                        | "k2" -> Some "two"
                        | _ -> None
            }

        let tree = [ Test.indexedFamily "fam" familyDef (fun _ -> TestOutcome.Passed) ]
        let report = Runner.run env (Selection.Subtrees [ id' "fam/k2" ]) (bind tree)
        resultIds report |> shouldEqual [ "fam/k2" ]

        report.Results
        |> List.map (fun r -> r.Outcome)
        |> shouldEqual [ TestOutcome.Passed ]

        listed.Value |> shouldEqual 0

    [<Test>]
    let ``selecting an unknown key fails loudly`` () : unit =
        let familyDef : IndexedFamily<string> =
            {
                ListKeys = fun () -> []
                Resolve = fun _ -> None
            }

        let tree =
            [ Test.indexedFamily "fam" familyDef (fun (_ : string) -> TestOutcome.Passed) ]

        let report = Runner.run env (Selection.Subtrees [ id' "fam/missing" ]) (bind tree)

        match report.Results with
        | [ result ] ->
            TestId.toString result.Id |> shouldEqual "fam/missing"

            match result.Outcome with
            | TestOutcome.Failed message -> message.Contains "missing" |> shouldEqual true
            | other -> failwith (sprintf "expected Failed, got %A" other)
        | other -> failwith (sprintf "expected one result, got %A" other)

    [<Test>]
    let ``an unmet guard on a family skips without enumerating`` () : unit =
        let listed = ref 0

        let familyDef : IndexedFamily<string> =
            {
                ListKeys =
                    fun () ->
                        listed.Value <- listed.Value + 1
                        []
                Resolve = fun _ -> None
            }

        let tree =
            [
                Test.guarded
                    (Condition.EnvironmentVariableSet "UNSET_VAR")
                    (Test.indexedFamily "fam" familyDef (fun (_ : string) -> TestOutcome.Passed))
            ]

        let report = Runner.run env Selection.All (bind tree)
        listed.Value |> shouldEqual 0

        match report.Results with
        | [ result ] ->
            match result.Outcome with
            | TestOutcome.Skipped _ -> ()
            | other -> failwith (sprintf "expected Skipped, got %A" other)
        | other -> failwith (sprintf "expected one result, got %A" other)

    [<Test>]
    let ``a dynamic subtree expands and runs when selected`` () : unit =
        let tree =
            [
                Test.dynamic
                    "dyn"
                    (fun () ->
                        [
                            Dynamic.case "a" (fun () -> TestOutcome.Passed)
                            Dynamic.group
                                "nested"
                                [ Dynamic.case "b" (fun () -> TestOutcome.Failed "expected failure") ]
                        ]
                    )
            ]

        let report = Runner.run env Selection.All (bind tree)
        resultIds report |> shouldEqual [ "dyn/a" ; "dyn/nested/b" ]

        report.Results
        |> List.map (fun r -> r.Outcome)
        |> shouldEqual [ TestOutcome.Passed ; TestOutcome.Failed "expected failure" ]

    [<Test>]
    let ``selecting inside a dynamic subtree runs only the selected test`` () : unit =
        let aRan = ref 0

        let tree =
            [
                Test.dynamic
                    "dyn"
                    (fun () ->
                        [
                            Dynamic.case
                                "a"
                                (fun () ->
                                    aRan.Value <- aRan.Value + 1
                                    TestOutcome.Passed
                                )
                            Dynamic.group "nested" [ Dynamic.case "b" (fun () -> TestOutcome.Passed) ]
                        ]
                    )
            ]

        let report = Runner.run env (Selection.Subtrees [ id' "dyn/nested/b" ]) (bind tree)
        resultIds report |> shouldEqual [ "dyn/nested/b" ]
        aRan.Value |> shouldEqual 0

    [<Test>]
    let ``an unselected dynamic node's factory is never executed`` () : unit =
        let called = ref 0

        let tree =
            [
                Test.dynamic
                    "dyn"
                    (fun () ->
                        called.Value <- called.Value + 1
                        []
                    )
                Test.case "other" (fun () -> TestOutcome.Passed)
            ]

        let report = Runner.run env (Selection.Subtrees [ id' "other" ]) (bind tree)
        resultIds report |> shouldEqual [ "other" ]
        called.Value |> shouldEqual 0

    [<Test>]
    let ``a throwing dynamic factory becomes a Failed result at the root`` () : unit =
        let tree = [ Test.dynamic "dyn" (fun () -> failwith "no database") ]
        let report = Runner.run env Selection.All (bind tree)

        match report.Results with
        | [ result ] ->
            TestId.toString result.Id |> shouldEqual "dyn"

            match result.Outcome with
            | TestOutcome.Failed message -> message.Contains "no database" |> shouldEqual true
            | other -> failwith (sprintf "expected Failed, got %A" other)
        | other -> failwith (sprintf "expected one result, got %A" other)

    [<Test>]
    let ``an invalid dynamic expansion fails atomically, before any body runs`` () : unit =
        // Validation of the complete expansion precedes execution: a malformed dynamic tree
        // must not run its well-formed prefix first.
        let ran = ref 0

        let body : unit -> TestOutcome =
            fun () ->
                ran.Value <- ran.Value + 1
                TestOutcome.Passed

        let tree =
            [
                Test.dynamic "dyn" (fun () -> [ Dynamic.case "same" body ; Dynamic.case "same" body ])
            ]

        let report = Runner.run env Selection.All (bind tree)
        ran.Value |> shouldEqual 0

        match report.Results with
        | [ result ] ->
            TestId.toString result.Id |> shouldEqual "dyn"

            match result.Outcome with
            | TestOutcome.Failed message -> message.Contains "duplicate" |> shouldEqual true
            | other -> failwith (sprintf "expected Failed, got %A" other)
        | other -> failwith (sprintf "expected one result, got %A" other)

    [<Test>]
    let ``an invalid name anywhere in a dynamic expansion fails atomically`` () : unit =
        let ran = ref 0

        let body : unit -> TestOutcome =
            fun () ->
                ran.Value <- ran.Value + 1
                TestOutcome.Passed

        let tree =
            [
                Test.dynamic
                    "dyn"
                    (fun () ->
                        [
                            Dynamic.case "fine" body
                            Dynamic.group "nested" [ Dynamic.case "   " body ]
                        ]
                    )
            ]

        let report = Runner.run env Selection.All (bind tree)
        ran.Value |> shouldEqual 0

        match report.Results with
        | [ result ] ->
            match result.Outcome with
            | TestOutcome.Failed message -> message.Contains "invalid name" |> shouldEqual true
            | other -> failwith (sprintf "expected Failed, got %A" other)
        | other -> failwith (sprintf "expected one result, got %A" other)

    [<Test>]
    let ``duplicate indexed keys fail the family atomically, before any case runs`` () : unit =
        let ran = ref 0

        let familyDef : IndexedFamily<string> =
            {
                ListKeys = fun () -> [ seg "k", name "k" ; seg "k", name "k" ]
                Resolve = fun _ -> Some "input"
            }

        let handler (_ : string) : TestOutcome =
            ran.Value <- ran.Value + 1
            TestOutcome.Passed

        let tree = [ Test.indexedFamily "fam" familyDef handler ]
        let report = Runner.run env Selection.All (bind tree)
        ran.Value |> shouldEqual 0

        match report.Results with
        | [ result ] ->
            TestId.toString result.Id |> shouldEqual "fam"

            match result.Outcome with
            | TestOutcome.Failed message -> message.Contains "duplicate keys" |> shouldEqual true
            | other -> failwith (sprintf "expected Failed, got %A" other)
        | other -> failwith (sprintf "expected one result, got %A" other)

    [<Test>]
    let ``a selector deeper than a family key is unmatched, not truncated`` () : unit =
        let resolved = ref 0

        let familyDef : IndexedFamily<string> =
            {
                ListKeys = fun () -> [ seg "k", name "k" ]
                Resolve =
                    fun _ ->
                        resolved.Value <- resolved.Value + 1
                        Some "input"
            }

        let tree = [ Test.indexedFamily "fam" familyDef (fun _ -> TestOutcome.Passed) ]

        let report =
            Runner.run env (Selection.Subtrees [ id' "fam/k/nonexistent" ]) (bind tree)

        report.Results |> shouldEqual []
        resolved.Value |> shouldEqual 0
        report.UnmatchedSelectors |> List.length |> shouldEqual 1
        RunReport.hasFailures report |> shouldEqual true

    [<Test>]
    let ``a mistyped id is reported as unmatched, never a green zero-test run`` () : unit =
        let tree = [ Test.case "real" (fun () -> TestOutcome.Passed) ]

        let report =
            Runner.run env (Selection.Subtrees [ id' "does-not-exist" ]) (bind tree)

        report.Results |> shouldEqual []

        report.UnmatchedSelectors
        |> List.exists (fun u -> u.Contains "does-not-exist")
        |> shouldEqual true

        RunReport.hasFailures report |> shouldEqual true

    [<Test>]
    let ``matched selectors are not reported as unmatched`` () : unit =
        let tree =
            [
                Test.group "g" [ Test.case "a" (fun () -> TestOutcome.Passed) ]
                Test.group "empty" []
            ]

        // A leaf, a group, and an empty-but-existing group all resolve.
        let report =
            Runner.run env (Selection.Subtrees [ id' "g/a" ; id' "g" ; id' "empty" ]) (bind tree)

        report.UnmatchedSelectors |> shouldEqual []
        RunReport.hasFailures report |> shouldEqual false

    [<Test>]
    let ``a selection below a guarded-off dynamic root is answered by the skip`` () : unit =
        let tree =
            [
                Test.guarded
                    (Condition.EnvironmentVariableSet "UNSET_VAR")
                    (Test.dynamic "dyn" (fun () -> [ Dynamic.case "a" (fun () -> TestOutcome.Passed) ]))
            ]

        let report = Runner.run env (Selection.Subtrees [ id' "dyn/a" ]) (bind tree)

        match report.Results with
        | [ result ] ->
            TestId.toString result.Id |> shouldEqual "dyn"

            match result.Outcome with
            | TestOutcome.Skipped _ -> ()
            | other -> failwith (sprintf "expected Skipped, got %A" other)
        | other -> failwith (sprintf "expected one result, got %A" other)

        report.UnmatchedSelectors |> shouldEqual []

    [<Test>]
    let ``a tag that matches nothing is unmatched`` () : unit =
        let tree = [ Test.tag "real" (Test.case "a" (fun () -> TestOutcome.Passed)) ]
        let report = Runner.run env (Selection.Tagged (tag' "imaginary")) (bind tree)
        report.Results |> shouldEqual []
        report.UnmatchedSelectors |> List.length |> shouldEqual 1
        RunReport.hasFailures report |> shouldEqual true

        let matchedReport = Runner.run env (Selection.Tagged (tag' "real")) (bind tree)
        matchedReport.UnmatchedSelectors |> shouldEqual []

    [<Test>]
    let ``rich suites: running everything matches the model exactly`` () : unit =
        // The generator composes cases, groups, met and unmet guards, tags, indexed
        // families, and dynamic subtrees, and predicts every result and every body
        // execution.
        let property (s : RichSuite) : unit =
            let report =
                Runner.run RichSuiteGenerators.modelEnvironment Selection.All (bind s.Tree)

            report.UnmatchedSelectors |> shouldEqual []

            report.Results
            |> List.map (fun r ->
                TestId.toString r.Id,
                (match r.Outcome with
                 | TestOutcome.Passed -> false
                 | TestOutcome.Skipped _ -> true
                 | TestOutcome.Failed message ->
                     failwith (sprintf "unexpected failure at %s: %s" (TestId.toString r.Id) message))
            )
            |> List.sort
            |> shouldEqual (
                s.Expected
                |> List.map (fun (id, skipped) -> TestId.toString id, skipped)
                |> List.sort
            )

            for (id, counter, runs) in s.Counters do
                if counter.Value <> (if runs then 1 else 0) then
                    failwith (
                        sprintf
                            "body at %s executed %d times, expected %d"
                            (TestId.toString id)
                            counter.Value
                            (if runs then 1 else 0)
                    )

        Check.One (propertyConfig, Prop.forAll (Arb.fromGen RichSuiteGenerators.rich) property)

    [<Test>]
    let ``async and task bodies run and report like sync ones`` () : unit =
        let tree =
            [
                Test.caseAsync
                    "async-pass"
                    (async {
                        do! Async.SwitchToThreadPool ()
                        return TestOutcome.Passed
                    })
                Test.caseAsync "async-fail" (async { return TestOutcome.Failed "async says no" })
                Test.caseAsync "async-throw" (async { return failwith "async kaboom" })
                Test.caseTask "task-pass" (fun _ -> System.Threading.Tasks.Task.FromResult TestOutcome.Passed)
                Test.caseTask
                    "task-throw"
                    (fun _ -> System.Threading.Tasks.Task.FromException<TestOutcome> (System.Exception "task kaboom"))
            ]

        let report = Runner.run env Selection.All (bind tree)

        report.Results
        |> List.map (fun r ->
            TestId.toString r.Id,
            (match r.Outcome with
             | TestOutcome.Passed -> "pass"
             | TestOutcome.Failed m when m.Contains "kaboom" -> "threw"
             | TestOutcome.Failed _ -> "fail"
             | TestOutcome.Skipped _ -> "skip")
        )
        |> shouldEqual
            [
                "async-pass", "pass"
                "async-fail", "fail"
                "async-throw", "threw"
                "task-pass", "pass"
                "task-throw", "threw"
            ]

    [<Test>]
    let ``bodies receive the run's cancellation token`` () : unit =
        use source = new System.Threading.CancellationTokenSource ()
        let received = ref System.Threading.CancellationToken.None

        let tree =
            [
                Test.caseTask
                    "observer"
                    (fun ct ->
                        received.Value <- ct
                        System.Threading.Tasks.Task.FromResult TestOutcome.Passed
                    )
            ]

        let report = Runner.runCancellable source.Token env Selection.All (bind tree)

        report.Results
        |> List.map (fun r -> r.Outcome)
        |> shouldEqual [ TestOutcome.Passed ]

        received.Value |> shouldEqual source.Token
        report.Interrupted |> shouldEqual false

    [<Test>]
    let ``async bodies observe the run's cancellation token`` () : unit =
        // TestBody.ofAsync must start the computation with the run's token, so that
        // cancelling the run cancels async bodies too.
        use source = new System.Threading.CancellationTokenSource ()
        let received = ref System.Threading.CancellationToken.None

        let tree =
            [
                Test.caseAsync
                    "observer"
                    (async {
                        let! ct = Async.CancellationToken
                        received.Value <- ct
                        return TestOutcome.Passed
                    })
            ]

        let report = Runner.runCancellable source.Token env Selection.All (bind tree)

        report.Results
        |> List.map (fun r -> r.Outcome)
        |> shouldEqual [ TestOutcome.Passed ]

        received.Value |> shouldEqual source.Token

    [<Test>]
    let ``a pre-cancelled token runs nothing and marks the run interrupted`` () : unit =
        use source = new System.Threading.CancellationTokenSource ()
        source.Cancel ()
        let ran = ref 0

        let tree =
            [
                Test.case
                    "never"
                    (fun () ->
                        ran.Value <- ran.Value + 1
                        TestOutcome.Passed
                    )
            ]

        // Even with a mistyped selector: an interrupted run cannot claim a selector
        // matched nothing.
        let report =
            Runner.runCancellable source.Token env (Selection.Subtrees [ id' "bogus" ]) (bind tree)

        ran.Value |> shouldEqual 0
        report.Results |> shouldEqual []
        report.Interrupted |> shouldEqual true
        report.UnmatchedSelectors |> shouldEqual []

    [<Test>]
    let ``cancellation between tests stops the run`` () : unit =
        use source = new System.Threading.CancellationTokenSource ()
        let secondRan = ref 0

        let tree =
            [
                Test.case
                    "first cancels"
                    (fun () ->
                        source.Cancel ()
                        TestOutcome.Passed
                    )
                Test.case
                    "second"
                    (fun () ->
                        secondRan.Value <- secondRan.Value + 1
                        TestOutcome.Passed
                    )
            ]

        let report = Runner.runCancellable source.Token env Selection.All (bind tree)

        report.Results
        |> List.map (fun r -> TestId.toString r.Id, r.Outcome)
        |> shouldEqual [ "first cancels", TestOutcome.Passed ]

        secondRan.Value |> shouldEqual 0
        report.Interrupted |> shouldEqual true

    [<Test>]
    let ``an in-flight cancellation reports as skipped, not failed`` () : unit =
        use source = new System.Threading.CancellationTokenSource ()

        let tree =
            [
                Test.caseTask
                    "cancels mid-flight"
                    (fun _ ->
                        source.Cancel ()
                        System.Threading.Tasks.Task.FromCanceled<TestOutcome> source.Token
                    )
            ]

        let report = Runner.runCancellable source.Token env Selection.All (bind tree)

        match report.Results with
        | [ result ] ->
            match result.Outcome with
            | TestOutcome.Skipped reason -> reason.Contains "cancelled" |> shouldEqual true
            | other -> failwith (sprintf "expected Skipped, got %A" other)
        | other -> failwith (sprintf "expected one result, got %A" other)

        report.Interrupted |> shouldEqual true

    [<Test>]
    let ``indexed families accept asynchronous handlers`` () : unit =
        let familyDef : IndexedFamily<int> =
            {
                ListKeys = fun () -> [ seg "k1", name "k1" ; seg "k2", name "k2" ]
                Resolve =
                    fun key ->
                        match System.Int32.TryParse (Segment.toString key |> fun s -> s.Substring 1) with
                        | true, n -> Some n
                        | false, _ -> None
            }

        let handler (n : int) : Async<TestOutcome> =
            async {
                do! Async.SwitchToThreadPool ()

                return
                    if n > 0 then
                        TestOutcome.Passed
                    else
                        TestOutcome.Failed "bad key"
            }

        let tree = [ Test.indexedFamilyAsync "fam" familyDef handler ]
        let report = Runner.run env Selection.All (bind tree)
        resultIds report |> List.sort |> shouldEqual [ "fam/k1" ; "fam/k2" ]

        report.Results
        |> List.forall (fun r -> r.Outcome = TestOutcome.Passed)
        |> shouldEqual true

    [<Test>]
    let ``dynamic subtrees accept asynchronous cases`` () : unit =
        let tree =
            [
                Test.dynamic
                    "dyn"
                    (fun () ->
                        [
                            Dynamic.caseAsync
                                "a"
                                (async {
                                    do! Async.SwitchToThreadPool ()
                                    return TestOutcome.Passed
                                })
                        ]
                    )
            ]

        let report = Runner.run env Selection.All (bind tree)

        report.Results
        |> List.map (fun r -> TestId.toString r.Id, r.Outcome)
        |> shouldEqual [ "dyn/a", TestOutcome.Passed ]

    [<Test>]
    let ``report counts partition the results`` () : unit =
        let tree =
            [
                Test.case "pass" (fun () -> TestOutcome.Passed)
                Test.case "fail" (fun () -> TestOutcome.Failed "boom")
                Test.guarded
                    (Condition.EnvironmentVariableSet "UNSET_VAR")
                    (Test.case "skip" (fun () -> TestOutcome.Passed))
            ]

        let report = Runner.run env Selection.All (bind tree)
        RunReport.passedCount report |> shouldEqual 1
        RunReport.failedCount report |> shouldEqual 1
        RunReport.skippedCount report |> shouldEqual 1
        RunReport.hasFailures report |> shouldEqual true

    [<Test>]
    let ``observed events announce exactly the report, in serial grammar`` () : unit =
        // The event stream is the report, incrementally: every result is announced by
        // exactly one TestFinished in report order, and a TestStarted appears exactly
        // when a body actually executes, immediately before that body's TestFinished.
        let property (s : RichSuite) : unit =
            let events = ResizeArray<RunEvent> ()

            let report =
                Runner.runObserved
                    events.Add
                    System.Threading.CancellationToken.None
                    RichSuiteGenerators.modelEnvironment
                    Selection.All
                    (bind s.Tree)

            let events = List.ofSeq events

            events
            |> List.choose (fun e ->
                match e with
                | RunEvent.TestFinished r -> Some r
                | RunEvent.TestStarted _ -> None
            )
            |> shouldEqual report.Results

            // Serial grammar: a started test finishes before anything else happens.
            let rec grammar (events : RunEvent list) : unit =
                match events with
                | [] -> ()
                | RunEvent.TestStarted (id, _) :: RunEvent.TestFinished r :: rest ->
                    r.Id |> shouldEqual id
                    grammar rest
                | RunEvent.TestFinished _ :: rest -> grammar rest
                | RunEvent.TestStarted _ :: _ -> failwith "a started test must finish next"

            grammar events

            // Starts are exactly the bodies the model says execute: a guard-skipped test
            // never starts.
            events
            |> List.choose (fun e ->
                match e with
                | RunEvent.TestStarted (id, _) -> Some (TestId.toString id)
                | RunEvent.TestFinished _ -> None
            )
            |> List.sort
            |> shouldEqual (
                s.Counters
                |> List.choose (fun (id, _, runs) -> if runs then Some (TestId.toString id) else None)
                |> List.sort
            )

        Check.One (propertyConfig, Prop.forAll (Arb.fromGen RichSuiteGenerators.rich) property)
