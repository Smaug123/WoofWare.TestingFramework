namespace WoofWare.TestingFramework.Mtp

// TreeNodeFilter is marked experimental in Microsoft.Testing.Platform 2.x; we accept the
// churn risk because tree-node filtering is the platform's only path-based selection.
#nowarn "57"

open System
open System.Threading.Tasks
open Microsoft.Testing.Platform.CommandLine
open Microsoft.Testing.Platform.Extensions
open Microsoft.Testing.Platform.Extensions.CommandLine
open Microsoft.Testing.Platform.Extensions.Messages
open Microsoft.Testing.Platform.Extensions.TestFramework
open Microsoft.Testing.Platform.Requests
open WoofWare.TestingFramework

/// Conversions between the pure mapping layer and the platform's own types.
[<RequireQualifiedAccess>]
module internal MtpConvert =

    /// Converts a pure update into the platform's node and optional parent uid. `now` is
    /// the wall-clock instant of publication, used to reconstruct a timing span from the
    /// update's duration.
    let toTestNode (now : DateTimeOffset) (update : MtpNodeUpdate) : TestNode * TestNodeUid option =
        let node = TestNode (Uid = TestNodeUid update.Uid, DisplayName = update.DisplayName)

        let state : IProperty option =
            match update.State with
            | MtpNodeState.Discovered -> Some DiscoveredTestNodeStateProperty.CachedInstance
            // Structure-only nodes carry no state property, so the platform does not
            // count them as tests.
            | MtpNodeState.Container -> None
            | MtpNodeState.InProgress -> Some InProgressTestNodeStateProperty.CachedInstance
            | MtpNodeState.Passed -> Some PassedTestNodeStateProperty.CachedInstance
            | MtpNodeState.Failed message -> Some (FailedTestNodeStateProperty message)
            | MtpNodeState.Skipped reason -> Some (SkippedTestNodeStateProperty reason)
            | MtpNodeState.Error message -> Some (ErrorTestNodeStateProperty message)

        match state with
        | Some state -> node.Properties.Add state
        | None -> ()

        match update.Location with
        | None -> ()
        | Some location ->
            node.Properties.Add (
                TestFileLocationProperty (
                    location.FilePath,
                    LinePositionSpan (LinePosition (location.StartLine, 0), LinePosition (location.EndLine, 0))
                )
            )

        for name in update.Traits do
            node.Properties.Add (TestMetadataProperty name)

        match update.Duration with
        | None -> ()
        | Some duration -> node.Properties.Add (TimingProperty (TimingInfo (now - duration, now, duration)))

        node, (update.ParentUid |> Option.map TestNodeUid)

    /// Every statically discoverable node of the plan (indexed families expanded), with
    /// its effective tags, for tree-node filter matching.
    let private filterableNodes (plan : BoundPlan) : (TestId * Tag list) list =
        let rec collect (node : DiscoveredNode) : (TestId * Tag list) list =
            (node.Id, node.Tags) :: (node.Children |> List.collect collect)

        Discovery.discover
            {
                ExpandIndexedFamilies = true
            }
            plan
        |> List.collect collect

    /// Translates the platform's execution filter into the engine's selection. A uid that
    /// is not a valid test id is an error, not an empty selection: a malformed filter must
    /// never produce a green zero-test run.
    let selectionOfFilter (plan : BoundPlan) (filter : ITestExecutionFilter) : Result<Selection, string> =
        match filter with
        | null -> Ok Selection.All
        | :? NopFilter -> Ok Selection.All
        | :? TestNodeUidListFilter as filter ->
            let parsed =
                filter.TestNodeUids
                |> Array.toList
                |> List.map (fun uid ->
                    match MtpMapping.parseUid uid.Value with
                    | Some id -> Ok id
                    | None -> Error (sprintf "test node uid '%s' is not a valid test id" uid.Value)
                )

            let errors =
                parsed
                |> List.choose (fun r ->
                    match r with
                    | Error e -> Some e
                    | Ok _ -> None
                )

            match errors with
            | [] ->
                parsed
                |> List.map (fun r ->
                    match r with
                    | Ok id -> id
                    | Error _ -> failwith "unreachable: errors is empty"
                )
                |> Selection.Subtrees
                |> Ok
            | errors -> Error (String.concat "; " errors)
        | :? TreeNodeFilter as filter ->
            // A node's full path is "/" plus its canonically encoded id, and its tags are
            // offered as filterable metadata. Matching any node selects its whole subtree;
            // a dynamic subtree's descendants can match only via their root.
            filterableNodes plan
            |> List.filter (fun (id, tags) ->
                let path = MtpMapping.uid id

                let properties =
                    tags
                    |> List.map (fun t -> TestMetadataProperty (Tag.toString t) :> IProperty)
                    |> PropertyBag

                filter.MatchesFilter (path, properties)
            )
            |> List.map fst
            |> Selection.Subtrees
            |> Ok
        | filter -> Error (sprintf "unsupported test execution filter %s" (filter.GetType().FullName))

[<AutoOpen>]
module internal ExtensionIdentity =
    let extensionVersion : string =
        let version = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version

        match version with
        | null -> "0.0.0"
        | version -> string version

/// Registers the `--root` and `--manifest` options with the platform's command line.
type internal ManifestCommandLineProvider () =
    interface ICommandLineOptionsProvider with
        member _.GetCommandLineOptions () : System.Collections.Generic.IReadOnlyCollection<CommandLineOption> =
            upcast
                [|
                    CommandLineOption (
                        "root",
                        "Root directory for file inputs and glob expansion (default: each manifest's directory, or the test binary's directory when generating).",
                        ArgumentArity (1, 1),
                        false
                    )
                    CommandLineOption (
                        "manifest",
                        "Pre-generated manifest file(s) to consume. When absent, file-family declarations are expanded against the filesystem.",
                        ArgumentArity (1, Int32.MaxValue),
                        false
                    )
                |]

        member _.ValidateOptionArgumentsAsync (_, _) : Task<ValidationResult> = ValidationResult.ValidTask
        member _.ValidateCommandLineOptionsAsync _ : Task<ValidationResult> = ValidationResult.ValidTask

    interface IExtension with
        member _.Uid : string = "WoofWare.TestingFramework.CommandLine"
        member _.Version : string = extensionVersion
        member _.DisplayName : string = "WoofWare.TestingFramework manifest options"

        member _.Description : string =
            "Manifest and root options for the WoofWare test framework."

        member _.IsEnabledAsync () : Task<bool> = Task.FromResult true

/// The Microsoft.Testing.Platform test framework over a WoofWare suite definition.
type internal WoofWareTestFramework (definition : TestSuiteDefinition, commandLineOptions : ICommandLineOptions) =

    /// Binds the suite against its manifests (or generated topology). An error is fatal
    /// to the whole session.
    member private _.Bind () : Result<BoundPlan, string> =
        let explicitRoot =
            let mutable args = Unchecked.defaultof<string[]>

            if commandLineOptions.TryGetOptionArgumentList ("root", &args) && args.Length > 0 then
                Some args.[0]
            else
                None

        let manifestPaths =
            let mutable args = Unchecked.defaultof<string[]>

            if commandLineOptions.TryGetOptionArgumentList ("manifest", &args) then
                List.ofArray args
            else
                []

        // With no manifest and no explicit root, generation resolves against the test
        // binary's directory: an IDE- or platform-launched process has no useful cwd.
        let root =
            match explicitRoot, manifestPaths with
            | Some root, _ -> Some root
            | None, [] -> Some AppContext.BaseDirectory
            | None, _ :: _ -> None

        match LoadedManifest.load root manifestPaths definition with
        | Error errors -> Error ("manifest loading failed: " + String.concat "; " errors)
        | Ok manifests ->

        match Engine.bind definition manifests with
        | Error errors ->
            Error (
                "binding failed: "
                + (errors |> List.map BindError.describe |> String.concat "; ")
            )
        | Ok plan -> Ok plan

    interface ITestFramework with
        member _.CreateTestSessionAsync (_ : CreateTestSessionContext) : Task<CreateTestSessionResult> =
            Task.FromResult (CreateTestSessionResult (IsSuccess = true))

        member _.CloseTestSessionAsync (_ : CloseTestSessionContext) : Task<CloseTestSessionResult> =
            Task.FromResult (CloseTestSessionResult (IsSuccess = true))

        member this.ExecuteRequestAsync (context : ExecuteRequestContext) : Task =
            task {
                try
                    let sessionUid = context.Request.Session.SessionUid

                    let publish (update : MtpNodeUpdate) : unit =
                        let node, parentUid = MtpConvert.toTestNode DateTimeOffset.UtcNow update

                        let message =
                            TestNodeUpdateMessage (
                                sessionUid,
                                node,
                                (match parentUid with
                                 | Some uid -> uid
                                 | None -> Unchecked.defaultof<TestNodeUid>)
                            )

                        context.MessageBus.PublishAsync(this, message).GetAwaiter().GetResult ()

                    // An exception thrown from ExecuteRequestAsync is not caught by the
                    // platform: it aborts the whole process with a bare stack trace. A
                    // session-fatal problem is instead reported as an error node — whose
                    // uid starts "//", which no real test id encodes to (a test id never
                    // has an empty segment) — failing the run visibly and gracefully.
                    let fatal (kind : string) (message : string) : unit =
                        publish
                            {
                                Uid = "//" + kind
                                ParentUid = None
                                DisplayName = kind
                                State = MtpNodeState.Error message
                                Location = None
                                Traits = []
                                Duration = None
                            }

                    match this.Bind () with
                    | Error message -> fatal "plan-error" message
                    | Ok plan ->

                    match context.Request with
                    | :? DiscoverTestExecutionRequest ->
                        Discovery.discover
                            {
                                ExpandIndexedFamilies = true
                            }
                            plan
                        |> MtpMapping.discoveryUpdates
                        |> List.iter publish
                    | :? RunTestExecutionRequest as request ->
                        match MtpConvert.selectionOfFilter plan request.Filter with
                        | Error message -> fatal "invalid-selection" message
                        | Ok selection ->
                            let report =
                                Runner.runObserved
                                    (MtpMapping.ofRunEvent >> publish)
                                    context.CancellationToken
                                    (ConditionEnvironment.capture ())
                                    selection
                                    plan

                            match report.UnmatchedSelectors with
                            | [] -> ()
                            | unmatched ->
                                fatal
                                    "unmatched-selection"
                                    ("selection matched nothing: " + String.concat "; " unmatched)
                    | request ->
                        raise (
                            NotSupportedException (sprintf "unsupported request type %s" (request.GetType().FullName))
                        )
                finally
                    context.Complete ()
            }
            :> Task

    interface IDataProducer with
        member _.DataTypesProduced : Type[] = [| typeof<TestNodeUpdateMessage> |]

    interface IExtension with
        member _.Uid : string = "WoofWare.TestingFramework"
        member _.Version : string = extensionVersion
        member _.DisplayName : string = "WoofWare.TestingFramework"
        member _.Description : string = "Phase-aware test-plan engine for .NET."
        member _.IsEnabledAsync () : Task<bool> = Task.FromResult true
