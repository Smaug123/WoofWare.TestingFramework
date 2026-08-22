namespace WoofWare.TestingFramework

/// One way in which a committed manifest has drifted from the manifest that generation
/// produces today. Ids are the stable addresses, so drift is expressed in the same terms a
/// reader of either manifest sees.
[<RequireQualifiedAccess>]
type ManifestDrift =
    /// Generation now produces this case, but the committed manifest lacks it.
    | CaseMissingFromCommitted of TestId
    /// The committed manifest has this case, but generation no longer produces it.
    | CaseNoLongerGenerated of TestId
    /// Both have the case, with different content.
    | CaseChanged of id : TestId * reasons : string list
    | GroupMissingFromCommitted of TestId
    | GroupNoLongerGenerated of TestId
    | GroupChanged of id : TestId * reasons : string list
    /// The two manifests have identical cases and groups but are arranged differently
    /// (e.g. node order, or guards distributed differently with the same effect).
    | StructuralDrift

[<RequireQualifiedAccess>]
module ManifestDrift =
    let describe (d : ManifestDrift) : string =
        match d with
        | ManifestDrift.CaseMissingFromCommitted id ->
            sprintf "case '%s' is newly generated but not in the committed manifest" (TestId.toString id)
        | ManifestDrift.CaseNoLongerGenerated id ->
            sprintf "case '%s' is in the committed manifest but is no longer generated" (TestId.toString id)
        | ManifestDrift.CaseChanged (id, reasons) ->
            sprintf "case '%s' has changed: %s" (TestId.toString id) (String.concat ", " reasons)
        | ManifestDrift.GroupMissingFromCommitted id ->
            sprintf "group '%s' is newly generated but not in the committed manifest" (TestId.toString id)
        | ManifestDrift.GroupNoLongerGenerated id ->
            sprintf "group '%s' is in the committed manifest but is no longer generated" (TestId.toString id)
        | ManifestDrift.GroupChanged (id, reasons) ->
            sprintf "group '%s' has changed: %s" (TestId.toString id) (String.concat ", " reasons)
        | ManifestDrift.StructuralDrift ->
            "the manifests have identical cases and groups but differ structurally (e.g. node order)"

[<RequireQualifiedAccess>]
module ManifestDiff =

    /// Everything that matters about a case, keyed by its absolute id. `Guards` are the
    /// effective guards on the path to the node, so a guard moved between equivalent
    /// positions is not reported as a content change.
    type private CaseView =
        {
            DisplayName : TestName
            Family : FamilyId
            Input : CaseInputReference
            Tags : Tag list
            Guards : Condition list
            Provenance : Provenance option
        }

    type private GroupView =
        {
            DisplayName : TestName
            Tags : Tag list
            Guards : Condition list
            Provenance : Provenance option
        }

    let rec private flattenNode
        (parent : TestId option)
        (guards : Condition list)
        (node : ManifestNode)
        (cases : Map<TestId, CaseView>)
        (groups : Map<TestId, GroupView>)
        : Map<TestId, CaseView> * Map<TestId, GroupView>
        =
        let idOf (path : TestPath) : TestId =
            match parent with
            | None -> TestId.ofPath path
            | Some parent -> TestId.child parent path

        match node with
        | ManifestNode.Guarded (condition, inner) -> flattenNode parent (guards @ [ condition ]) inner cases groups
        | ManifestNode.Case case ->
            let view =
                {
                    DisplayName = case.DisplayName
                    Family = case.Family
                    Input = case.Input
                    Tags = case.Tags
                    Guards = guards
                    Provenance = case.Provenance
                }

            Map.add (idOf case.Path) view cases, groups
        | ManifestNode.Group group ->
            let id = idOf group.Path

            let view =
                {
                    DisplayName = group.DisplayName
                    Tags = group.Tags
                    Guards = guards
                    Provenance = group.Provenance
                }

            ((cases, Map.add id view groups), group.Children)
            ||> List.fold (fun (cases, groups) child -> flattenNode (Some id) guards child cases groups)

    let private flatten (manifest : Manifest) : Map<TestId, CaseView> * Map<TestId, GroupView> =
        ((Map.empty, Map.empty), manifest.Nodes)
        ||> List.fold (fun (cases, groups) node -> flattenNode None [] node cases groups)

    let private caseReasons (generated : CaseView) (committed : CaseView) : string list =
        [
            if generated.DisplayName <> committed.DisplayName then
                yield "display name differs"
            if generated.Family <> committed.Family then
                yield "family differs"
            if generated.Input <> committed.Input then
                yield "input differs"
            if generated.Tags <> committed.Tags then
                yield "tags differ"
            if generated.Guards <> committed.Guards then
                yield "guards differ"
            if generated.Provenance <> committed.Provenance then
                yield "provenance differs"
        ]

    let private groupReasons (generated : GroupView) (committed : GroupView) : string list =
        [
            if generated.DisplayName <> committed.DisplayName then
                yield "display name differs"
            if generated.Tags <> committed.Tags then
                yield "tags differ"
            if generated.Guards <> committed.Guards then
                yield "guards differ"
            if generated.Provenance <> committed.Provenance then
                yield "provenance differs"
        ]

    let private sortByIdString (ids : TestId seq) : TestId list =
        ids
        |> List.ofSeq
        |> List.sortWith (fun a b -> System.String.CompareOrdinal (TestId.toString a, TestId.toString b))

    /// Compares the manifest generation produces now (`generated`) against a previously
    /// written one (`committed`).
    ///
    /// Guarantees: the result is `[]` iff the two manifests are structurally equal, so an
    /// empty diff is proof of freshness; any inequality is reported as at least one drift
    /// entry, itemised by stable id where possible and as `StructuralDrift` otherwise. The
    /// result is deterministic: each category is sorted by id.
    let diff (generated : Manifest) (committed : Manifest) : ManifestDrift list =
        if generated = committed then
            []
        else
            let generatedCases, generatedGroups = flatten generated
            let committedCases, committedGroups = flatten committed

            let drifts =
                [
                    yield!
                        generatedCases.Keys
                        |> Seq.filter (fun id -> not (Map.containsKey id committedCases))
                        |> sortByIdString
                        |> List.map ManifestDrift.CaseMissingFromCommitted
                    yield!
                        committedCases.Keys
                        |> Seq.filter (fun id -> not (Map.containsKey id generatedCases))
                        |> sortByIdString
                        |> List.map ManifestDrift.CaseNoLongerGenerated
                    yield!
                        generatedCases.Keys
                        |> Seq.filter (fun id -> Map.containsKey id committedCases)
                        |> sortByIdString
                        |> List.choose (fun id ->
                            match caseReasons (Map.find id generatedCases) (Map.find id committedCases) with
                            | [] -> None
                            | reasons -> Some (ManifestDrift.CaseChanged (id, reasons))
                        )
                    yield!
                        generatedGroups.Keys
                        |> Seq.filter (fun id -> not (Map.containsKey id committedGroups))
                        |> sortByIdString
                        |> List.map ManifestDrift.GroupMissingFromCommitted
                    yield!
                        committedGroups.Keys
                        |> Seq.filter (fun id -> not (Map.containsKey id generatedGroups))
                        |> sortByIdString
                        |> List.map ManifestDrift.GroupNoLongerGenerated
                    yield!
                        generatedGroups.Keys
                        |> Seq.filter (fun id -> Map.containsKey id committedGroups)
                        |> sortByIdString
                        |> List.choose (fun id ->
                            match groupReasons (Map.find id generatedGroups) (Map.find id committedGroups) with
                            | [] -> None
                            | reasons -> Some (ManifestDrift.GroupChanged (id, reasons))
                        )
                ]

            match drifts with
            | [] -> [ ManifestDrift.StructuralDrift ]
            | drifts -> drifts
