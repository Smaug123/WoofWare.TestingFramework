namespace WoofWare.TestingFramework

/// An error detected while binding a suite definition and manifests into one plan. Binding
/// validates the whole plan and reports every error, rather than failing on the first.
[<RequireQualifiedAccess>]
type BindError =
    /// Two distinct leaf nodes (or a leaf and a group) claim the same address.
    | DuplicateId of TestId
    /// Two group nodes at the same address disagree (different display names or guards).
    | ConflictingGroupDefinitions of id : TestId * reason : string
    /// A manifest case references a family with no registered handler.
    | MissingFamilyHandler of family : FamilyId * id : TestId
    /// Two handler registrations claim the same family id.
    | DuplicateFamilyRegistration of FamilyId
    /// A file-family declaration references a family with no registered handler.
    | UnhandledFamilyDeclaration of FamilyId
    /// A manifest case's input path is not a clean relative path (it is absolute, contains
    /// '..' or '.' components, or uses non-'/' separators), so it could escape the manifest
    /// root.
    | InvalidInputPath of id : TestId * path : string * reason : string

[<RequireQualifiedAccess>]
module BindError =
    let describe (e : BindError) : string =
        match e with
        | BindError.DuplicateId id -> sprintf "duplicate test id '%s'" (TestId.toString id)
        | BindError.ConflictingGroupDefinitions (id, reason) ->
            sprintf "conflicting definitions of group '%s': %s" (TestId.toString id) reason
        | BindError.MissingFamilyHandler (family, id) ->
            sprintf
                "case '%s' references family '%s', which has no registered handler"
                (TestId.toString id)
                (FamilyId.toString family)
        | BindError.DuplicateFamilyRegistration family ->
            sprintf "family '%s' is registered more than once" (FamilyId.toString family)
        | BindError.UnhandledFamilyDeclaration family ->
            sprintf "file-family declaration for '%s' has no registered handler" (FamilyId.toString family)
        | BindError.InvalidInputPath (id, path, reason) ->
            sprintf "case '%s' has invalid input path '%s': %s" (TestId.toString id) path reason

/// The payload of a bound node: what the node *is*, once names, tags, guards, and provenance
/// have been normalised onto the node itself.
type internal BoundPayload =
    | BCase of TestBody
    | BGroup of BoundNode list
    | BIndexedFamily of listKeys : (unit -> (Segment * TestName) list) * runCase : (Segment -> TestBody option)
    | BDynamic of factory : (unit -> DynamicTree list)

/// A node of the bound plan. `Guards` and `Tags` are this node's own; walkers accumulate
/// inherited ones.
and internal BoundNode =
    {
        Segment : Segment
        DisplayName : TestName
        Tags : Tag list
        Provenance : Provenance option
        Guards : Condition list
        Payload : BoundPayload
    }

/// A fully validated, executable test plan: every case is bound to a body, every family to
/// its handler, and all addresses are unique. Obtain one from `Engine.bind`; consume it with
/// `Discovery` and `Runner`.
type BoundPlan =
    internal
        {
            Roots : BoundNode list
        }

[<RequireQualifiedAccess>]
module Engine =

    let rec private ofTestTree (tree : TestTree) : BoundNode =
        match tree with
        | TestTree.TCase (segment, display, body) ->
            {
                Segment = segment
                DisplayName = display
                Tags = []
                Provenance = None
                Guards = []
                Payload = BoundPayload.BCase body
            }
        | TestTree.TGroup (segment, display, children) ->
            {
                Segment = segment
                DisplayName = display
                Tags = []
                Provenance = None
                Guards = []
                Payload = BoundPayload.BGroup (children |> List.map ofTestTree)
            }
        | TestTree.TIndexedFamily (segment, display, listKeys, runCase) ->
            {
                Segment = segment
                DisplayName = display
                Tags = []
                Provenance = None
                Guards = []
                Payload = BoundPayload.BIndexedFamily (listKeys, runCase)
            }
        | TestTree.TDynamic (segment, display, factory) ->
            {
                Segment = segment
                DisplayName = display
                Tags = []
                Provenance = None
                Guards = []
                Payload = BoundPayload.BDynamic factory
            }
        | TestTree.TGuarded (condition, tree) ->
            let node = ofTestTree tree

            { node with
                Guards = condition :: node.Guards
            }
        | TestTree.TTagged (tag, tree) ->
            let node = ofTestTree tree

            { node with
                Tags = tag :: node.Tags
            }
        | TestTree.TWithProvenance (provenance, tree) ->
            { ofTestTree tree with
                Provenance = Some provenance
            }

    /// Expands a node whose address relative to its parent is `path` (possibly
    /// multi-segment) into nested single-segment nodes, with `make` producing the innermost.
    let rec private expandPath (path : TestPath) (make : Segment -> BoundNode) : BoundNode =
        match TestPath.segments path with
        | [] -> failwith "unreachable: TestPath is non-empty"
        | [ segment ] -> make segment
        | segment :: rest ->
            let inner =
                expandPath
                    (TestPath.ofSegments rest
                     |> Option.defaultWith (fun () -> failwith "unreachable: rest is non-empty"))
                    make

            {
                Segment = segment
                DisplayName = Naming.displayName (Segment.toString segment)
                Tags = []
                Provenance = None
                Guards = []
                Payload = BoundPayload.BGroup [ inner ]
            }

    /// A manifest input path must be a clean '/'-separated relative path: no absolute
    /// paths, no '\\', no ':', no empty, '.', or '..' components. This is what makes
    /// "resolve against the manifest root" incapable of reaching outside that root.
    let private validateInputPath (path : string) : Result<string list, string> =
        if System.String.IsNullOrEmpty path then
            Error "the path is empty"
        elif path.Contains '\\' then
            Error "the path must use '/' separators"
        elif path.Contains ':' then
            Error "the path must not contain ':'"
        elif path.StartsWith '/' then
            Error "the path must be relative"
        else
            let components = path.Split '/' |> List.ofArray

            if components |> List.exists System.String.IsNullOrEmpty then
                Error "the path contains an empty component"
            elif components |> List.exists (fun c -> c = "." || c = "..") then
                Error "the path must not contain '.' or '..' components"
            else
                Ok components

    /// The body of a manifest file case: resolves the validated input components against the
    /// canonical manifest root and hands the (absolute) result to the family handler.
    /// Verifies the file still exists and still lies beneath the root, failing loudly rather
    /// than letting the handler produce a confusing error.
    let private fileCaseBody
        (rootFull : string)
        (handler : FileFamilyHandler)
        (relativePath : string)
        (components : string list)
        : TestBody
        =
        fun ct ->
            let full =
                System.IO.Path.GetFullPath (
                    (rootFull, components)
                    ||> List.fold (fun acc c -> System.IO.Path.Combine (acc, c))
                )

            // Bind-time validation of the components makes a lexical escape impossible;
            // check anyway, because running a handler on a file outside the root must never
            // happen.
            if
                not (
                    full.StartsWith (
                        rootFull + string System.IO.Path.DirectorySeparatorChar,
                        System.StringComparison.Ordinal
                    )
                )
            then
                System.Threading.Tasks.Task.FromResult (
                    TestOutcome.Failed (
                        sprintf "input file '%s' resolves outside the manifest root '%s'" relativePath rootFull
                    )
                )
            elif not (System.IO.File.Exists full) then
                System.Threading.Tasks.Task.FromResult (
                    TestOutcome.Failed (
                        sprintf "input file '%s' not found under manifest root '%s'" relativePath rootFull
                    )
                )
            else
                handler
                    {
                        ProjectRelativePath = relativePath
                        FullPath = full
                    }
                    ct

    let rec private ofManifestNode
        (handlers : Map<FamilyId, FamilyHandlerRegistration>)
        (rootFull : string)
        (parentId : TestId option)
        (guards : Condition list)
        (node : ManifestNode)
        : Result<BoundNode, BindError list>
        =
        let idOf (path : TestPath) : TestId =
            match parentId with
            | None -> TestId.ofPath path
            | Some parent -> TestId.child parent path

        match node with
        // Guards accumulate onto the innermost real node: for a multi-segment path they
        // must not land on the synthetic prefix groups `expandPath` creates, or unrelated
        // siblings sharing that prefix would conflict with (or inherit) the guard.
        | ManifestNode.Guarded (condition, inner) ->
            ofManifestNode handlers rootFull parentId (guards @ [ condition ]) inner
        | ManifestNode.Case case ->
            let id = idOf case.Path

            match Map.tryFind case.Family handlers with
            | None -> Error [ BindError.MissingFamilyHandler (case.Family, id) ]
            | Some registration ->
                let (CaseInputReference.File relativePath) = case.Input

                match validateInputPath relativePath with
                | Error reason -> Error [ BindError.InvalidInputPath (id, relativePath, reason) ]
                | Ok components ->
                    let provenance =
                        match registration.HandlerLocation with
                        | None -> case.Provenance
                        | Some location ->
                            let origin =
                                {
                                    Role = OriginRole.TestImplementation
                                    Location = location
                                    Description = None
                                }

                            match case.Provenance with
                            | None -> Some (Provenance.ofPrimary origin)
                            | Some p ->
                                Some
                                    { p with
                                        Related = p.Related @ [ origin ]
                                    }

                    expandPath
                        case.Path
                        (fun segment ->
                            {
                                Segment = segment
                                DisplayName = case.DisplayName
                                Tags = case.Tags
                                Provenance = provenance
                                Guards = guards
                                Payload =
                                    BoundPayload.BCase (
                                        fileCaseBody rootFull registration.Handler relativePath components
                                    )
                            }
                        )
                    |> Ok
        | ManifestNode.Group group ->
            let id = idOf group.Path

            let children, errors =
                group.Children
                |> List.map (ofManifestNode handlers rootFull (Some id) [])
                |> List.fold
                    (fun (children, errors) r ->
                        match r with
                        | Ok c -> (c :: children, errors)
                        | Error e -> (children, errors @ e)
                    )
                    ([], [])

            match errors with
            | [] ->
                expandPath
                    group.Path
                    (fun segment ->
                        {
                            Segment = segment
                            DisplayName = group.DisplayName
                            Tags = group.Tags
                            Provenance = group.Provenance
                            Guards = guards
                            Payload = BoundPayload.BGroup (List.rev children)
                        }
                    )
                |> Ok
            | errors -> Error errors

    /// Merges sibling nodes: group nodes at the same address merge recursively; any other
    /// address collision is an error. First-occurrence order is preserved.
    let rec private mergeSiblings
        (parentId : TestId option)
        (nodes : BoundNode list)
        : BoundNode list * BindError list
        =
        let idOf (segment : Segment) : TestId =
            let path = TestPath.singleton segment

            match parentId with
            | None -> TestId.ofPath path
            | Some parent -> TestId.child parent path

        let ordered = nodes |> List.map (fun n -> n.Segment) |> List.distinct

        let bySegment = nodes |> List.groupBy (fun n -> n.Segment) |> Map.ofList

        let merged, errors =
            ordered
            |> List.map (fun segment ->
                let id = idOf segment
                let group = Map.find segment bySegment

                let isGroup (n : BoundNode) : bool =
                    match n.Payload with
                    | BoundPayload.BGroup _ -> true
                    | BoundPayload.BCase _
                    | BoundPayload.BIndexedFamily _
                    | BoundPayload.BDynamic _ -> false

                match group with
                | [] -> failwith "unreachable: groupBy produces non-empty groups"
                | [ node ] ->
                    match node.Payload with
                    | BoundPayload.BGroup children ->
                        let children, errors = mergeSiblings (Some id) children

                        { node with
                            Payload = BoundPayload.BGroup children
                        },
                        errors
                    | BoundPayload.BCase _
                    | BoundPayload.BIndexedFamily _
                    | BoundPayload.BDynamic _ -> node, []
                | first :: _ as duplicates ->
                    // Even when this address itself is in error, descend into any group
                    // members so nested problems are reported too: bind promises to report
                    // every error, not just the shallowest.
                    let allChildren =
                        duplicates
                        |> List.collect (fun n ->
                            match n.Payload with
                            | BoundPayload.BGroup children -> children
                            | BoundPayload.BCase _
                            | BoundPayload.BIndexedFamily _
                            | BoundPayload.BDynamic _ -> []
                        )

                    let children, nestedErrors =
                        match allChildren with
                        | [] -> [], []
                        | allChildren -> mergeSiblings (Some id) allChildren

                    if not (duplicates |> List.forall isGroup) then
                        // Report once per colliding address, not once per collision.
                        first, BindError.DuplicateId id :: nestedErrors
                    else
                        let conflicts =
                            [
                                if duplicates |> List.exists (fun n -> n.DisplayName <> first.DisplayName) then
                                    yield "display names differ"
                                if duplicates |> List.exists (fun n -> n.Guards <> first.Guards) then
                                    yield "guards differ"
                            ]

                        match conflicts with
                        | _ :: _ ->
                            first,
                            BindError.ConflictingGroupDefinitions (id, String.concat "; " conflicts)
                            :: nestedErrors
                        | [] ->
                            let tags = duplicates |> List.collect (fun n -> n.Tags) |> List.distinct

                            let provenance = duplicates |> List.tryPick (fun n -> n.Provenance)

                            { first with
                                Tags = tags
                                Provenance = provenance
                                Payload = BoundPayload.BGroup children
                            },
                            nestedErrors
            )
            |> List.fold (fun (nodes, errors) (n, e) -> (n :: nodes, errors @ e)) ([], [])

        List.rev merged, errors

    /// Binds a suite definition plus zero or more manifests into one validated plan.
    ///
    /// Guarantees on `Ok`: every address in the plan is unique; every manifest case has a
    /// registered family handler and a clean relative input path that cannot escape its
    /// manifest root; every declared family has a handler; no test body, indexed-family
    /// enumeration, or dynamic factory has been executed. On `Error`, every detected
    /// problem is reported.
    let bind (definition : TestSuiteDefinition) (manifests : LoadedManifest list) : Result<BoundPlan, BindError list> =
        let duplicateFamilies =
            definition.Handlers
            |> List.countBy (fun r -> r.Family)
            |> List.filter (fun (_, n) -> n > 1)
            |> List.map (fst >> BindError.DuplicateFamilyRegistration)

        let handlers = definition.Handlers |> List.map (fun r -> r.Family, r) |> Map.ofList

        let unhandledDeclarations =
            definition.FileFamilies
            |> List.map (fun d -> d.Family)
            |> List.distinct
            |> List.filter (fun f -> not (Map.containsKey f handlers))
            |> List.map BindError.UnhandledFamilyDeclaration

        let codeRoots = definition.Tree |> List.map ofTestTree

        let manifestRoots, manifestErrors =
            manifests
            |> List.collect (fun loaded ->
                let rootFull =
                    (System.IO.Path.GetFullPath loaded.Root).TrimEnd System.IO.Path.DirectorySeparatorChar

                loaded.Manifest.Nodes |> List.map (ofManifestNode handlers rootFull None [])
            )
            |> List.fold
                (fun (nodes, errors) r ->
                    match r with
                    | Ok n -> (n :: nodes, errors)
                    | Error e -> (nodes, errors @ e)
                )
                ([], [])

        let roots, mergeErrors = mergeSiblings None (codeRoots @ List.rev manifestRoots)

        match duplicateFamilies @ unhandledDeclarations @ manifestErrors @ mergeErrors with
        | [] ->
            Ok
                {
                    Roots = roots
                }
        | errors -> Error errors
