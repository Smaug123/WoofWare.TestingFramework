namespace WoofWare.TestingFramework.Test

open FsCheck
open FsCheck.FSharp
open FsUnitTyped
open NUnit.Framework
open WoofWare.TestingFramework

[<TestFixture>]
[<Parallelizable(ParallelScope.All)>]
module TestDiscovery =

    let private propertyConfig : Config = Config.QuickThrowOnFailure.WithMaxTest 200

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

    [<Test>]
    let ``discovery executes no test bodies`` () : unit =
        let property (s : GeneratedSuite) : unit =
            let plan = bind s.Tree
            Discovery.discover DiscoveryOptions.default' plan |> ignore

            Discovery.discover
                {
                    ExpandIndexedFamilies = true
                }
                plan
            |> ignore

            for (_, counter) in s.Cases do
                counter.Value |> shouldEqual 0

        Check.One (propertyConfig, Prop.forAll (Arb.fromGen SuiteGenerators.suite) property)

    [<Test>]
    let ``rich suites: discovery executes no bodies and no factories`` () : unit =
        let property (s : RichSuite) : unit =
            let plan = bind s.Tree
            Discovery.discover DiscoveryOptions.default' plan |> ignore

            Discovery.discover
                {
                    ExpandIndexedFamilies = true
                }
                plan
            |> ignore

            for (_, counter, _) in s.Counters do
                counter.Value |> shouldEqual 0

        Check.One (propertyConfig, Prop.forAll (Arb.fromGen RichSuiteGenerators.rich) property)

    [<Test>]
    let ``duplicate expansion keys are deduplicated with a diagnostic`` () : unit =
        let familyDef : IndexedFamily<string> =
            {
                ListKeys = fun () -> [ seg "k", name "k" ; seg "k", name "k" ; seg "other", name "other" ]
                Resolve = fun _ -> Some "input"
            }

        let tree =
            [ Test.indexedFamily "fam" familyDef (fun (_ : string) -> TestOutcome.Passed) ]

        match
            Discovery.discover
                {
                    ExpandIndexedFamilies = true
                }
                (bind tree)
        with
        | [ node ] ->
            node.Children
            |> List.map (fun c -> TestId.toString c.Id)
            |> shouldEqual [ "fam/k" ; "fam/other" ]

            node.Diagnostics
            |> List.exists (fun d -> d.Contains "duplicate key 'k'")
            |> shouldEqual true
        | other -> failwith (sprintf "expected one node, got %A" other)

    [<Test>]
    let ``discovery never executes a dynamic factory`` () : unit =
        let called = ref 0

        let tree =
            [
                Test.dynamic
                    "dyn"
                    (fun () ->
                        called.Value <- called.Value + 1
                        [ Dynamic.case "x" (fun () -> TestOutcome.Passed) ]
                    )
            ]

        let discovered =
            Discovery.discover
                {
                    ExpandIndexedFamilies = true
                }
                (bind tree)

        called.Value |> shouldEqual 0

        match discovered with
        | [ node ] ->
            node.Kind |> shouldEqual DiscoveredKind.DynamicRoot
            node.Children |> shouldEqual []
        | other -> failwith (sprintf "expected one node, got %A" other)

    [<Test>]
    let ``indexed families expand only on request`` () : unit =
        let listed = ref 0

        let familyDef : IndexedFamily<string> =
            {
                ListKeys =
                    fun () ->
                        listed.Value <- listed.Value + 1
                        [ seg "k1", name "k1" ; seg "k2", name "k2" ]
                Resolve = fun _ -> Some "input"
            }

        let tree = [ Test.indexedFamily "fam" familyDef (fun _ -> TestOutcome.Passed) ]
        let plan = bind tree

        match Discovery.discover DiscoveryOptions.default' plan with
        | [ node ] ->
            node.Kind |> shouldEqual DiscoveredKind.IndexedFamily
            node.Children |> shouldEqual []
        | other -> failwith (sprintf "expected one node, got %A" other)

        listed.Value |> shouldEqual 0

        match
            Discovery.discover
                {
                    ExpandIndexedFamilies = true
                }
                plan
        with
        | [ node ] ->
            listed.Value |> shouldEqual 1

            node.Children
            |> List.map (fun c -> TestId.toString c.Id, c.Kind)
            |> shouldEqual [ "fam/k1", DiscoveredKind.IndexedCase ; "fam/k2", DiscoveredKind.IndexedCase ]
        | other -> failwith (sprintf "expected one node, got %A" other)

    [<Test>]
    let ``a throwing key enumeration becomes a diagnostic, not a crash`` () : unit =
        let familyDef : IndexedFamily<string> =
            {
                ListKeys = fun () -> failwith "database is down"
                Resolve = fun _ -> None
            }

        let tree =
            [
                Test.indexedFamily "fam" familyDef (fun (_ : string) -> TestOutcome.Passed)
                Test.case "unaffected" (fun () -> TestOutcome.Passed)
            ]

        match
            Discovery.discover
                {
                    ExpandIndexedFamilies = true
                }
                (bind tree)
        with
        | [ familyNode ; caseNode ] ->
            familyNode.Children |> shouldEqual []

            familyNode.Diagnostics
            |> List.exists (fun d -> d.Contains "database is down")
            |> shouldEqual true

            caseNode.Kind |> shouldEqual DiscoveredKind.Case
        | other -> failwith (sprintf "expected two nodes, got %A" other)

    [<Test>]
    let ``guards and tags accumulate down the tree as data`` () : unit =
        let linux = Condition.OnPlatform Platform.Linux
        let ci = Condition.EnvironmentVariableSet "CI"

        let tree =
            [
                Test.guarded
                    linux
                    (Test.tag
                        "outer"
                        (Test.group
                            "g"
                            [
                                Test.guarded ci (Test.tag "inner" (Test.case "c" (fun () -> TestOutcome.Passed)))
                            ]))
            ]

        let discovered = Discovery.discover DiscoveryOptions.default' (bind tree)

        match Discovery.cases discovered with
        | [ c ] ->
            TestId.toString c.Id |> shouldEqual "g/c"
            c.Guards |> shouldEqual [ linux ; ci ]

            c.Tags
            |> List.map Tag.toString
            |> List.sort
            |> shouldEqual [ "inner" ; "outer" ]
        | other -> failwith (sprintf "expected one case, got %A" other)

    [<Test>]
    let ``discovered ids are unique across the tree`` () : unit =
        let property (s : GeneratedSuite) : unit =
            let discovered = Discovery.discover DiscoveryOptions.default' (bind s.Tree)

            let rec all (n : DiscoveredNode) : TestId list =
                n.Id :: (n.Children |> List.collect all)

            let ids = discovered |> List.collect all
            List.distinct ids |> List.length |> shouldEqual (List.length ids)

        Check.One (propertyConfig, Prop.forAll (Arb.fromGen SuiteGenerators.suite) property)
