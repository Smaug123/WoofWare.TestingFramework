namespace WoofWare.TestingFramework

/// What kind of thing a discovered node is.
[<RequireQualifiedAccess>]
type DiscoveredKind =
    /// A single executable test.
    | Case
    | Group
    /// A runtime-indexed family root. Its children are present iff discovery was asked to
    /// expand indexed families.
    | IndexedFamily
    /// One key of an expanded indexed family.
    | IndexedCase
    /// An opaque dynamic root: its descendants are known only by executing its factory,
    /// which discovery never does.
    | DynamicRoot

/// One node of the discovered test tree: pure data, suitable for display, filtering, or
/// serialization by any consumer.
type DiscoveredNode =
    {
        Id : TestId
        DisplayName : TestName
        Kind : DiscoveredKind
        /// Effective tags: this node's own plus all inherited from ancestors.
        Tags : Tag list
        /// Effective guards: every condition on the path from the root to this node
        /// (inclusive). Empty means the node runs unconditionally.
        Guards : Condition list
        Provenance : Provenance option
        /// Problems encountered while discovering this node (e.g. an indexed family whose
        /// key enumeration threw). Discovery reports these rather than crashing or silently
        /// omitting topology.
        Diagnostics : string list
        Children : DiscoveredNode list
    }

type DiscoveryOptions =
    {
        /// Iff true, indexed families' `ListKeys` are invoked to list their cases. This is
        /// the only code an expansion runs: test bodies and dynamic factories are never
        /// executed by discovery.
        ExpandIndexedFamilies : bool
    }

[<RequireQualifiedAccess>]
module DiscoveryOptions =
    let default' : DiscoveryOptions =
        {
            ExpandIndexedFamilies = false
        }

[<RequireQualifiedAccess>]
module Discovery =

    let rec private walk
        (options : DiscoveryOptions)
        (parentId : TestId option)
        (inheritedTags : Tag list)
        (inheritedGuards : Condition list)
        (node : BoundNode)
        : DiscoveredNode
        =
        let id =
            let path = TestPath.singleton node.Segment

            match parentId with
            | None -> TestId.ofPath path
            | Some parent -> TestId.child parent path

        let tags = inheritedTags @ node.Tags |> List.distinct
        let guards = inheritedGuards @ node.Guards

        let make (kind : DiscoveredKind) (diagnostics : string list) (children : DiscoveredNode list) : DiscoveredNode =
            {
                Id = id
                DisplayName = node.DisplayName
                Kind = kind
                Tags = tags
                Guards = guards
                Provenance = node.Provenance
                Diagnostics = diagnostics
                Children = children
            }

        match node.Payload with
        | BoundPayload.BCase _ -> make DiscoveredKind.Case [] []
        | BoundPayload.BGroup children ->
            make DiscoveredKind.Group [] (children |> List.map (walk options (Some id) tags guards))
        | BoundPayload.BDynamic _ -> make DiscoveredKind.DynamicRoot [] []
        | BoundPayload.BIndexedFamily (listKeys, _) ->
            if not options.ExpandIndexedFamilies then
                make DiscoveredKind.IndexedFamily [] []
            else
                let keys =
                    try
                        Ok (listKeys ())
                    with e ->
                        Error (sprintf "listing keys failed: %O" e)

                match keys with
                | Error diagnostic -> make DiscoveredKind.IndexedFamily [ diagnostic ] []
                | Ok keys ->
                    // Keys address cases, so duplicates would produce duplicate ids: keep
                    // the first occurrence of each and report the rest as diagnostics.
                    let diagnostics =
                        keys
                        |> List.countBy fst
                        |> List.filter (fun (_, n) -> n > 1)
                        |> List.map (fun (key, _) ->
                            sprintf "indexed family lists duplicate key '%s'" (Segment.toString key)
                        )

                    let keys = keys |> List.distinctBy fst

                    keys
                    |> List.map (fun (key, display) ->
                        {
                            Id = TestId.child id (TestPath.singleton key)
                            DisplayName = display
                            Kind = DiscoveredKind.IndexedCase
                            Tags = tags
                            Guards = guards
                            Provenance = None
                            Diagnostics = []
                            Children = []
                        }
                    )
                    |> make DiscoveredKind.IndexedFamily diagnostics

    /// Lists the plan's topology. Executes no test bodies and no dynamic factories;
    /// evaluates no guards (guards are reported as data on each node). The only user code it
    /// can run is `ListKeys` of indexed families, and only when
    /// `options.ExpandIndexedFamilies` is set.
    let discover (options : DiscoveryOptions) (plan : BoundPlan) : DiscoveredNode list =
        plan.Roots |> List.map (walk options None [] [])

    /// Every discovered node in the tree, depth-first.
    let rec private flatten (node : DiscoveredNode) : DiscoveredNode list =
        node :: (node.Children |> List.collect flatten)

    /// The leaves of a discovery result: the individually addressable tests.
    let cases (nodes : DiscoveredNode list) : DiscoveredNode list =
        nodes
        |> List.collect flatten
        |> List.filter (fun n ->
            match n.Kind with
            | DiscoveredKind.Case
            | DiscoveredKind.IndexedCase -> true
            | DiscoveredKind.Group
            | DiscoveredKind.IndexedFamily
            | DiscoveredKind.DynamicRoot -> false
        )
