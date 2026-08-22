namespace WoofWare.TestingFramework.Tests

open FsCheck
open FsCheck.FSharp
open FsUnitTyped
open NUnit.Framework
open WoofWare.TestingFramework

[<TestFixture>]
[<Parallelizable(ParallelScope.All)>]
module TestManifestJson =

    let private propertyConfig : Config = Config.QuickThrowOnFailure.WithMaxTest 300

    [<Test>]
    let ``ofJson is the exact inverse of toJson`` () : unit =
        let property (manifest : Manifest) : unit =
            Manifest.ofJson (Manifest.toJson manifest) |> shouldEqual (Ok manifest)

        Check.One (propertyConfig, Prop.forAll (Arb.fromGen Generators.manifest) property)

    [<Test>]
    let ``save and load round-trip through a file`` () : unit =
        let property (manifest : Manifest) : unit =
            let path =
                System.IO.Path.Combine (System.IO.Path.GetTempPath (), System.Guid.NewGuid().ToString "N")

            try
                Manifest.save path manifest
                Manifest.load path |> shouldEqual (Ok manifest)
            finally
                System.IO.File.Delete path

        Check.One (Config.QuickThrowOnFailure.WithMaxTest 20, Prop.forAll (Arb.fromGen Generators.manifest) property)

    [<Test>]
    let ``unsupported versions are rejected`` () : unit =
        match Manifest.ofJson """{"version": 999, "nodes": []}""" with
        | Error e -> e.Contains "version" |> shouldEqual true
        | Ok _ -> failwith "expected an error"

    [<Test>]
    let ``malformed documents are rejected with context`` () : unit =
        match Manifest.ofJson "not json at all" with
        | Error _ -> ()
        | Ok _ -> failwith "expected an error"

        match Manifest.ofJson """{"version": 1}""" with
        | Error e -> e.Contains "nodes" |> shouldEqual true
        | Ok _ -> failwith "expected an error"

        match
            Manifest.ofJson
                """{"version": 1, "nodes": [{"kind": "case", "path": "a", "displayName": " ", "family": "f", "input": {"kind": "file", "path": "x"}, "tags": []}]}"""
        with
        | Error e -> e.Contains "displayName" |> shouldEqual true
        | Ok _ -> failwith "expected an error"

        match Manifest.ofJson """{"version": 1, "nodes": [{"kind": "mystery"}]}""" with
        | Error e -> e.Contains "mystery" |> shouldEqual true
        | Ok _ -> failwith "expected an error"

    [<Test>]
    let ``load reports a missing file`` () : unit =
        match Manifest.load "/nonexistent/surely/not/here.json" with
        | Error e -> e.Contains "not found" |> shouldEqual true
        | Ok _ -> failwith "expected an error"
