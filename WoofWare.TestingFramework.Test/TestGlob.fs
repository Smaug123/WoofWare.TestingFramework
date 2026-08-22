namespace WoofWare.TestingFramework.Tests

open FsCheck
open FsCheck.FSharp
open FsUnitTyped
open NUnit.Framework
open WoofWare.TestingFramework

[<TestFixture>]
[<Parallelizable(ParallelScope.All)>]
module TestGlob =

    let private propertyConfig : Config = Config.QuickThrowOnFailure.WithMaxTest 2000

    let private literalString : Gen<string> =
        gen {
            let! n = Gen.choose (1, 3)
            let! chars = Gen.listOfLength n (Gen.elements [ 'a' ; 'b' ; '.' ])
            return System.String (Array.ofList chars)
        }

    /// Canonical part lists: non-empty, no adjacent literals (they would merge on reparse),
    /// no adjacent AnyRun (the rendering would contain "**", which parse rejects).
    let private partsGen : Gen<GlobPart list> =
        let part : Gen<GlobPart> =
            Gen.oneof
                [
                    literalString |> Gen.map GlobPart.Literal
                    Gen.constant GlobPart.AnyChar
                    Gen.constant GlobPart.AnyRun
                ]

        gen {
            let! n = Gen.choose (1, 4)
            let! parts = Gen.listOfLength n part

            let canonical =
                (parts, [])
                ||> List.foldBack (fun p acc ->
                    match p, acc with
                    | GlobPart.Literal a, GlobPart.Literal b :: rest -> GlobPart.Literal (a + b) :: rest
                    | GlobPart.AnyRun, GlobPart.AnyRun :: _ -> acc
                    | p, acc -> p :: acc
                )

            return canonical
        }

    let private componentGen : Gen<GlobComponent> =
        Gen.frequency
            [
                4, partsGen |> Gen.map GlobComponent.Parts
                1, Gen.constant GlobComponent.AnyDirectories
            ]

    let private patternGen : Gen<GlobPattern> =
        gen {
            let! n = Gen.choose (1, 4)
            let! components = Gen.listOfLength n componentGen

            match GlobPattern.ofComponents components with
            | Some p -> return p
            | None -> return failwith "generator invariant: non-empty component list"
        }

    /// Paths of 1..4 non-empty components over a tiny alphabet, sharing characters with the
    /// literal alphabet so matches actually happen.
    let private pathGen : Gen<string> =
        gen {
            let! n = Gen.choose (1, 4)

            let! components = Gen.listOfLength n (Gen.elements [ "a" ; "b" ; "ab" ; "ba" ; "a.b" ; "aa" ])

            return String.concat "/" components
        }

    /// Reference implementation: translate the pattern to a regex over "/" + path, so that
    /// "**" (zero or more whole components) is expressible as "(?:/[^/]+)*".
    let private referenceIsMatch (pattern : GlobPattern) (path : string) : bool =
        let partRegex (p : GlobPart) : string =
            match p with
            | GlobPart.Literal s -> System.Text.RegularExpressions.Regex.Escape s
            | GlobPart.AnyChar -> "[^/]"
            | GlobPart.AnyRun -> "[^/]*"

        let componentRegex (c : GlobComponent) : string =
            match c with
            | GlobComponent.AnyDirectories -> "(?:/[^/]+)*"
            | GlobComponent.Parts parts -> "/" + (parts |> List.map partRegex |> String.concat "")

        let regex =
            "^"
            + (GlobPattern.components pattern |> List.map componentRegex |> String.concat "")
            + "$"

        System.Text.RegularExpressions.Regex.IsMatch ("/" + path, regex)

    [<Test>]
    let ``isMatch agrees with a regex reference implementation`` () : unit =
        let property (pattern : GlobPattern, path : string) : unit =
            GlobPattern.isMatch pattern path |> shouldEqual (referenceIsMatch pattern path)

        let arb =
            Arb.fromGen (
                gen {
                    let! pattern = patternGen
                    let! path = pathGen
                    return pattern, path
                }
            )

        Check.One (propertyConfig, Prop.forAll arb property)

    [<Test>]
    let ``parse is the exact inverse of toString on canonical patterns`` () : unit =
        let property (pattern : GlobPattern) : unit =
            GlobPattern.parse (GlobPattern.toString pattern) |> shouldEqual (Ok pattern)

        Check.One (propertyConfig, Prop.forAll (Arb.fromGen patternGen) property)

    [<Test>]
    let ``every matching path starts with the static directory prefix`` () : unit =
        let property (pattern : GlobPattern, path : string) : unit =
            if GlobPattern.isMatch pattern path then
                let prefix = GlobPattern.staticDirectoryPrefix pattern
                let components = path.Split '/' |> List.ofArray

                (List.length prefix <= List.length components
                 && List.truncate (List.length prefix) components = prefix)
                |> shouldEqual true

        let arb =
            Arb.fromGen (
                gen {
                    let! pattern = patternGen
                    let! path = pathGen
                    return pattern, path
                }
            )

        Check.One (propertyConfig, Prop.forAll arb property)

    [<Test>]
    let ``parse rejects malformed patterns`` () : unit =
        match GlobPattern.parse "" with
        | Error _ -> ()
        | Ok _ -> failwith "expected an error"

        match GlobPattern.parse "a//b" with
        | Error _ -> ()
        | Ok _ -> failwith "expected an error"

        match GlobPattern.parse "/a" with
        | Error _ -> ()
        | Ok _ -> failwith "expected an error"

        match GlobPattern.parse "a/" with
        | Error _ -> ()
        | Ok _ -> failwith "expected an error"

        match GlobPattern.parse "a**/b" with
        | Error _ -> ()
        | Ok _ -> failwith "expected an error"

    [<Test>]
    let ``the percent character is reserved for future escaping`` () : unit =
        // No escaping syntax exists yet; rejecting '%' now means introducing %XX escaping
        // later cannot change the meaning of any pattern that parses today.
        for pattern in [ "100%" ; "Cases/100%25/*.json" ; "%" ; "a%b/c" ] do
            match GlobPattern.parse pattern with
            | Error (GlobParseError.ContainsPercent _) -> ()
            | _ -> failwith $"expected '%s{pattern}' to be rejected"

    [<Test>]
    let ``matching is polynomial in the number of ** components`` () : unit =
        // The pre-memoization backtracking matcher was exponential here: 12 components took
        // ~150ms and each additional pair multiplied the cost by ~12.
        let pattern =
            match GlobPattern.parse (String.concat "/" (List.replicate 24 "**") + "/z") with
            | Ok p -> p
            | Error e -> failwith (GlobParseError.describe e)

        let path = String.concat "/" (List.replicate 20 "a")
        let watch = System.Diagnostics.Stopwatch.StartNew ()
        GlobPattern.isMatch pattern path |> shouldEqual false
        watch.Stop ()
        (watch.Elapsed < System.TimeSpan.FromSeconds 5.0) |> shouldEqual true

    [<Test>]
    let ``documented examples match as expected`` () : unit =
        let pattern (s : string) : GlobPattern =
            match GlobPattern.parse s with
            | Ok p -> p
            | Error e -> failwith (GlobParseError.describe e)

        GlobPattern.isMatch (pattern "Cases/**/*.json") "Cases/a.json"
        |> shouldEqual true

        GlobPattern.isMatch (pattern "Cases/**/*.json") "Cases/x/y/a.json"
        |> shouldEqual true

        GlobPattern.isMatch (pattern "Cases/**/*.json") "Cases/a.txt"
        |> shouldEqual false

        GlobPattern.isMatch (pattern "Cases/**/*.json") "Other/a.json"
        |> shouldEqual false

        // "**" matches zero or more components, consistently with "a/**/b" matching "a/b".
        GlobPattern.isMatch (pattern "a/**") "a" |> shouldEqual true
        GlobPattern.isMatch (pattern "a/**") "a/b/c" |> shouldEqual true
        GlobPattern.isMatch (pattern "a/?.txt") "a/b.txt" |> shouldEqual true
        GlobPattern.isMatch (pattern "a/?.txt") "a/bb.txt" |> shouldEqual false

        GlobPattern.staticDirectoryPrefix (pattern "Cases/sub/**/*.json")
        |> shouldEqual [ "Cases" ; "sub" ]

        GlobPattern.staticDirectoryPrefix (pattern "Cases/*.json")
        |> shouldEqual [ "Cases" ]

        GlobPattern.staticDirectoryPrefix (pattern "*.json") |> shouldEqual []
