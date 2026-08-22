namespace WoofWare.TestingFramework.Test

open FsCheck
open FsCheck.FSharp
open FsUnitTyped
open NUnit.Framework
open WoofWare.TestingFramework

[<TestFixture>]
[<Parallelizable(ParallelScope.All)>]
module TestManifestGeneration =

    let private propertyConfig : Config = Config.QuickThrowOnFailure.WithMaxTest 500

    /// Simulated project file listings: '/'-separated relative paths with no file/directory
    /// conflicts (no path is a directory prefix of another), as a real filesystem
    /// enumeration guarantees.
    let private fileListing : Gen<string list> =
        gen {
            let! n = Gen.choose (0, 8)

            let! paths =
                Gen.listOfLength
                    n
                    (gen {
                        let! depth = Gen.choose (1, 3)

                        let! components =
                            Gen.listOfLength depth (Gen.elements [ "a" ; "b" ; "c" ; "a.json" ; "b.json" ; "c.txt" ])

                        return String.concat "/" components
                    })

            let paths = List.distinct paths

            // Drop any path that is also used as a directory by another path.
            return
                paths
                |> List.filter (fun p -> paths |> List.forall (fun q -> not (q.StartsWith (p + "/"))))
        }

    let private glob (s : string) : GlobPattern =
        match GlobPattern.parse s with
        | Ok p -> p
        | Error e -> failwith e

    let private family (s : string) : FamilyId =
        match FamilyId.make s with
        | Some f -> f
        | None -> failwith "bad family"

    let private path (s : string) : TestPath =
        match TestPath.parse s with
        | Some p -> p
        | None -> failwith "bad path"

    let private declaration (globPattern : string) : FileFamilyDeclaration =
        FileFamilyDeclaration.create (family "golden") (path "Golden") (glob globPattern)

    /// All cases in a manifest node, with their addresses relative to the node's parent.
    let rec private casesOf (node : ManifestNode) : (Segment list * ManifestCase) list =
        match node with
        | ManifestNode.Case case -> [ TestPath.segments case.Path, case ]
        | ManifestNode.Guarded (_, inner) -> casesOf inner
        | ManifestNode.Group group ->
            group.Children
            |> List.collect casesOf
            |> List.map (fun (segments, case) -> TestPath.segments group.Path @ segments, case)

    let private patternGen : Gen<string> =
        Gen.elements [ "**/*.json" ; "a/**/*.json" ; "a/*" ; "**" ; "*.json" ; "a/b/*.json" ]

    [<Test>]
    let ``generated cases correspond exactly to the matching files`` () : unit =
        let property (globPattern : string, files : string list) : unit =
            let decl = declaration globPattern

            match ManifestGeneration.generateForDeclaration decl files with
            | Error e -> failwith (GenerationError.describe e)
            | Ok node ->
                let inputs =
                    casesOf node
                    |> List.map (fun (_, case) ->
                        match case.Input with
                        | CaseInputReference.File p -> p
                    )
                    |> List.sort

                let expected = files |> List.filter (GlobPattern.isMatch decl.Include) |> List.sort

                inputs |> shouldEqual expected

        let arb =
            Arb.fromGen (
                gen {
                    let! pattern = patternGen
                    let! files = fileListing
                    return pattern, files
                }
            )

        Check.One (propertyConfig, Prop.forAll arb property)

    [<Test>]
    let ``each case's address is the group path plus the prefix-stripped file path`` () : unit =
        let property (globPattern : string, files : string list) : unit =
            let decl = declaration globPattern

            match ManifestGeneration.generateForDeclaration decl files with
            | Error e -> failwith (GenerationError.describe e)
            | Ok node ->
                let prefix = GlobPattern.staticDirectoryPrefix decl.Include

                for (address, case) in casesOf node do
                    let (CaseInputReference.File input) = case.Input

                    let stripped = (input.Split '/' |> List.ofArray) |> List.skip (List.length prefix)

                    address |> List.map Segment.toString |> shouldEqual (("Golden" :: stripped))

        let arb =
            Arb.fromGen (
                gen {
                    let! pattern = patternGen
                    let! files = fileListing
                    return pattern, files
                }
            )

        Check.One (propertyConfig, Prop.forAll arb property)

    [<Test>]
    let ``generation is independent of file enumeration order`` () : unit =
        let property (globPattern : string, files : string list) : unit =
            let decl = declaration globPattern
            let forwards = ManifestGeneration.generateForDeclaration decl files
            let backwards = ManifestGeneration.generateForDeclaration decl (List.rev files)
            let doubled = ManifestGeneration.generateForDeclaration decl (files @ files)
            backwards |> shouldEqual forwards
            doubled |> shouldEqual forwards

        let arb =
            Arb.fromGen (
                gen {
                    let! pattern = patternGen
                    let! files = fileListing
                    return pattern, files
                }
            )

        Check.One (propertyConfig, Prop.forAll arb property)

    [<Test>]
    let ``each case records its input file as primary provenance`` () : unit =
        let property (globPattern : string, files : string list) : unit =
            let decl = declaration globPattern

            match ManifestGeneration.generateForDeclaration decl files with
            | Error e -> failwith (GenerationError.describe e)
            | Ok node ->
                for (_, case) in casesOf node do
                    let (CaseInputReference.File input) = case.Input

                    match case.Provenance with
                    | None -> failwith "expected provenance"
                    | Some provenance ->
                        provenance.Primary.Role |> shouldEqual OriginRole.CaseInput
                        provenance.Primary.Location.File |> shouldEqual input

        let arb =
            Arb.fromGen (
                gen {
                    let! pattern = patternGen
                    let! files = fileListing
                    return pattern, files
                }
            )

        Check.One (propertyConfig, Prop.forAll arb property)

    [<Test>]
    let ``declarations sharing a group path merge into one group`` () : unit =
        let jsonDecl =
            FileFamilyDeclaration.create (family "json-golden") (path "Golden") (glob "**/*.json")

        let txtDecl =
            FileFamilyDeclaration.create (family "txt-golden") (path "Golden") (glob "**/*.txt")

        match ManifestGeneration.generate [ jsonDecl, [ "a.json" ] ; txtDecl, [ "b.txt" ] ] with
        | Error errors -> failwith (errors |> List.map GenerationError.describe |> String.concat "; ")
        | Ok manifest ->
            match manifest.Nodes with
            | [ ManifestNode.Group group ] ->
                group.Path |> shouldEqual (path "Golden")

                group.Children
                |> List.map (fun c ->
                    match c with
                    | ManifestNode.Case case -> TestPath.toString case.Path, FamilyId.toString case.Family
                    | other -> failwith (sprintf "expected a case, got %A" other)
                )
                |> shouldEqual [ "a.json", "json-golden" ; "b.txt", "txt-golden" ]
            | other -> failwith (sprintf "expected one merged group, got %A" other)

    [<Test>]
    let ``merged groups with disagreeing display names are rejected`` () : unit =
        let d1 = declaration "**/*.json"

        let d2 =
            { declaration "**/*.txt" with
                GroupDisplayName =
                    match TestName.make "Different" with
                    | Some n -> n
                    | None -> failwith "bad name"
            }

        match ManifestGeneration.generate [ d1, [] ; d2, [] ] with
        | Error [ GenerationError.ConflictingDeclarations (p, reason) ] ->
            p |> shouldEqual (path "Golden")
            reason.Contains "display" |> shouldEqual true
        | other -> failwith (sprintf "expected a conflicting-declarations error, got %A" other)

    [<Test>]
    let ``two declarations producing the same case address are rejected`` () : unit =
        // The same file matched by two same-group declarations would give one address two
        // bodies.
        let d1 = declaration "**/*.json"

        let d2 =
            { declaration "*.json" with
                Family = family "other"
            }

        match ManifestGeneration.generate [ d1, [ "a.json" ] ; d2, [ "a.json" ] ] with
        | Error errors ->
            errors
            |> List.exists (fun e ->
                match e with
                | GenerationError.ConflictingDeclarations (_, reason) -> reason.Contains "case"
                | _ -> false
            )
            |> shouldEqual true
        | Ok m -> failwith (sprintf "expected an error, got %A" m)

    [<Test>]
    let ``generateFromDirectory of a missing root is an error, not an empty manifest`` () : unit =
        // A mistyped --root must not silently replace a correct manifest with an empty one.
        let root =
            System.IO.Path.Combine (System.IO.Path.GetTempPath (), System.Guid.NewGuid().ToString "N")

        match ManifestGeneration.generateFromDirectory root [ declaration "Cases/**/*.json" ] with
        | Error [ GenerationError.RootNotFound r ] -> r |> shouldEqual root
        | other -> failwith (sprintf "expected a root-not-found error, got %A" other)

    [<Test>]
    let ``generateFromDirectory discovers real files without loading test code`` () : unit =
        let root =
            System.IO.Path.Combine (System.IO.Path.GetTempPath (), System.Guid.NewGuid().ToString "N")

        try
            System.IO.Directory.CreateDirectory (System.IO.Path.Combine (root, "Cases", "arithmetic"))
            |> ignore

            System.IO.File.WriteAllText (System.IO.Path.Combine (root, "Cases", "arithmetic", "addition.json"), "{}")
            System.IO.File.WriteAllText (System.IO.Path.Combine (root, "Cases", "top.json"), "{}")
            System.IO.File.WriteAllText (System.IO.Path.Combine (root, "Cases", "ignored.txt"), "")
            System.IO.File.WriteAllText (System.IO.Path.Combine (root, "unrelated.json"), "{}")

            let decl = declaration "Cases/**/*.json"

            match ManifestGeneration.generateFromDirectory root [ decl ] with
            | Error errors -> failwith (errors |> List.map GenerationError.describe |> String.concat "; ")
            | Ok manifest ->
                let cases = manifest.Nodes |> List.collect casesOf

                cases
                |> List.map (fun (address, _) -> address |> List.map Segment.toString |> String.concat "/")
                |> List.sort
                |> shouldEqual [ "Golden/arithmetic/addition.json" ; "Golden/top.json" ]
        finally
            System.IO.Directory.Delete (root, true)

    [<Test>]
    let ``generateFromDirectory of a missing prefix directory yields an empty family`` () : unit =
        let root =
            System.IO.Path.Combine (System.IO.Path.GetTempPath (), System.Guid.NewGuid().ToString "N")

        System.IO.Directory.CreateDirectory root |> ignore

        try
            match ManifestGeneration.generateFromDirectory root [ declaration "Cases/**/*.json" ] with
            | Error errors -> failwith (errors |> List.map GenerationError.describe |> String.concat "; ")
            | Ok manifest -> manifest.Nodes |> List.collect casesOf |> shouldEqual []
        finally
            System.IO.Directory.Delete (root, true)
