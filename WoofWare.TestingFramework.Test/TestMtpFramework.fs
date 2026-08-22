namespace WoofWare.TestingFramework.Test

#nowarn "57" // TreeNodeFilter is experimental in Microsoft.Testing.Platform

open System
open FsCheck
open FsCheck.FSharp
open FsUnitTyped
open Microsoft.Testing.Platform.Extensions.Messages
open Microsoft.Testing.Platform.Requests
open NUnit.Framework
open WoofWare.TestingFramework
open WoofWare.TestingFramework.Mtp

[<TestFixture>]
[<Parallelizable(ParallelScope.All)>]
module TestMtpFramework =

    let private propertyConfig : Config = Config.QuickThrowOnFailure.WithMaxTest 200

    let private trivialPlan : BoundPlan =
        let definition =
            { TestSuiteDefinition.empty with
                Tree = [ Test.case "anchor" (fun () -> TestOutcome.Passed) ]
            }

        match Engine.bind definition [] with
        | Ok plan -> plan
        | Error errors -> failwith (errors |> List.map BindError.describe |> String.concat "; ")

    [<Test>]
    let ``a uid-list filter selects exactly those subtrees`` () : unit =
        let property (ids : TestId list) : unit =
            let filter =
                TestNodeUidListFilter (ids |> List.map (MtpMapping.uid >> TestNodeUid) |> List.toArray)

            MtpConvert.selectionOfFilter trivialPlan filter
            |> shouldEqual (Ok (Selection.Subtrees ids))

        let gen = Gen.listOf Generators.testId
        Check.One (propertyConfig, Prop.forAll (Arb.fromGen gen) property)

    [<Test>]
    let ``a malformed uid is an error, not an empty selection`` () : unit =
        for malformed in [ "/not%GGvalid" ; "missing-leading-slash" ] do
            let filter = TestNodeUidListFilter [| TestNodeUid malformed |]

            match MtpConvert.selectionOfFilter trivialPlan filter with
            | Error message -> message |> shouldContainText malformed
            | Ok selection -> failwith (sprintf "expected an error, got %A" selection)

    [<Test>]
    let ``no filter means run everything`` () : unit =
        MtpConvert.selectionOfFilter trivialPlan null |> shouldEqual (Ok Selection.All)

        MtpConvert.selectionOfFilter trivialPlan (NopFilter ())
        |> shouldEqual (Ok Selection.All)

    let private update (state : MtpNodeState) : MtpNodeUpdate =
        {
            Uid = "group/case"
            ParentUid = Some "group"
            DisplayName = "case"
            State = state
            Location = None
            Traits = []
            Duration = None
        }

    [<Test>]
    let ``every state reaches its platform property`` () : unit =
        let now = DateTimeOffset.UtcNow

        let stateProperty (state : MtpNodeState) : IProperty =
            let node, _ = MtpConvert.toTestNode now (update state)
            node.Properties.Single<TestNodeStateProperty> () :> IProperty

        (stateProperty MtpNodeState.Discovered).GetType ()
        |> shouldEqual typeof<DiscoveredTestNodeStateProperty>

        let containerNode, _ = MtpConvert.toTestNode now (update MtpNodeState.Container)

        containerNode.Properties.OfType<TestNodeStateProperty> () |> shouldEqual [||]

        (stateProperty MtpNodeState.InProgress).GetType ()
        |> shouldEqual typeof<InProgressTestNodeStateProperty>

        (stateProperty MtpNodeState.Passed).GetType ()
        |> shouldEqual typeof<PassedTestNodeStateProperty>

        match stateProperty (MtpNodeState.Failed "boom") with
        | :? FailedTestNodeStateProperty as p -> p.Explanation |> shouldEqual "boom"
        | p -> failwith (sprintf "unexpected property %A" p)

        match stateProperty (MtpNodeState.Skipped "later") with
        | :? SkippedTestNodeStateProperty as p -> p.Explanation |> shouldEqual "later"
        | p -> failwith (sprintf "unexpected property %A" p)

        match stateProperty (MtpNodeState.Error "bad") with
        | :? ErrorTestNodeStateProperty as p -> p.Explanation |> shouldEqual "bad"
        | p -> failwith (sprintf "unexpected property %A" p)

    [<Test>]
    let ``uid, parent, location, traits, and duration pass through`` () : unit =
        let now = DateTimeOffset.UtcNow

        let node, parent =
            MtpConvert.toTestNode
                now
                { update MtpNodeState.Passed with
                    Location =
                        Some
                            {
                                FilePath = "/tmp/case.txt"
                                StartLine = 3
                                EndLine = 7
                            }
                    Traits = [ "slow" ; "golden" ]
                    Duration = Some (TimeSpan.FromSeconds 2.0)
                }

        node.Uid |> shouldEqual (TestNodeUid "group/case")
        node.DisplayName |> shouldEqual "case"
        parent |> shouldEqual (Some (TestNodeUid "group"))

        let location = node.Properties.Single<TestFileLocationProperty> ()
        location.FilePath |> shouldEqual "/tmp/case.txt"
        location.LineSpan.Start.Line |> shouldEqual 3
        location.LineSpan.End.Line |> shouldEqual 7

        node.Properties.OfType<TestMetadataProperty> ()
        |> Array.map (fun t -> t.Key)
        |> Array.sort
        |> shouldEqual [| "golden" ; "slow" |]

        let timing = node.Properties.Single<TimingProperty> ()
        timing.GlobalTiming.Duration |> shouldEqual (TimeSpan.FromSeconds 2.0)
        timing.GlobalTiming.EndTime |> shouldEqual now

    [<Test>]
    let ``a root update has no parent uid`` () : unit =
        let node, parent =
            MtpConvert.toTestNode
                DateTimeOffset.UtcNow
                { update MtpNodeState.Passed with
                    Uid = "root"
                    ParentUid = None
                }

        node.Uid |> shouldEqual (TestNodeUid "root")
        parent |> shouldEqual None
