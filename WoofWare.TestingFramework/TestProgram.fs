namespace WoofWare.TestingFramework

[<RequireQualifiedAccess>]
type internal CliMode =
    /// Run the selected tests (the default).
    | Run
    /// List the plan without executing anything.
    | List
    /// Write the project-static manifest derived from the suite's file-family declarations.
    | WriteManifest of outputPath : string
    /// Check that a previously written manifest still matches what generation produces.
    | VerifyManifest of path : string

type internal CliConfig =
    {
        Mode : CliMode
        /// Pre-generated manifests to consume. When empty, the suite's file-family
        /// declarations are expanded against the filesystem instead.
        ManifestPaths : string list
        /// Overrides the root against which file inputs (and glob declarations) resolve.
        /// Default: each manifest's own directory, or the current directory when
        /// generating.
        Root : string option
        Ids : TestId list
        Tag : Tag option
        ExpandIndexedFamilies : bool
    }

[<RequireQualifiedAccess>]
module TestProgram =

    let internal usage : string list =
        [
            "usage: <test-executable> [options]"
            ""
            "modes (default: run the selected tests):"
            "  --list                 list the test plan without executing anything"
            "  --write-manifest PATH  write the project-static manifest to PATH and exit"
            "  --verify-manifest PATH check that PATH matches what --write-manifest would"
            "                         emit now; exit 1 and describe the drift if it is stale"
            ""
            "options:"
            "  --manifest PATH        consume a pre-generated manifest (repeatable)."
            "                         When absent, file-family declarations are expanded"
            "                         against the filesystem."
            "  --root DIR             root directory for file inputs and glob expansion"
            "                         (default: each manifest's directory, or '.')"
            "  --id TESTID            select the subtree rooted at TESTID (repeatable)"
            "  --tag TAG              select every test tagged TAG (on itself or an ancestor)"
            "                         (an --id or --tag that matches nothing fails the run)"
            "  --expand               when listing, expand indexed families"
            "  --help                 show this help"
            ""
            "exit codes: 0 success; 1 test failures or a stale manifest; 2 usage,"
            "generation, or binding errors."
        ]

    let internal parseArgs (argv : string list) : Result<CliConfig option, string> =
        let rec go (config : CliConfig) (argv : string list) : Result<CliConfig option, string> =
            match argv with
            | [] -> Ok (Some config)
            | "--help" :: _ -> Ok None
            | "--list" :: rest ->
                go
                    { config with
                        Mode = CliMode.List
                    }
                    rest
            | "--write-manifest" :: path :: rest ->
                go
                    { config with
                        Mode = CliMode.WriteManifest path
                    }
                    rest
            | [ "--write-manifest" ] -> Error "--write-manifest requires a path argument"
            | "--verify-manifest" :: path :: rest ->
                go
                    { config with
                        Mode = CliMode.VerifyManifest path
                    }
                    rest
            | [ "--verify-manifest" ] -> Error "--verify-manifest requires a path argument"
            | "--manifest" :: path :: rest ->
                go
                    { config with
                        ManifestPaths = config.ManifestPaths @ [ path ]
                    }
                    rest
            | [ "--manifest" ] -> Error "--manifest requires a path argument"
            | "--root" :: dir :: rest ->
                go
                    { config with
                        Root = Some dir
                    }
                    rest
            | [ "--root" ] -> Error "--root requires a directory argument"
            | "--id" :: id :: rest ->
                match TestId.parse id with
                | None -> Error (sprintf "--id: '%s' is not a valid test id" id)
                | Some id ->
                    go
                        { config with
                            Ids = config.Ids @ [ id ]
                        }
                        rest
            | [ "--id" ] -> Error "--id requires a test id argument"
            | "--tag" :: tag :: rest ->
                match config.Tag with
                | Some _ -> Error "--tag may be given at most once"
                | None ->
                    match Tag.make tag with
                    | None -> Error (sprintf "--tag: '%s' is not a valid tag" tag)
                    | Some tag ->
                        go
                            { config with
                                Tag = Some tag
                            }
                            rest
            | [ "--tag" ] -> Error "--tag requires a tag argument"
            | "--expand" :: rest ->
                go
                    { config with
                        ExpandIndexedFamilies = true
                    }
                    rest
            | arg :: _ -> Error (sprintf "unknown argument '%s'" arg)

        let initial =
            {
                Mode = CliMode.Run
                ManifestPaths = []
                Root = None
                Ids = []
                Tag = None
                ExpandIndexedFamilies = false
            }

        match go initial argv with
        | Error e -> Error e
        | Ok None -> Ok None
        | Ok (Some config) ->
            match config.Ids, config.Tag with
            | _ :: _, Some _ -> Error "--id and --tag cannot be combined"
            | _, _ -> Ok (Some config)

    let internal selectionOfConfig (config : CliConfig) : Selection =
        match config.Ids, config.Tag with
        | [], None -> Selection.All
        | ids, None -> Selection.Subtrees ids
        | [], Some tag -> Selection.Tagged tag
        | _ :: _, Some _ -> failwith "unreachable: rejected by parseArgs"

    /// Loads the manifests named on the command line, or expands the suite's declarations
    /// against the filesystem when none were named.
    let internal loadManifests
        (definition : TestSuiteDefinition)
        (config : CliConfig)
        : Result<LoadedManifest list, string list>
        =
        match config.ManifestPaths with
        | [] ->
            let root = config.Root |> Option.defaultValue "."

            match ManifestGeneration.generateFromDirectory root definition.FileFamilies with
            | Error errors -> Error (errors |> List.map GenerationError.describe)
            | Ok manifest ->
                Ok
                    [
                        {
                            Manifest = manifest
                            Root = root
                        }
                    ]
        | paths ->
            let loaded, errors =
                paths
                |> List.map (fun path ->
                    let root =
                        match config.Root with
                        | Some root -> root
                        | None ->
                            let dir = System.IO.Path.GetDirectoryName path
                            if System.String.IsNullOrEmpty dir then "." else dir

                    Manifest.load path
                    |> Result.map (fun manifest ->
                        {
                            Manifest = manifest
                            Root = root
                        }
                    )
                )
                |> List.fold
                    (fun (loaded, errors) r ->
                        match r with
                        | Ok m -> (m :: loaded, errors)
                        | Error e -> (loaded, e :: errors)
                    )
                    ([], [])

            match errors with
            | [] -> Ok (List.rev loaded)
            | errors -> Error (List.rev errors)

    let rec private renderDiscovered (indent : int) (node : DiscoveredNode) : string list =
        let prefix = String.replicate indent "  "

        let annotations =
            [
                match node.Kind with
                | DiscoveredKind.Case
                | DiscoveredKind.Group -> ()
                | DiscoveredKind.IndexedFamily -> yield "[indexed family]"
                | DiscoveredKind.IndexedCase -> yield "[indexed]"
                | DiscoveredKind.DynamicRoot -> yield "[dynamic: contents known only at run time]"
                match node.Guards with
                | [] -> ()
                | guards -> yield sprintf "[if: %s]" (guards |> List.map Condition.describe |> String.concat " and ")
                match node.Tags with
                | [] -> ()
                | tags -> yield sprintf "[tags: %s]" (tags |> List.map Tag.toString |> String.concat ", ")
                for diagnostic in node.Diagnostics do
                    yield sprintf "[diagnostic: %s]" diagnostic
            ]

        let annotation =
            match annotations with
            | [] -> ""
            | annotations -> " " + String.concat " " annotations

        (sprintf "%s%s%s" prefix (TestName.toString node.DisplayName) annotation)
        :: (node.Children |> List.collect (renderDiscovered (indent + 1)))

    let internal renderListing (nodes : DiscoveredNode list) : string list =
        match nodes with
        | [] -> [ "no tests discovered" ]
        | nodes ->
            (nodes |> List.collect (renderDiscovered 0))
            @ [ "" ; sprintf "%d test(s) discovered" (List.length (Discovery.cases nodes)) ]

    let internal renderReport (report : RunReport) : string list =
        let lines =
            report.Results
            |> List.map (fun result ->
                let ms = int result.Duration.TotalMilliseconds

                match result.Outcome with
                | TestOutcome.Passed -> sprintf "PASS %s (%dms)" (TestId.toString result.Id) ms
                | TestOutcome.Skipped reason -> sprintf "SKIP %s: %s" (TestId.toString result.Id) reason
                | TestOutcome.Failed _ -> sprintf "FAIL %s (%dms)" (TestId.toString result.Id) ms
            )

        let failures =
            report.Results
            |> List.collect (fun result ->
                match result.Outcome with
                | TestOutcome.Failed message -> [ "" ; sprintf "FAILED: %s" (TestId.toString result.Id) ; message ]
                | TestOutcome.Passed
                | TestOutcome.Skipped _ -> []
            )

        let unmatched =
            report.UnmatchedSelectors
            |> List.map (sprintf "error: %s (use --list to see the plan)")

        let interrupted =
            if report.Interrupted then
                [ "error: the run was cancelled before completion" ]
            else
                []

        let summary =
            sprintf
                "passed %d, failed %d, skipped %d"
                (RunReport.passedCount report)
                (RunReport.failedCount report)
                (RunReport.skippedCount report)

        lines @ failures @ unmatched @ interrupted @ [ "" ; summary ]

    /// The pure-ish core of `run`: everything except choosing the output channel. Returns
    /// the exit code and the lines to print.
    let rec internal runCore
        (env : ConditionEnvironment)
        (definition : TestSuiteDefinition)
        (argv : string list)
        : int * string list
        =
        match parseArgs argv with
        | Error message -> 2, (sprintf "error: %s" message) :: "" :: usage
        | Ok None -> 0, usage
        | Ok (Some config) ->

        // Effects below (enumeration, manifest IO) can throw for environmental reasons
        // (permissions, unwritable output paths); those are tooling errors, not test
        // failures, so they become exit code 2 rather than an unexplained crash.
        try
            executeConfig env definition config
        with e ->
            2, [ sprintf "error: %O" e ]

    and internal executeConfig
        (env : ConditionEnvironment)
        (definition : TestSuiteDefinition)
        (config : CliConfig)
        : int * string list
        =
        match config.Mode with
        | CliMode.WriteManifest outputPath ->
            let root = config.Root |> Option.defaultValue "."

            match ManifestGeneration.generateFromDirectory root definition.FileFamilies with
            | Error errors -> 2, errors |> List.map (GenerationError.describe >> sprintf "error: %s")
            | Ok manifest ->
                Manifest.save outputPath manifest
                0, [ sprintf "wrote manifest to %s" outputPath ]
        | CliMode.VerifyManifest path ->
            let root = config.Root |> Option.defaultValue "."

            match ManifestGeneration.generateFromDirectory root definition.FileFamilies with
            | Error errors -> 2, errors |> List.map (GenerationError.describe >> sprintf "error: %s")
            | Ok generated ->

            match Manifest.load path with
            | Error e -> 2, [ sprintf "error: %s" e ]
            | Ok committed ->

            match ManifestDiff.diff generated committed with
            | [] -> 0, [ sprintf "manifest %s is up to date" path ]
            | drifts ->
                1,
                [
                    yield sprintf "manifest %s is stale:" path
                    yield! drifts |> List.map (ManifestDrift.describe >> sprintf "  %s")
                    yield ""
                    yield sprintf "regenerate it with --write-manifest %s" path
                ]
        | CliMode.List
        | CliMode.Run ->

        match loadManifests definition config with
        | Error errors -> 2, errors |> List.map (sprintf "error: %s")
        | Ok manifests ->

        match Engine.bind definition manifests with
        | Error errors -> 2, errors |> List.map (BindError.describe >> sprintf "error: %s")
        | Ok plan ->

        match config.Mode with
        | CliMode.WriteManifest _
        | CliMode.VerifyManifest _ -> failwith "unreachable: handled above"
        | CliMode.List ->
            let options =
                {
                    ExpandIndexedFamilies = config.ExpandIndexedFamilies
                }

            0, renderListing (Discovery.discover options plan)
        | CliMode.Run ->
            let report = Runner.run env (selectionOfConfig config) plan

            let exitCode =
                if RunReport.hasFailures report || report.Interrupted then
                    1
                else
                    0

            exitCode, renderReport report

    /// Entry point for a test executable: `[<EntryPoint>] let main argv = TestProgram.run
    /// suite argv`. Prints to stdout and returns the process exit code (0 success, 1 test
    /// failures, 2 usage/generation/binding errors).
    let run (definition : TestSuiteDefinition) (argv : string[]) : int =
        let exitCode, lines =
            runCore (ConditionEnvironment.capture ()) definition (List.ofArray argv)

        for line in lines do
            System.Console.Out.WriteLine line

        exitCode
