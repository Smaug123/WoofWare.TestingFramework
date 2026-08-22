namespace WoofWare.TestingFramework.Test

open FsCheck
open FsCheck.FSharp
open FsUnitTyped
open NUnit.Framework
open WoofWare.TestingFramework

[<TestFixture>]
[<Parallelizable(ParallelScope.All)>]
module TestTestName =

    let private propertyConfig : Config = Config.QuickThrowOnFailure.WithMaxTest 500

    [<Test>]
    let ``make rejects whitespace-only names`` () : unit =
        TestName.make "   \t\n" |> shouldEqual None

    [<Test>]
    let ``make strips surrounding whitespace`` () : unit =
        TestName.make "  hello world  "
        |> Option.map TestName.toString
        |> shouldEqual (Some "hello world")

    [<Test>]
    let ``make succeeds exactly when the trimmed string is non-empty`` () : unit =
        let property (s : NonNull<string>) : unit =
            (TestName.make s.Get).IsSome |> shouldEqual (s.Get.Trim () <> "")

        Check.One (propertyConfig, property)

    [<Test>]
    let ``toString round-trips through make`` () : unit =
        let property (s : NonNull<string>) : unit =
            match TestName.make s.Get with
            | None -> ()
            | Some name -> TestName.make (TestName.toString name) |> shouldEqual (Some name)

        Check.One (propertyConfig, property)

    [<Test>]
    let ``make is null-safe`` () : unit = TestName.make null |> shouldEqual None
