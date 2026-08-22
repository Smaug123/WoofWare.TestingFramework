namespace WoofWare.TestingFramework.Test

open FsCheck
open FsCheck.FSharp
open WoofWare.TestingFramework

/// A generated code-declared suite together with the ground truth about it: every case's
/// expected id and an execution counter its body increments.
type GeneratedSuite =
    {
        Tree : TestTree list
        /// One entry per case, in declaration order.
        Cases : (TestId * int ref) list
    }

[<RequireQualifiedAccess>]
module SuiteGenerators =

    let private namePool : string list =
        [ "alpha" ; "beta" ; "gamma" ; "delta" ; "epsilon" ; "zeta" ]

    /// Distinct names for a sibling list, so the generated tree always binds cleanly.
    let private distinctNames (count : int) : Gen<string list> =
        gen {
            let! shuffled = Gen.shuffle namePool
            return shuffled |> Array.toList |> List.truncate count
        }

    let rec private treeAt
        (depth : int)
        (parentId : TestId option)
        (name : string)
        : Gen<TestTree * (TestId * int ref) list>
        =
        let id =
            let path =
                match Segment.make name with
                | Some s -> TestPath.singleton s
                | None -> failwith "generator invariant: names are non-empty"

            match parentId with
            | None -> TestId.ofPath path
            | Some parent -> TestId.child parent path

        let caseGen : Gen<TestTree * (TestId * int ref) list> =
            gen {
                let counter = ref 0

                let body : unit -> TestOutcome =
                    fun () ->
                        counter.Value <- counter.Value + 1
                        TestOutcome.Passed

                return Test.case name body, [ id, counter ]
            }

        if depth <= 0 then
            caseGen
        else
            Gen.frequency
                [
                    2, caseGen
                    1,
                    gen {
                        let! childCount = Gen.choose (0, 3)
                        let! names = distinctNames childCount

                        let! children = names |> List.map (treeAt (depth - 1) (Some id)) |> Gen.sequenceToList

                        let cases = children |> List.collect snd
                        return Test.group name (children |> List.map fst), cases
                    }
                ]

    /// A forest of uniquely-addressed cases and groups, with pass-through bodies that count
    /// their executions.
    let suite : Gen<GeneratedSuite> =
        gen {
            let! rootCount = Gen.choose (1, 3)
            let! names = distinctNames rootCount
            let! roots = names |> List.map (treeAt 2 None) |> Gen.sequenceToList

            // Guarantee at least one case: generated root groups may be empty.
            let! anchor = treeAt 0 None "omega"

            let roots = roots @ [ anchor ]

            return
                {
                    Tree = roots |> List.map fst
                    Cases = roots |> List.collect snd
                }
        }

    /// A generated suite plus one focus case chosen from it.
    let suiteWithFocus : Gen<GeneratedSuite * TestId> =
        gen {
            let! s = suite

            match s.Cases with
            | [] -> return failwith "generator invariant: the anchor case always exists"
            | cases ->
                let! (id, _) = Gen.elements cases
                return s, id
        }

/// A generated suite exercising the full plan algebra — cases, groups, guards (met and
/// unmet), tags, indexed families, and dynamic subtrees — together with a model of its
/// expected behaviour under `Selection.All` in `RichSuiteGenerators.modelEnvironment`.
type RichSuite =
    {
        Tree : TestTree list
        /// Expected results of running everything: (id, expect-skipped). Anything else
        /// (a failure, a missing or extra result) is a model violation.
        Expected : (TestId * bool) list
        /// Body-execution counters: (id, counter, whether the body should execute under
        /// `Selection.All`).
        Counters : (TestId * int ref * bool) list
    }

[<RequireQualifiedAccess>]
module RichSuiteGenerators =

    /// The fixed environment the model is computed against.
    let modelEnvironment : ConditionEnvironment =
        {
            Platform = Platform.Linux
            EnvironmentVariables = Map.ofList [ "SET_VAR", "value" ]
        }

    let private metConditions : Condition list =
        [
            Condition.EnvironmentVariableSet "SET_VAR"
            Condition.EnvironmentVariableEquals ("SET_VAR", "value")
            Condition.OnPlatform Platform.Linux
            Condition.Not (Condition.EnvironmentVariableSet "UNSET_VAR")
        ]

    let private unmetConditions : Condition list =
        [
            Condition.EnvironmentVariableSet "UNSET_VAR"
            Condition.EnvironmentVariableEquals ("SET_VAR", "other")
            Condition.OnPlatform Platform.Windows
            Condition.Not (Condition.EnvironmentVariableSet "SET_VAR")
        ]

    let private namePool : string list =
        [ "alpha" ; "beta" ; "gamma" ; "delta" ; "epsilon" ; "zeta" ]

    let private distinctNames (count : int) : Gen<string list> =
        gen {
            let! shuffled = Gen.shuffle namePool
            return shuffled |> Array.toList |> List.truncate count
        }

    let private seg (s : string) : Segment =
        match Segment.make s with
        | Some seg -> seg
        | None -> failwith "generator invariant: names are non-empty"

    let private testName (s : string) : TestName =
        match TestName.make s with
        | Some n -> n
        | None -> failwith "generator invariant: names are non-empty"

    let private childId (parentId : TestId option) (name : string) : TestId =
        let path = TestPath.singleton (seg name)

        match parentId with
        | None -> TestId.ofPath path
        | Some parent -> TestId.child parent path

    /// Generates one node named `name` under `parentId`. `unmet` is whether a guard on the
    /// path so far already fails in the model environment.
    let rec private nodeAt
        (depth : int)
        (parentId : TestId option)
        (unmet : bool)
        (name : string)
        : Gen<TestTree * (TestId * bool) list * (TestId * int ref * bool) list>
        =
        let id = childId parentId name

        let caseGen =
            gen {
                let counter = ref 0

                let run () : TestOutcome =
                    counter.Value <- counter.Value + 1
                    TestOutcome.Passed

                // The model is invariant under authoring style: sync, F# async, and
                // task-returning bodies must all behave identically.
                let! tree =
                    Gen.elements
                        [
                            Test.case name run
                            Test.caseAsync
                                name
                                (async {
                                    do! Async.SwitchToThreadPool ()
                                    return run ()
                                })
                            Test.caseTask
                                name
                                (fun _ -> System.Threading.Tasks.Task.Run<TestOutcome> (fun () -> run ()))
                        ]

                return tree, [ id, unmet ], [ id, counter, not unmet ]
            }

        let indexedGen =
            gen {
                let! keyCount = Gen.choose (1, 3)

                let keys = [ 1..keyCount ] |> List.map (fun i -> sprintf "key%d" i)

                let counters = keys |> List.map (fun k -> k, ref 0)

                let familyDef : IndexedFamily<int ref> =
                    {
                        ListKeys = fun () -> keys |> List.map (fun k -> seg k, testName k)
                        Resolve =
                            fun key ->
                                counters
                                |> List.tryFind (fun (k, _) -> k = Segment.toString key)
                                |> Option.map snd
                    }

                let handler (counter : int ref) : TestOutcome =
                    counter.Value <- counter.Value + 1
                    TestOutcome.Passed

                let tree = Test.indexedFamily name familyDef handler

                let keyIds =
                    counters
                    |> List.map (fun (k, counter) -> TestId.child id (TestPath.singleton (seg k)), counter)

                // A guarded-off family skips as one unit at its root, without enumerating.
                let expected =
                    if unmet then
                        [ id, true ]
                    else
                        keyIds |> List.map (fun (keyId, _) -> keyId, false)

                let counters =
                    keyIds |> List.map (fun (keyId, counter) -> keyId, counter, not unmet)

                return tree, expected, counters
            }

        let dynamicGen =
            gen {
                let! childCount = Gen.choose (1, 3)

                let children = [ 1..childCount ] |> List.map (fun i -> sprintf "dyn%d" i, ref 0)

                let tree =
                    Test.dynamic
                        name
                        (fun () ->
                            children
                            |> List.map (fun (childName, counter) ->
                                Dynamic.case
                                    childName
                                    (fun () ->
                                        counter.Value <- counter.Value + 1
                                        TestOutcome.Passed
                                    )
                            )
                        )

                let childIds =
                    children
                    |> List.map (fun (childName, counter) ->
                        TestId.child id (TestPath.singleton (seg childName)), counter
                    )

                // A guarded-off dynamic root skips as one unit, without expanding.
                let expected =
                    if unmet then
                        [ id, true ]
                    else
                        childIds |> List.map (fun (childId, _) -> childId, false)

                let counters =
                    childIds |> List.map (fun (childId, counter) -> childId, counter, not unmet)

                return tree, expected, counters
            }

        if depth <= 0 then
            Gen.frequency [ 3, caseGen ; 1, indexedGen ; 1, dynamicGen ]
        else
            let groupGen =
                gen {
                    let! childCount = Gen.choose (0, 3)
                    let! names = distinctNames childCount

                    let! children = names |> List.map (nodeAt (depth - 1) (Some id) unmet) |> Gen.sequenceToList

                    return
                        Test.group name (children |> List.map (fun (t, _, _) -> t)),
                        (children |> List.collect (fun (_, e, _) -> e)),
                        (children |> List.collect (fun (_, _, c) -> c))
                }

            let guardedGen =
                gen {
                    let! guardIsMet = Gen.elements [ true ; false ]

                    let! condition = Gen.elements (if guardIsMet then metConditions else unmetConditions)

                    let! (tree, expected, counters) = nodeAt (depth - 1) parentId (unmet || not guardIsMet) name

                    return Test.guarded condition tree, expected, counters
                }

            let taggedGen =
                gen {
                    let! tag = Gen.elements [ "smoke" ; "slow" ; "flaky" ]
                    let! (tree, expected, counters) = nodeAt (depth - 1) parentId unmet name
                    return Test.tag tag tree, expected, counters
                }

            Gen.frequency
                [
                    3, caseGen
                    2, groupGen
                    2, guardedGen
                    1, taggedGen
                    1, indexedGen
                    1, dynamicGen
                ]

    /// A forest covering the full plan algebra, with its expected run-all behaviour.
    let rich : Gen<RichSuite> =
        gen {
            let! rootCount = Gen.choose (1, 3)
            let! names = distinctNames rootCount
            let! roots = names |> List.map (nodeAt 3 None false) |> Gen.sequenceToList

            // Guarantee at least one case.
            let! anchor = nodeAt 0 None false "omega"

            let roots = roots @ [ anchor ]

            return
                {
                    Tree = roots |> List.map (fun (t, _, _) -> t)
                    Expected = roots |> List.collect (fun (_, e, _) -> e)
                    Counters = roots |> List.collect (fun (_, _, c) -> c)
                }
        }
