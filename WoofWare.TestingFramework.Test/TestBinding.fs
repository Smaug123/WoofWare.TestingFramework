namespace WoofWare.TestingFramework.Test

open FsCheck
open FsCheck.FSharp
open FsUnitTyped
open NUnit.Framework
open WoofWare.TestingFramework

[<TestFixture>]
[<Parallelizable(ParallelScope.All)>]
module TestBinding =

    let private propertyConfig : Config = Config.QuickThrowOnFailure.WithMaxTest 200

    let private id' (s : string) : TestId =
        match TestId.parse s with
        | Some id -> id
        | None -> failwith "bad id"

    let private family (s : string) : FamilyId =
        match FamilyId.make s with
        | Some f -> f
        | None -> failwith "bad family"

    let private name (s : string) : TestName =
        match TestName.make s with
        | Some n -> n
        | None -> failwith "bad name"

    let private path (s : string) : TestPath =
        match TestPath.parse s with
        | Some p -> p
        | None -> failwith "bad path"

    let private passingBody : unit -> TestOutcome = fun () -> TestOutcome.Passed

    let private suiteOf (tree : TestTree list) : TestSuiteDefinition =
        { TestSuiteDefinition.empty with
            Tree = tree
        }

    let private manifestCase (casePath : string) (familyId : string) : ManifestNode =
        ManifestNode.Case
            {
                Path = path casePath
                DisplayName = name (casePath.Split '/' |> Array.last)
                Family = family familyId
                Input = CaseInputReference.File "input.json"
                Tags = []
                Provenance = None
            }

    let private loaded (nodes : ManifestNode list) : LoadedManifest =
        {
            Manifest =
                {
                    Nodes = nodes
                }
            Root = "."
        }

    let private handlerFor (familyId : string) : FamilyHandlerRegistration =
        FamilyHandlerRegistration.create (family familyId) (fun _ -> TestOutcome.Passed)

    let private discoveredIds (plan : BoundPlan) : string list =
        Discovery.discover DiscoveryOptions.default' plan
        |> Discovery.cases
        |> List.map (fun c -> TestId.toString c.Id)

    [<Test>]
    let ``a generated suite binds, and discovery lists exactly its cases`` () : unit =
        let property (s : GeneratedSuite) : unit =
            match Engine.bind (suiteOf s.Tree) [] with
            | Error errors -> failwith (errors |> List.map BindError.describe |> String.concat "; ")
            | Ok plan ->
                discoveredIds plan
                |> List.sort
                |> shouldEqual (s.Cases |> List.map (fst >> TestId.toString) |> List.sort)

        Check.One (propertyConfig, Prop.forAll (Arb.fromGen SuiteGenerators.suite) property)

    [<Test>]
    let ``duplicate sibling cases are a bind error`` () : unit =
        let tree =
            [ Test.group "g" [ Test.case "x" passingBody ; Test.case "x" passingBody ] ]

        match Engine.bind (suiteOf tree) [] with
        | Error [ BindError.DuplicateId id ] -> TestId.toString id |> shouldEqual "g/x"
        | other -> failwith (sprintf "expected exactly one duplicate-id error, got %A" other)

    [<Test>]
    let ``a case and a group with the same address are a bind error`` () : unit =
        let tree = [ Test.case "x" passingBody ; Test.group "x" [] ]

        match Engine.bind (suiteOf tree) [] with
        | Error [ BindError.DuplicateId id ] -> TestId.toString id |> shouldEqual "x"
        | other -> failwith (sprintf "expected exactly one duplicate-id error, got %A" other)

    [<Test>]
    let ``same-address groups merge their children`` () : unit =
        let tree =
            [
                Test.group "g" [ Test.case "a" passingBody ]
                Test.group "g" [ Test.case "b" passingBody ]
            ]

        match Engine.bind (suiteOf tree) [] with
        | Error errors -> failwith (errors |> List.map BindError.describe |> String.concat "; ")
        | Ok plan -> discoveredIds plan |> List.sort |> shouldEqual [ "g/a" ; "g/b" ]

    [<Test>]
    let ``manifest groups merge with code groups at the same address`` () : unit =
        let suite =
            { suiteOf [ Test.group "g" [ Test.case "code" passingBody ] ] with
                Handlers = [ handlerFor "f" ]
            }

        let manifest =
            loaded
                [
                    ManifestNode.Group
                        {
                            Path = path "g"
                            DisplayName = name "g"
                            Tags = []
                            Provenance = None
                            Children = [ manifestCase "fromManifest" "f" ]
                        }
                ]

        match Engine.bind suite [ manifest ] with
        | Error errors -> failwith (errors |> List.map BindError.describe |> String.concat "; ")
        | Ok plan -> discoveredIds plan |> List.sort |> shouldEqual [ "g/code" ; "g/fromManifest" ]

    [<Test>]
    let ``a manifest case with no registered family handler is a bind error`` () : unit =
        match Engine.bind TestSuiteDefinition.empty [ loaded [ manifestCase "x" "orphan" ] ] with
        | Error [ BindError.MissingFamilyHandler (f, id) ] ->
            FamilyId.toString f |> shouldEqual "orphan"
            TestId.toString id |> shouldEqual "x"
        | other -> failwith (sprintf "expected a missing-handler error, got %A" other)

    [<Test>]
    let ``registering the same family twice is a bind error`` () : unit =
        let suite =
            { TestSuiteDefinition.empty with
                Handlers = [ handlerFor "f" ; handlerFor "f" ]
            }

        match Engine.bind suite [] with
        | Error errors ->
            errors
            |> List.exists (fun e ->
                match e with
                | BindError.DuplicateFamilyRegistration f -> FamilyId.toString f = "f"
                | _ -> false
            )
            |> shouldEqual true
        | Ok _ -> failwith "expected an error"

    [<Test>]
    let ``groups with conflicting guards are a bind error`` () : unit =
        let tree =
            [
                Test.guarded (Condition.OnPlatform Platform.Linux) (Test.group "g" [])
                Test.group "g" []
            ]

        match Engine.bind (suiteOf tree) [] with
        | Error [ BindError.ConflictingGroupDefinitions (id, reason) ] ->
            TestId.toString id |> shouldEqual "g"
            reason.Contains "guards" |> shouldEqual true
        | other -> failwith (sprintf "expected a conflicting-definitions error, got %A" other)

    [<Test>]
    let ``a multi-segment manifest case expands into implicit groups`` () : unit =
        let suite =
            { TestSuiteDefinition.empty with
                Handlers = [ handlerFor "f" ]
            }

        match Engine.bind suite [ loaded [ manifestCase "a/b/c" "f" ] ] with
        | Error errors -> failwith (errors |> List.map BindError.describe |> String.concat "; ")
        | Ok plan ->
            discoveredIds plan |> shouldEqual [ "a/b/c" ]

            let roots = Discovery.discover DiscoveryOptions.default' plan

            match roots with
            | [ root ] ->
                root.Kind |> shouldEqual DiscoveredKind.Group
                TestId.toString root.Id |> shouldEqual "a"
            | other -> failwith (sprintf "expected one root, got %A" other)

    [<Test>]
    let ``a declared family without a handler is a bind error`` () : unit =
        let suite =
            { TestSuiteDefinition.empty with
                FileFamilies =
                    [
                        FileFamilyDeclaration.create
                            (family "orphan")
                            (path "G")
                            (match GlobPattern.parse "Cases/**" with
                             | Ok g -> g
                             | Error e -> failwith e)
                    ]
            }

        match Engine.bind suite [] with
        | Error [ BindError.UnhandledFamilyDeclaration f ] -> FamilyId.toString f |> shouldEqual "orphan"
        | other -> failwith (sprintf "expected an unhandled-declaration error, got %A" other)

    [<Test>]
    let ``manifest input paths cannot escape the root`` () : unit =
        let suite =
            { TestSuiteDefinition.empty with
                Handlers = [ handlerFor "f" ]
            }

        let escaping (input : string) : unit =
            let node =
                ManifestNode.Case
                    {
                        Path = path "x"
                        DisplayName = name "x"
                        Family = family "f"
                        Input = CaseInputReference.File input
                        Tags = []
                        Provenance = None
                    }

            match Engine.bind suite [ loaded [ node ] ] with
            | Error [ BindError.InvalidInputPath (id, p, _) ] ->
                TestId.toString id |> shouldEqual "x"
                p |> shouldEqual input
            | other -> failwith (sprintf "input %A: expected an invalid-input-path error, got %A" input other)

        escaping "../outside.txt"
        escaping "a/../../outside.txt"
        escaping "/etc/passwd"
        escaping "a//b.txt"
        escaping "a\\b.txt"
        escaping "C:/temp/x.txt"
        escaping "./x.txt"

    [<Test>]
    let ``a bound file case hands the handler an absolute path beneath the root`` () : unit =
        let root =
            System.IO.Path.Combine (System.IO.Path.GetTempPath (), System.Guid.NewGuid().ToString "N")

        System.IO.Directory.CreateDirectory root |> ignore

        try
            System.IO.File.WriteAllText (System.IO.Path.Combine (root, "input.json"), "{}")
            let received : FileCase option ref = ref None

            let suite =
                { TestSuiteDefinition.empty with
                    Handlers =
                        [
                            { FamilyHandlerRegistration.create
                                  (family "f")
                                  (fun case ->
                                      received.Value <- Some case
                                      TestOutcome.Passed
                                  ) with
                                HandlerLocation = None
                            }
                        ]
                }

            // Deliberately a process-relative root: the handler must still receive an
            // absolute FullPath.
            let relativeRoot =
                System.IO.Path.GetRelativePath (System.Environment.CurrentDirectory, root)

            let manifest =
                {
                    Manifest =
                        {
                            Nodes = [ manifestCase "x" "f" ]
                        }
                    Root = relativeRoot
                }

            match Engine.bind suite [ manifest ] with
            | Error errors -> failwith (errors |> List.map BindError.describe |> String.concat "; ")
            | Ok plan ->
                // Execute the bound body directly (via InternalsVisibleTo): the property
                // under test is what *binding* wired up, independent of the runner.
                let body =
                    match plan.Roots with
                    | [ node ] ->
                        match node.Payload with
                        | BoundPayload.BCase body -> body
                        | other -> failwith (sprintf "expected a case, got %A" other)
                    | other -> failwith (sprintf "expected one root, got %A" other)

                (body System.Threading.CancellationToken.None).GetAwaiter().GetResult ()
                |> shouldEqual TestOutcome.Passed

                match received.Value with
                | None -> failwith "handler was not called"
                | Some case ->
                    System.IO.Path.IsPathRooted case.FullPath |> shouldEqual true
                    case.ProjectRelativePath |> shouldEqual "input.json"
                    System.IO.File.Exists case.FullPath |> shouldEqual true
        finally
            System.IO.Directory.Delete (root, true)

    [<Test>]
    let ``a guard on a multi-segment manifest case lands on the case, not the shared prefix`` () : unit =
        let suite =
            { TestSuiteDefinition.empty with
                Handlers = [ handlerFor "f" ]
            }

        let condition = Condition.OnPlatform Platform.Linux

        let nodes =
            [
                ManifestNode.Guarded (condition, manifestCase "a/x" "f")
                manifestCase "a/y" "f"
            ]

        match Engine.bind suite [ loaded nodes ] with
        | Error errors -> failwith (errors |> List.map BindError.describe |> String.concat "; ")
        | Ok plan ->
            let cases = Discovery.discover DiscoveryOptions.default' plan |> Discovery.cases

            cases
            |> List.map (fun c -> TestId.toString c.Id, c.Guards)
            |> List.sortBy fst
            |> shouldEqual [ "a/x", [ condition ] ; "a/y", [] ]

    [<Test>]
    let ``errors nested beneath a collision are still reported`` () : unit =
        let tree =
            [
                Test.case "x" passingBody
                Test.group "x" [ Test.case "y" passingBody ; Test.case "y" passingBody ]
            ]

        match Engine.bind (suiteOf tree) [] with
        | Error errors ->
            errors
            |> List.map (fun e ->
                match e with
                | BindError.DuplicateId id -> TestId.toString id
                | other -> failwith (sprintf "unexpected error %A" other)
            )
            |> List.sort
            |> shouldEqual [ "x" ; "x/y" ]
        | Ok _ -> failwith "expected errors"

    [<Test>]
    let ``a registered handler location becomes a test-implementation origin`` () : unit =
        let location =
            {
                File = "Handlers.fs"
                Range = None
            }

        let suite =
            { TestSuiteDefinition.empty with
                Handlers =
                    [
                        { handlerFor "f" with
                            HandlerLocation = Some location
                        }
                    ]
            }

        let node =
            ManifestNode.Case
                {
                    Path = path "x"
                    DisplayName = name "x"
                    Family = family "f"
                    Input = CaseInputReference.File "input.json"
                    Tags = []
                    Provenance =
                        Some (
                            Provenance.ofPrimary
                                {
                                    Role = OriginRole.CaseInput
                                    Location =
                                        {
                                            File = "input.json"
                                            Range = None
                                        }
                                    Description = None
                                }
                        )
                }

        match Engine.bind suite [ loaded [ node ] ] with
        | Error errors -> failwith (errors |> List.map BindError.describe |> String.concat "; ")
        | Ok plan ->
            match Discovery.discover DiscoveryOptions.default' plan |> Discovery.cases with
            | [ case ] ->
                match case.Provenance with
                | None -> failwith "expected provenance"
                | Some provenance ->
                    provenance.Primary.Role |> shouldEqual OriginRole.CaseInput

                    provenance.Related
                    |> List.map (fun o -> o.Role, o.Location)
                    |> shouldEqual [ OriginRole.TestImplementation, location ]
            | other -> failwith (sprintf "expected one case, got %A" other)

    [<Test>]
    let ``binding executes no test bodies`` () : unit =
        let property (s : GeneratedSuite) : unit =
            match Engine.bind (suiteOf s.Tree) [] with
            | Error errors -> failwith (errors |> List.map BindError.describe |> String.concat "; ")
            | Ok _ ->
                for (_, counter) in s.Cases do
                    counter.Value |> shouldEqual 0

        Check.One (propertyConfig, Prop.forAll (Arb.fromGen SuiteGenerators.suite) property)
