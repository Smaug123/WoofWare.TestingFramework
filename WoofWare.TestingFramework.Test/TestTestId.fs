namespace WoofWare.TestingFramework.Tests

open FsCheck
open FsCheck.FSharp
open FsUnitTyped
open NUnit.Framework
open WoofWare.TestingFramework

[<TestFixture>]
[<Parallelizable(ParallelScope.All)>]
module TestTestId =

    let private propertyConfig : Config = Config.QuickThrowOnFailure.WithMaxTest 1000

    [<Test>]
    let ``TestPath.parse is the exact inverse of TestPath.toString`` () : unit =
        let property (path : TestPath) : unit =
            TestPath.parse (TestPath.toString path) |> shouldEqual (Some path)

        Check.One (propertyConfig, Prop.forAll (Arb.fromGen Generators.testPath) property)

    [<Test>]
    let ``TestId.parse is the exact inverse of TestId.toString`` () : unit =
        let property (id : TestId) : unit =
            TestId.parse (TestId.toString id) |> shouldEqual (Some id)

        Check.One (propertyConfig, Prop.forAll (Arb.fromGen Generators.testId) property)

    [<Test>]
    let ``rendered paths contain no raw slash within a segment`` () : unit =
        // Segments containing '/' must be escaped, so a rendered path always splits into
        // exactly as many components as the path has segments.
        let property (path : TestPath) : unit =
            (TestPath.toString path).Split '/'
            |> Array.length
            |> shouldEqual (List.length (TestPath.segments path))

        Check.One (propertyConfig, Prop.forAll (Arb.fromGen Generators.testPath) property)

    [<Test>]
    let ``parse rejects non-canonical escapes`` () : unit =
        TestPath.parse "a%2fb" |> shouldEqual None
        TestPath.parse "a%zz" |> shouldEqual None
        TestPath.parse "a%" |> shouldEqual None
        TestPath.parse "" |> shouldEqual None
        TestPath.parse "a//b" |> shouldEqual None
        TestPath.parse null |> shouldEqual None

    [<Test>]
    let ``parse round-trips canonical escapes`` () : unit =
        match TestPath.parse "a%2Fb/c%25d" with
        | None -> failwith "expected a parse"
        | Some p ->
            TestPath.segments p
            |> List.map Segment.toString
            |> shouldEqual [ "a/b" ; "c%d" ]

            TestPath.toString p |> shouldEqual "a%2Fb/c%25d"

    [<Test>]
    let ``child extends the ancestor relation`` () : unit =
        let property (id : TestId, extension : TestPath) : unit =
            let child = TestId.child id extension
            TestId.isAncestorOrSelf id child |> shouldEqual true
            TestId.relativeTo id child |> shouldEqual (Some extension)

        let arb =
            Arb.fromGen (
                gen {
                    let! id = Generators.testId
                    let! p = Generators.testPath
                    return id, p
                }
            )

        Check.One (propertyConfig, Prop.forAll arb property)

    [<Test>]
    let ``isAncestorOrSelf is reflexive, and relativeTo self is None`` () : unit =
        let property (id : TestId) : unit =
            TestId.isAncestorOrSelf id id |> shouldEqual true
            TestId.relativeTo id id |> shouldEqual None

        Check.One (propertyConfig, Prop.forAll (Arb.fromGen Generators.testId) property)

    [<Test>]
    let ``isAncestorOrSelf agrees with a segment-prefix reference implementation`` () : unit =
        let property (a : TestId, b : TestId) : unit =
            let reference =
                let sa = TestId.segments a
                let sb = TestId.segments b
                List.length sa <= List.length sb && List.truncate (List.length sa) sb = sa

            TestId.isAncestorOrSelf a b |> shouldEqual reference

        let arb =
            Arb.fromGen (
                gen {
                    let! a = Generators.testId
                    // Bias towards genuinely related ids: unconstrained pairs almost never
                    // exhibit the ancestor relation.
                    let! related = Gen.frequency [ 2, Gen.constant true ; 1, Gen.constant false ]

                    if related then
                        let! p = Generators.testPath
                        return a, TestId.child a p
                    else
                        let! b = Generators.testId
                        return a, b
                }
            )

        Check.One (propertyConfig, Prop.forAll arb property)

    [<Test>]
    let ``Segment.make rejects only null and empty`` () : unit =
        Segment.make null |> shouldEqual None
        Segment.make "" |> shouldEqual None

        let property (s : NonEmptyString) : unit =
            (Segment.make s.Get) |> Option.map Segment.toString |> shouldEqual (Some s.Get)

        Check.One (propertyConfig, property)
