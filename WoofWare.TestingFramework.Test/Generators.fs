namespace WoofWare.TestingFramework.Test

open FsCheck.FSharp
open FsCheck
open WoofWare.TestingFramework

/// FsCheck generators for the framework's core types. Alphabets are deliberately tiny and
/// include the escaping-relevant characters ('/', '%', '2', '5', 'F') so that collisions and
/// tricky encodings are actually exercised.
[<RequireQualifiedAccess>]
module Generators =

    let private stringOf (alphabet : char list) (minLength : int) (maxLength : int) : Gen<string> =
        gen {
            let! n = Gen.choose (minLength, maxLength)
            let! chars = Gen.listOfLength n (Gen.elements alphabet)
            return System.String (Array.ofList chars)
        }

    /// Non-empty strings over an alphabet stressing segment escaping.
    let segmentString : Gen<string> =
        stringOf [ 'a' ; 'b' ; '/' ; '%' ; '2' ; '5' ; 'F' ; '.' ; ' ' ] 1 6

    let segment : Gen<Segment> =
        segmentString
        |> Gen.map (fun s ->
            match Segment.make s with
            | Some s -> s
            | None -> failwith "generator invariant: segment strings are non-empty"
        )

    /// A segment which is also a valid (trimmed, non-whitespace) test name, as produced by
    /// the code-declaration combinators.
    let nameSegmentString : Gen<string> =
        stringOf [ 'a' ; 'b' ; 'c' ; 'd' ; 'e' ; 'f' ; 'g' ; 'h' ] 1 4

    let testPath : Gen<TestPath> =
        gen {
            let! n = Gen.choose (1, 3)
            let! segments = Gen.listOfLength n segment

            match TestPath.ofSegments segments with
            | Some p -> return p
            | None -> return failwith "generator invariant: non-empty segment list"
        }

    let testId : Gen<TestId> = testPath |> Gen.map TestId.ofPath

    let testName : Gen<TestName> =
        nameSegmentString
        |> Gen.map (fun s ->
            match TestName.make s with
            | Some n -> n
            | None -> failwith "generator invariant: letters are not whitespace"
        )

    let tag : Gen<Tag> =
        nameSegmentString
        |> Gen.map (fun s ->
            match Tag.make s with
            | Some t -> t
            | None -> failwith "generator invariant: letters are not whitespace"
        )
