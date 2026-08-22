namespace WoofWare.TestingFramework.Test

open FsCheck
open FsCheck.FSharp
open FsUnitTyped
open NUnit.Framework
open WoofWare.TestingFramework
open WoofWare.TestingFramework.Mtp

[<TestFixture>]
[<Parallelizable(ParallelScope.All)>]
module TestMtpMapping =

    let private propertyConfig : Config = Config.QuickThrowOnFailure.WithMaxTest 200

    let private bind (tree : TestTree list) : BoundPlan =
        let definition =
            { TestSuiteDefinition.empty with
                Tree = tree
            }

        match Engine.bind definition [] with
        | Ok plan -> plan
        | Error errors -> failwith (errors |> List.map BindError.describe |> String.concat "; ")

    [<Test>]
    let ``parentUid strips exactly the last segment`` () : unit =
        let property (id : TestId, segment : Segment) : unit =
            let child = TestId.child id (TestPath.singleton segment)
            MtpMapping.parentUid child |> shouldEqual (Some (MtpMapping.uid id))

        let gen = Gen.zip Generators.testId Generators.segment
        Check.One (propertyConfig, Prop.forAll (Arb.fromGen gen) property)

    [<Test>]
    let ``a root node has no parent uid`` () : unit =
        let property (segment : Segment) : unit =
            let root = TestId.ofPath (TestPath.singleton segment)
            MtpMapping.parentUid root |> shouldEqual None

        Check.One (propertyConfig, Prop.forAll (Arb.fromGen Generators.segment) property)

    [<Test>]
    let ``uids are never blank and round-trip exactly`` () : unit =
        let property (id : TestId) : unit =
            let uid = MtpMapping.uid id
            System.String.IsNullOrWhiteSpace uid |> shouldEqual false
            MtpMapping.parseUid uid |> shouldEqual (Some id)

        Check.One (propertyConfig, Prop.forAll (Arb.fromGen Generators.testId) property)

    [<Test>]
    let ``discovery updates flatten the forest exactly`` () : unit =
        // One update per discovered node, uids distinct, parents strictly before their
        // children, and every update's structural parent agrees with the parent derived
        // from its own uid.
        let property (s : RichSuite) : unit =
            let discovered =
                Discovery.discover
                    {
                        ExpandIndexedFamilies = true
                    }
                    (bind s.Tree)

            let updates = MtpMapping.discoveryUpdates discovered

            let rec nodes (n : DiscoveredNode) : DiscoveredNode list = n :: (n.Children |> List.collect nodes)

            let allNodes = discovered |> List.collect nodes

            List.length updates |> shouldEqual (List.length allNodes)

            let uids = updates |> List.map (fun u -> u.Uid)
            List.distinct uids |> shouldEqual uids

            for update in updates do
                let id =
                    match MtpMapping.parseUid update.Uid with
                    | Some id -> id
                    | None -> failwith (sprintf "uid '%s' does not round-trip" update.Uid)

                update.ParentUid |> shouldEqual (MtpMapping.parentUid id)

                match update.ParentUid with
                | None -> ()
                | Some parent ->
                    // Parents are published strictly before their children.
                    let parentIndex = uids |> List.findIndex (fun u -> u = parent)
                    let childIndex = uids |> List.findIndex (fun u -> u = update.Uid)

                    if parentIndex >= childIndex then
                        failwith (sprintf "parent %s published after child %s" parent update.Uid)

            // The mapping is faithful per node: display name, traits, and state.
            for node in allNodes do
                let update = updates |> List.find (fun u -> u.Uid = MtpMapping.uid node.Id)
                update.DisplayName |> shouldEqual (TestName.toString node.DisplayName)
                update.Traits |> shouldEqual (node.Tags |> List.map Tag.toString)

                match update.State with
                | MtpNodeState.Discovered ->
                    node.Diagnostics |> shouldEqual []

                    match node.Kind with
                    | DiscoveredKind.Case
                    | DiscoveredKind.IndexedCase
                    | DiscoveredKind.DynamicRoot -> ()
                    | kind -> failwith (sprintf "structure node %A discovered as a test" kind)
                | MtpNodeState.Container ->
                    node.Diagnostics |> shouldEqual []

                    match node.Kind with
                    | DiscoveredKind.Group
                    | DiscoveredKind.IndexedFamily -> ()
                    | kind -> failwith (sprintf "runnable node %A published as structure" kind)
                | MtpNodeState.Error _ -> node.Diagnostics |> shouldNotEqual []
                | state -> failwith (sprintf "unexpected discovery state %A" state)

        Check.One (propertyConfig, Prop.forAll (Arb.fromGen RichSuiteGenerators.rich) property)

    [<Test>]
    let ``run events map faithfully to node updates`` () : unit =
        let property (s : RichSuite) : unit =
            let events = ResizeArray<RunEvent> ()

            Runner.runObserved
                events.Add
                System.Threading.CancellationToken.None
                RichSuiteGenerators.modelEnvironment
                Selection.All
                (bind s.Tree)
            |> ignore<RunReport>

            for event in events do
                let update = MtpMapping.ofRunEvent event

                match event with
                | RunEvent.TestStarted (id, displayName) ->
                    update.Uid |> shouldEqual (MtpMapping.uid id)
                    update.DisplayName |> shouldEqual (TestName.toString displayName)
                    update.State |> shouldEqual MtpNodeState.InProgress
                    update.Duration |> shouldEqual None
                | RunEvent.TestFinished result ->
                    update.Uid |> shouldEqual (MtpMapping.uid result.Id)
                    update.Duration |> shouldEqual (Some result.Duration)

                    match result.Outcome, update.State with
                    | TestOutcome.Passed, MtpNodeState.Passed -> ()
                    | TestOutcome.Failed message, MtpNodeState.Failed m -> m |> shouldEqual message
                    | TestOutcome.Skipped reason, MtpNodeState.Skipped r -> r |> shouldEqual reason
                    | outcome, state -> failwith (sprintf "outcome %A mapped to state %A" outcome state)

                update.ParentUid
                |> shouldEqual (MtpMapping.parentUid (MtpMapping.parseUid update.Uid |> Option.get))

        Check.One (propertyConfig, Prop.forAll (Arb.fromGen RichSuiteGenerators.rich) property)

    [<Test>]
    let ``failure and skip outcomes map to their states`` () : unit =
        let tree =
            [
                Test.case "fails" (fun () -> TestOutcome.Failed "boom")
                Test.guarded
                    (Condition.EnvironmentVariableSet "UNSET_VAR")
                    (Test.case "skipped" (fun () -> TestOutcome.Passed))
            ]

        let events = ResizeArray<RunEvent> ()

        Runner.runObserved
            events.Add
            System.Threading.CancellationToken.None
            RichSuiteGenerators.modelEnvironment
            Selection.All
            (bind tree)
        |> ignore<RunReport>

        let stateOf (uid : string) : MtpNodeState =
            events
            |> Seq.pick (fun e ->
                match MtpMapping.ofRunEvent e with
                | u when u.Uid = uid ->
                    match u.State with
                    | MtpNodeState.InProgress -> None
                    | state -> Some state
                | _ -> None
            )

        stateOf "/fails" |> shouldEqual (MtpNodeState.Failed "boom")

        match stateOf "/skipped" with
        | MtpNodeState.Skipped _ -> ()
        | state -> failwith (sprintf "expected a skip, got %A" state)
