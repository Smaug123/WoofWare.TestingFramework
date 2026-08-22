namespace WoofWare.TestingFramework.Mtp

open System
open WoofWare.TestingFramework

/// The state Microsoft.Testing.Platform should record for a node, as data.
[<RequireQualifiedAccess>]
type MtpNodeState =
    /// Present in the plan; nothing has been executed.
    | Discovered
    /// The body is about to execute.
    | InProgress
    | Passed
    | Failed of message : string
    | Skipped of reason : string
    /// The node could not be discovered properly (e.g. a family whose key listing threw).
    | Error of message : string

/// A file location for IDE navigation, 1-based lines.
type MtpLocation =
    {
        FilePath : string
        StartLine : int
        EndLine : int
    }

/// One test-node update, as data: the pure description that the imperative shell turns
/// into a published TestNodeUpdateMessage.
type MtpNodeUpdate =
    {
        /// The node's stable id, canonically encoded.
        Uid : string
        /// The parent node's uid; None for a root.
        ParentUid : string option
        DisplayName : string
        State : MtpNodeState
        /// IDE navigation target: the primary origin of the node's provenance.
        Location : MtpLocation option
        /// Effective tag names, surfaced as trait-style metadata.
        Traits : string list
        /// Wall-clock duration; only a finished test has one.
        Duration : TimeSpan option
    }

/// Pure translation from the engine's discovery and run types to MTP node updates.
[<RequireQualifiedAccess>]
module MtpMapping =

    /// The MTP uid of a test node: its stable id's canonical string encoding, so uids
    /// round-trip exactly through `TestId.parse` and agree with every other frontend.
    let uid (id : TestId) : string = TestId.toString id

    /// The uid of the node's parent, if it has one.
    let parentUid (id : TestId) : string option =
        match List.rev (TestId.segments id) with
        | []
        | [ _ ] -> None
        | _ :: front ->
            TestPath.ofSegments (List.rev front)
            |> Option.map (TestId.ofPath >> TestId.toString)

    let internal location (provenance : Provenance option) : MtpLocation option =
        provenance
        |> Option.map (fun p ->
            let loc = p.Primary.Location

            match loc.Range with
            | None ->
                {
                    FilePath = loc.File
                    StartLine = 1
                    EndLine = 1
                }
            | Some range ->
                {
                    FilePath = loc.File
                    StartLine = range.StartLine
                    EndLine = range.EndLine
                }
        )

    /// Flattens a discovered forest into one update per node, parents strictly before
    /// their children so a consumer can register each node's parent first.
    let discoveryUpdates (nodes : DiscoveredNode list) : MtpNodeUpdate list =
        let rec walk (parent : string option) (node : DiscoveredNode) : MtpNodeUpdate list =
            let u = uid node.Id

            {
                Uid = u
                ParentUid = parent
                DisplayName = TestName.toString node.DisplayName
                State =
                    match node.Diagnostics with
                    | [] -> MtpNodeState.Discovered
                    | diagnostics -> MtpNodeState.Error (String.concat "; " diagnostics)
                Location = location node.Provenance
                Traits = node.Tags |> List.map Tag.toString
                Duration = None
            }
            :: (node.Children |> List.collect (walk (Some u)))

        nodes |> List.collect (walk None)

    /// The update to publish for one run event.
    let ofRunEvent (event : RunEvent) : MtpNodeUpdate =
        match event with
        | RunEvent.TestStarted (id, displayName) ->
            {
                Uid = uid id
                ParentUid = parentUid id
                DisplayName = TestName.toString displayName
                State = MtpNodeState.InProgress
                Location = None
                Traits = []
                Duration = None
            }
        | RunEvent.TestFinished result ->
            {
                Uid = uid result.Id
                ParentUid = parentUid result.Id
                DisplayName = TestName.toString result.DisplayName
                State =
                    match result.Outcome with
                    | TestOutcome.Passed -> MtpNodeState.Passed
                    | TestOutcome.Failed message -> MtpNodeState.Failed message
                    | TestOutcome.Skipped reason -> MtpNodeState.Skipped reason
                Location = None
                Traits = []
                Duration = Some result.Duration
            }
