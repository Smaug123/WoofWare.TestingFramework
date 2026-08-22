namespace WoofWare.TestingFramework.Tests

open FsCheck
open FsCheck.FSharp
open FsUnitTyped
open NUnit.Framework
open WoofWare.TestingFramework

[<TestFixture>]
[<Parallelizable(ParallelScope.All)>]
module TestManifestDiff =

    let private propertyConfig : Config = Config.QuickThrowOnFailure.WithMaxTest 500

    let private name (s : string) : TestName =
        match TestName.make s with
        | Some n -> n
        | None -> failwith "bad name"

    let private path (s : string) : TestPath =
        match TestPath.parse s with
        | Some p -> p
        | None -> failwith "bad path"

    let private family (s : string) : FamilyId =
        match FamilyId.make s with
        | Some f -> f
        | None -> failwith "bad family"

    let private case (casePath : string) (input : string) : ManifestNode =
        ManifestNode.Case
            {
                Path = path casePath
                DisplayName = name (casePath.Split '/' |> Array.last)
                Family = family "f"
                Input = CaseInputReference.File input
                Tags = []
                Provenance = None
            }

    let private group (groupPath : string) (children : ManifestNode list) : ManifestNode =
        ManifestNode.Group
            {
                Path = path groupPath
                DisplayName = name (groupPath.Split '/' |> Array.last)
                Tags = []
                Provenance = None
                Children = children
            }

    let private manifest (nodes : ManifestNode list) : Manifest =
        {
            Nodes = nodes
        }

    [<Test>]
    let ``the diff is empty exactly when the manifests are equal`` () : unit =
        // This is the freshness guarantee: an empty diff is proof the committed manifest is
        // byte-for-byte what generation produces.
        let property (a : Manifest, b : Manifest) : unit =
            List.isEmpty (ManifestDiff.diff a b) |> shouldEqual (a = b)

        let arb =
            Arb.fromGen (
                gen {
                    let! a = Generators.manifest
                    // Mix identical, independently drawn, and lightly perturbed pairs.
                    let! b = Gen.frequency [ 1, Gen.constant a ; 2, Generators.manifest ]
                    return a, b
                }
            )

        Check.One (propertyConfig, Prop.forAll arb property)

    [<Test>]
    let ``diff is deterministic`` () : unit =
        let property (a : Manifest, b : Manifest) : unit =
            ManifestDiff.diff a b |> shouldEqual (ManifestDiff.diff a b)

        let arb =
            Arb.fromGen (
                gen {
                    let! a = Generators.manifest
                    let! b = Generators.manifest
                    return a, b
                }
            )

        Check.One (Config.QuickThrowOnFailure.WithMaxTest 100, Prop.forAll arb property)

    [<Test>]
    let ``a newly generated case is reported as missing from the committed manifest`` () : unit =
        let committed = manifest [ group "G" [ case "a" "a.txt" ] ]
        let generated = manifest [ group "G" [ case "a" "a.txt" ; case "b" "b.txt" ] ]

        ManifestDiff.diff generated committed
        |> shouldEqual [ ManifestDrift.CaseMissingFromCommitted (TestId.parse "G/b" |> Option.get) ]

    [<Test>]
    let ``a case that generation no longer produces is reported`` () : unit =
        let committed = manifest [ group "G" [ case "a" "a.txt" ; case "b" "b.txt" ] ]
        let generated = manifest [ group "G" [ case "a" "a.txt" ] ]

        ManifestDiff.diff generated committed
        |> shouldEqual [ ManifestDrift.CaseNoLongerGenerated (TestId.parse "G/b" |> Option.get) ]

    [<Test>]
    let ``a changed input is reported against the stable id`` () : unit =
        let committed = manifest [ group "G" [ case "a" "old.txt" ] ]
        let generated = manifest [ group "G" [ case "a" "new.txt" ] ]

        match ManifestDiff.diff generated committed with
        | [ ManifestDrift.CaseChanged (id, reasons) ] ->
            TestId.toString id |> shouldEqual "G/a"
            reasons |> shouldEqual [ "input differs" ]
        | other -> failwith $"expected one changed case, got %A{other}"

    [<Test>]
    let ``a guard change on an ancestor is a change to the cases beneath it`` () : unit =
        let inner = group "G" [ case "a" "a.txt" ]
        let committed = manifest [ inner ]

        let generated =
            manifest [ ManifestNode.Guarded (Condition.OnPlatform Platform.Linux, inner) ]

        let drifts = ManifestDiff.diff generated committed

        drifts
        |> List.exists (fun d ->
            match d with
            | ManifestDrift.CaseChanged (id, reasons) ->
                TestId.toString id = "G/a" && List.contains "guards differ" reasons
            | _ -> false
        )
        |> shouldEqual true

        drifts
        |> List.exists (fun d ->
            match d with
            | ManifestDrift.GroupChanged (id, reasons) ->
                TestId.toString id = "G" && List.contains "guards differ" reasons
            | _ -> false
        )
        |> shouldEqual true

    [<Test>]
    let ``an order-only difference is structural drift`` () : unit =
        let a = case "a" "a.txt"
        let b = case "b" "b.txt"

        ManifestDiff.diff (manifest [ group "G" [ a ; b ] ]) (manifest [ group "G" [ b ; a ] ])
        |> shouldEqual [ ManifestDrift.StructuralDrift ]

    [<Test>]
    let ``drift against a regenerated manifest pinpoints the new file`` () : unit =
        // End-to-end through generation: the committed manifest was generated from one file
        // listing; the filesystem has since gained a file.
        let decl =
            FileFamilyDeclaration.create
                (family "golden")
                (path "Golden")
                (match GlobPattern.parse "Cases/**/*.txt" with
                 | Ok g -> g
                 | Error e -> failwith (GlobParseError.describe e))

        let before = [ "Cases/a.txt" ]
        let after = [ "Cases/a.txt" ; "Cases/sub/b.txt" ]

        match ManifestGeneration.generate [ decl, before ], ManifestGeneration.generate [ decl, after ] with
        | Ok committed, Ok generated ->
            let drifts = ManifestDiff.diff generated committed

            drifts
            |> List.exists (fun d ->
                d = ManifestDrift.CaseMissingFromCommitted (TestId.parse "Golden/sub/b.txt" |> Option.get)
            )
            |> shouldEqual true
        | other -> failwith $"generation failed: %A{other}"
