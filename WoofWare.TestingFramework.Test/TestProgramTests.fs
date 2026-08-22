namespace WoofWare.TestingFramework.Tests

open FsUnitTyped
open NUnit.Framework
open WoofWare.TestingFramework

[<TestFixture>]
[<Parallelizable(ParallelScope.All)>]
module TestProgramTests =

    let private env : ConditionEnvironment =
        {
            Platform = Platform.Linux
            EnvironmentVariables = Map.empty
        }

    let private glob (s : string) : GlobPattern =
        match GlobPattern.parse s with
        | Ok p -> p
        | Error e -> failwith (GlobParseError.describe e)

    let private family (s : string) : FamilyId =
        match FamilyId.make s with
        | Some f -> f
        | None -> failwith "bad family"

    let private path (s : string) : TestPath =
        match TestPath.parse s with
        | Some p -> p
        | None -> failwith "bad path"

    /// A suite with one code case that passes, one that fails, and a file family whose
    /// handler passes iff the file contains "ok".
    let private demoSuite : TestSuiteDefinition =
        {
            Tree =
                [
                    Test.case "passes" (fun () -> TestOutcome.Passed)
                    Test.group "grp" [ Test.case "fails" (fun () -> TestOutcome.Failed "nope") ]
                ]
            Handlers =
                [
                    // Asynchronous deliberately: the CLI tests then cover the async
                    // handler path end to end.
                    FamilyHandlerRegistration.createAsync
                        (family "golden")
                        (fun case ->
                            async {
                                let! text = System.IO.File.ReadAllTextAsync case.FullPath |> Async.AwaitTask

                                return
                                    if text.Contains "ok" then
                                        TestOutcome.Passed
                                    else
                                        TestOutcome.Failed "file did not contain ok"
                            }
                        )
                ]
            FileFamilies =
                [
                    FileFamilyDeclaration.create (family "golden") (path "Golden") (glob "Cases/**/*.txt")
                ]
        }

    let private passingSuite : TestSuiteDefinition =
        { TestSuiteDefinition.empty with
            Tree = [ Test.case "passes" (fun () -> TestOutcome.Passed) ]
        }

    let private withTempDir (f : string -> unit) : unit =
        let root =
            System.IO.Path.Combine (System.IO.Path.GetTempPath (), System.Guid.NewGuid().ToString "N")

        System.IO.Directory.CreateDirectory (System.IO.Path.Combine (root, "Cases"))
        |> ignore

        try
            System.IO.File.WriteAllText (System.IO.Path.Combine (root, "Cases", "good.txt"), "ok")
            System.IO.File.WriteAllText (System.IO.Path.Combine (root, "Cases", "bad.txt"), "not")
            f root
        finally
            System.IO.Directory.Delete (root, true)

    [<Test>]
    let ``unknown arguments are usage errors`` () : unit =
        let exitCode, lines = TestProgram.runCore env passingSuite [ "--frobnicate" ]
        exitCode |> shouldEqual 2
        lines |> List.exists (fun l -> l.Contains "--frobnicate") |> shouldEqual true

    [<Test>]
    let ``help prints usage and succeeds`` () : unit =
        let exitCode, lines = TestProgram.runCore env passingSuite [ "--help" ]
        exitCode |> shouldEqual 0
        lines |> List.exists (fun l -> l.Contains "usage") |> shouldEqual true

    [<Test>]
    let ``id and tag cannot be combined`` () : unit =
        let exitCode, _ =
            TestProgram.runCore env passingSuite [ "--id" ; "a" ; "--tag" ; "t" ]

        exitCode |> shouldEqual 2

    [<Test>]
    let ``list shows the whole plan without executing anything, before any build of the inputs`` () : unit =
        withTempDir (fun root ->
            let exitCode, lines =
                TestProgram.runCore env demoSuite [ "--list" ; "--root" ; root ]

            exitCode |> shouldEqual 0
            let output = String.concat "\n" lines
            output.Contains "passes" |> shouldEqual true
            output.Contains "fails" |> shouldEqual true
            output.Contains "good.txt" |> shouldEqual true
            output.Contains "bad.txt" |> shouldEqual true
            output.Contains "4 test(s) discovered" |> shouldEqual true
        )

    [<Test>]
    let ``running everything reports failures and exits 1`` () : unit =
        withTempDir (fun root ->
            let exitCode, lines = TestProgram.runCore env demoSuite [ "--root" ; root ]
            exitCode |> shouldEqual 1
            let output = String.concat "\n" lines
            output.Contains "PASS passes" |> shouldEqual true
            output.Contains "FAIL grp/fails" |> shouldEqual true
            output.Contains "PASS Golden/good.txt" |> shouldEqual true
            output.Contains "FAIL Golden/bad.txt" |> shouldEqual true
            output.Contains "passed 2, failed 2, skipped 0" |> shouldEqual true
        )

    [<Test>]
    let ``selecting a single file test runs only it`` () : unit =
        withTempDir (fun root ->
            let exitCode, lines =
                TestProgram.runCore env demoSuite [ "--root" ; root ; "--id" ; "Golden/good.txt" ]

            exitCode |> shouldEqual 0
            let output = String.concat "\n" lines
            output.Contains "PASS Golden/good.txt" |> shouldEqual true
            output.Contains "passed 1, failed 0, skipped 0" |> shouldEqual true
        )

    [<Test>]
    let ``write-manifest then run from the manifest agree with live generation`` () : unit =
        withTempDir (fun root ->
            let manifestPath = System.IO.Path.Combine (root, "manifest.json")

            let exitCode, _ =
                TestProgram.runCore env demoSuite [ "--write-manifest" ; manifestPath ; "--root" ; root ]

            exitCode |> shouldEqual 0

            // The manifest alone describes the file-backed topology: a consumer needs no
            // build and no test code to read it.
            match Manifest.load manifestPath with
            | Error e -> failwith e
            | Ok manifest ->
                match
                    Engine.bind
                        demoSuite
                        [
                            {
                                Manifest = manifest
                                Root = root
                            }
                        ]
                with
                | Error errors -> failwith (errors |> List.map BindError.describe |> String.concat "; ")
                | Ok plan ->
                    Discovery.discover DiscoveryOptions.default' plan
                    |> Discovery.cases
                    |> List.map (fun c -> TestId.toString c.Id)
                    |> List.sort
                    |> shouldEqual [ "Golden/bad.txt" ; "Golden/good.txt" ; "grp/fails" ; "passes" ]

            let exitCode, lines =
                TestProgram.runCore
                    env
                    demoSuite
                    [ "--manifest" ; manifestPath ; "--root" ; root ; "--id" ; "Golden/good.txt" ]

            exitCode |> shouldEqual 0

            (String.concat "\n" lines).Contains "passed 1, failed 0, skipped 0"
            |> shouldEqual true
        )

    [<Test>]
    let ``a mistyped id fails the run instead of passing with zero tests`` () : unit =
        withTempDir (fun root ->
            let exitCode, lines =
                TestProgram.runCore env demoSuite [ "--root" ; root ; "--id" ; "Golden/does-not-exist.txt" ]

            exitCode |> shouldEqual 1
            let output = String.concat "\n" lines
            output.Contains "matched no test" |> shouldEqual true
            output.Contains "does-not-exist" |> shouldEqual true
        )

    [<Test>]
    let ``a nonexistent root is an error, not an empty run`` () : unit =
        let missing =
            System.IO.Path.Combine (System.IO.Path.GetTempPath (), System.Guid.NewGuid().ToString "N")

        let exitCode, lines = TestProgram.runCore env demoSuite [ "--root" ; missing ]
        exitCode |> shouldEqual 2
        (String.concat "\n" lines).Contains "does not exist" |> shouldEqual true

        let exitCode, _ =
            TestProgram.runCore env demoSuite [ "--write-manifest" ; "out.json" ; "--root" ; missing ]

        exitCode |> shouldEqual 2

    [<Test>]
    let ``an unwritable manifest output path is a tooling error, not a crash`` () : unit =
        withTempDir (fun root ->
            let badOutput =
                System.IO.Path.Combine (root, "no-such-directory", "deeper", "plan.json")

            let exitCode, lines =
                TestProgram.runCore env demoSuite [ "--write-manifest" ; badOutput ; "--root" ; root ]

            exitCode |> shouldEqual 2
            lines |> List.exists (fun l -> l.StartsWith "error:") |> shouldEqual true
        )

    [<Test>]
    let ``verify-manifest accepts a freshly written manifest`` () : unit =
        withTempDir (fun root ->
            let manifestPath = System.IO.Path.Combine (root, "manifest.json")

            let exitCode, _ =
                TestProgram.runCore env demoSuite [ "--write-manifest" ; manifestPath ; "--root" ; root ]

            exitCode |> shouldEqual 0

            let exitCode, lines =
                TestProgram.runCore env demoSuite [ "--verify-manifest" ; manifestPath ; "--root" ; root ]

            exitCode |> shouldEqual 0
            (String.concat "\n" lines).Contains "up to date" |> shouldEqual true
        )

    [<Test>]
    let ``verify-manifest reports drift when the filesystem has moved on`` () : unit =
        withTempDir (fun root ->
            let manifestPath = System.IO.Path.Combine (root, "manifest.json")

            let exitCode, _ =
                TestProgram.runCore env demoSuite [ "--write-manifest" ; manifestPath ; "--root" ; root ]

            exitCode |> shouldEqual 0

            // A file appears and a file disappears after the manifest was written.
            System.IO.File.WriteAllText (System.IO.Path.Combine (root, "Cases", "new.txt"), "ok")
            System.IO.File.Delete (System.IO.Path.Combine (root, "Cases", "bad.txt"))

            let exitCode, lines =
                TestProgram.runCore env demoSuite [ "--verify-manifest" ; manifestPath ; "--root" ; root ]

            exitCode |> shouldEqual 1
            let output = String.concat "\n" lines
            output.Contains "stale" |> shouldEqual true
            output.Contains "Golden/new.txt" |> shouldEqual true
            output.Contains "Golden/bad.txt" |> shouldEqual true
        )

    [<Test>]
    let ``verify-manifest against a missing file is a usage-level error`` () : unit =
        withTempDir (fun root ->
            let exitCode, lines =
                TestProgram.runCore
                    env
                    demoSuite
                    [
                        "--verify-manifest"
                        System.IO.Path.Combine (root, "absent.json")
                        "--root"
                        root
                    ]

            exitCode |> shouldEqual 2
            (String.concat "\n" lines).Contains "not found" |> shouldEqual true
        )

    [<Test>]
    let ``verify-manifest requires a path`` () : unit =
        let exitCode, _ = TestProgram.runCore env passingSuite [ "--verify-manifest" ]
        exitCode |> shouldEqual 2

    [<Test>]
    let ``a stale manifest entry fails loudly rather than vanishing`` () : unit =
        withTempDir (fun root ->
            let manifestPath = System.IO.Path.Combine (root, "manifest.json")

            let exitCode, _ =
                TestProgram.runCore env demoSuite [ "--write-manifest" ; manifestPath ; "--root" ; root ]

            exitCode |> shouldEqual 0

            // The input file disappears between manifest generation and the run.
            System.IO.File.Delete (System.IO.Path.Combine (root, "Cases", "good.txt"))

            let exitCode, lines =
                TestProgram.runCore
                    env
                    demoSuite
                    [ "--manifest" ; manifestPath ; "--root" ; root ; "--id" ; "Golden/good.txt" ]

            exitCode |> shouldEqual 1

            (String.concat "\n" lines).Contains "not found" |> shouldEqual true
        )
