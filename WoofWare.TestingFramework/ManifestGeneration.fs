namespace WoofWare.TestingFramework

[<RequireQualifiedAccess>]
module internal Naming =
    /// Derives a display name from an address string. Names are trimmed and non-empty, so a
    /// whitespace-only address (legal in a filesystem) is quoted to keep it visible.
    let displayName (s : string) : TestName =
        match TestName.make s with
        | Some n -> n
        | None ->
            match TestName.make ("\"" + s + "\"") with
            | Some n -> n
            | None -> failwith "unreachable: a quoted string is never whitespace-only"

/// A project-static declaration: every file matching `Include` (relative to the project
/// root) denotes one test in family `Family`, mounted in the plan under `GroupPath`.
///
/// Test identity is the group path plus the file's path with the pattern's static directory
/// prefix stripped: renaming a file changes the test's identity; changing its contents does
/// not.
type FileFamilyDeclaration =
    {
        Family : FamilyId
        /// Where in the plan the family's group node lives.
        GroupPath : TestPath
        /// Display name for the group node.
        GroupDisplayName : TestName
        Include : GlobPattern
        /// Tags on the group node, applying to every case in the family.
        Tags : Tag list
        /// Where the declaration itself lives, if known; recorded as a related origin of
        /// every generated case.
        DeclarationOrigin : TestOrigin option
    }

[<RequireQualifiedAccess>]
module FileFamilyDeclaration =

    /// A declaration whose group display name is the final segment of `groupPath`.
    let create (family : FamilyId) (groupPath : TestPath) (include_ : GlobPattern) : FileFamilyDeclaration =
        let display =
            TestPath.segments groupPath
            |> List.last
            |> Segment.toString
            |> Naming.displayName

        {
            Family = family
            GroupPath = groupPath
            GroupDisplayName = display
            Include = include_
            Tags = []
            DeclarationOrigin = None
        }

[<RequireQualifiedAccess>]
type GenerationError =
    /// The project root itself does not exist. Distinguished from a missing glob-prefix
    /// directory (which legitimately yields an empty family): a mistyped root must not
    /// silently produce an empty manifest.
    | RootNotFound of root : string
    /// Declarations sharing an address disagree (colliding cases, or merged groups whose
    /// display names differ).
    | ConflictingDeclarations of path : TestPath * reason : string
    /// A candidate file path contained an empty component, so no address could be derived
    /// from it.
    | InvalidFilePath of family : FamilyId * path : string

[<RequireQualifiedAccess>]
module GenerationError =
    let describe (e : GenerationError) : string =
        match e with
        | GenerationError.RootNotFound root -> sprintf "project root '%s' does not exist" root
        | GenerationError.ConflictingDeclarations (path, reason) ->
            sprintf "declarations conflict at '%s': %s" (TestPath.toString path) reason
        | GenerationError.InvalidFilePath (family, path) ->
            sprintf "family '%s': cannot derive a test address from file path '%s'" (FamilyId.toString family) path

[<RequireQualifiedAccess>]
module ManifestGeneration =

    /// One case: its address segments below the group node, and the matched file path
    /// (project-root-relative).
    type private PendingCase =
        {
            AddressSegments : Segment list
            RelativePath : string
        }

    /// Builds the (deterministically ordered) children of a group node from cases addressed
    /// relative to it.
    let rec private buildChildren (declaration : FileFamilyDeclaration) (cases : PendingCase list) : ManifestNode list =
        let leaves, nested =
            cases |> List.partition (fun c -> List.length c.AddressSegments = 1)

        let leafNodes =
            leaves
            |> List.map (fun c ->
                let segment = List.exactlyOne c.AddressSegments

                let displayName = Naming.displayName (Segment.toString segment)

                let provenance =
                    {
                        Primary =
                            {
                                Role = OriginRole.CaseInput
                                Location =
                                    {
                                        File = c.RelativePath
                                        Range = None
                                    }
                                Description = None
                            }
                        Related = Option.toList declaration.DeclarationOrigin
                    }

                let case =
                    {
                        Path = TestPath.singleton segment
                        DisplayName = displayName
                        Family = declaration.Family
                        Input = CaseInputReference.File c.RelativePath
                        Tags = []
                        Provenance = Some provenance
                    }

                Segment.toString segment, ManifestNode.Case case
            )

        let groupNodes =
            nested
            |> List.groupBy (fun c -> List.head c.AddressSegments)
            |> List.map (fun (segment, cases) ->
                let children =
                    cases
                    |> List.map (fun c ->
                        { c with
                            AddressSegments = List.tail c.AddressSegments
                        }
                    )
                    |> buildChildren declaration

                let displayName = Naming.displayName (Segment.toString segment)

                let group =
                    {
                        Path = TestPath.singleton segment
                        DisplayName = displayName
                        Tags = []
                        Provenance = None
                        Children = children
                    }

                Segment.toString segment, ManifestNode.Group group
            )

        leafNodes @ groupNodes
        |> List.sortWith (fun (a, _) (b, _) -> System.String.CompareOrdinal (a, b))
        |> List.map snd

    /// Pure core of generation for one declaration: `candidateFiles` are
    /// project-root-relative, '/'-separated paths (typically an enumeration of the project
    /// tree, or of the pattern's static prefix directory); files not matching the pattern
    /// are ignored. Deterministic: independent of the order of `candidateFiles`, and
    /// duplicates are collapsed.
    let generateForDeclaration
        (declaration : FileFamilyDeclaration)
        (candidateFiles : string list)
        : Result<ManifestNode, GenerationError>
        =
        let matching =
            candidateFiles
            |> List.filter (GlobPattern.isMatch declaration.Include)
            |> List.distinct

        let prefix = GlobPattern.staticDirectoryPrefix declaration.Include

        let pending : Result<PendingCase list, GenerationError> =
            matching
            |> ResultList.traverse (fun path ->
                let components = path.Split '/' |> List.ofArray

                // Every matching path starts with the pattern's static directory prefix;
                // strip it so addresses are relative to the interesting part of the tree.
                let stripped =
                    let rec strip (prefix : string list) (components : string list) : string list =
                        match prefix, components with
                        | [], components -> components
                        | p :: prest, c :: crest when p = c -> strip prest crest
                        | _, components -> components

                    strip prefix components

                let segments = stripped |> List.map Segment.make

                if segments |> List.exists Option.isNone then
                    Error (GenerationError.InvalidFilePath (declaration.Family, path))
                else
                    Ok
                        {
                            AddressSegments = segments |> List.map Option.get
                            RelativePath = path
                        }
            )

        match pending with
        | Error e -> Error e
        | Ok pending ->

        let group =
            {
                Path = declaration.GroupPath
                DisplayName = declaration.GroupDisplayName
                Tags = declaration.Tags
                Provenance = declaration.DeclarationOrigin |> Option.map Provenance.ofPrimary
                Children = buildChildren declaration pending
            }

        Ok (ManifestNode.Group group)

    /// Merges sibling nodes produced by separate declarations: group nodes with the same
    /// relative path merge recursively, so independent families can contribute cases to one
    /// group. Colliding cases and disagreeing group display names are errors. When
    /// `sortMerged` is set the merged siblings are re-sorted into the deterministic ordinal
    /// order `buildChildren` uses; the top level instead preserves declaration order.
    let rec private mergeGenerated
        (contextPath : TestPath option)
        (sortMerged : bool)
        (nodes : ManifestNode list)
        : ManifestNode list * GenerationError list
        =
        let pathOf (node : ManifestNode) : TestPath option =
            match node with
            | ManifestNode.Case case -> Some case.Path
            | ManifestNode.Group group -> Some group.Path
            // Generation never produces guards; leave any (future) guarded node unmerged.
            | ManifestNode.Guarded _ -> None

        let keyed, unkeyed = nodes |> List.partition (fun n -> (pathOf n).IsSome)

        let ordered = keyed |> List.map (fun n -> Option.get (pathOf n)) |> List.distinct

        let ordered =
            if sortMerged then
                ordered
                |> List.sortWith (fun a b ->
                    let render (p : TestPath) : string =
                        TestPath.segments p |> List.map Segment.toString |> String.concat "/"

                    System.String.CompareOrdinal (render a, render b)
                )
            else
                ordered

        let byPath = keyed |> List.groupBy (fun n -> Option.get (pathOf n))

        let merged, errors =
            ordered
            |> List.map (fun path ->
                let fullPath =
                    match contextPath with
                    | None -> path
                    | Some context -> TestPath.append context path

                let group = byPath |> List.find (fun (p, _) -> p = path) |> snd

                let asGroup (n : ManifestNode) : ManifestGroup option =
                    match n with
                    | ManifestNode.Group g -> Some g
                    | ManifestNode.Case _
                    | ManifestNode.Guarded _ -> None

                match group with
                | [] -> failwith "unreachable: groupBy produces non-empty groups"
                | [ node ] -> node, []
                | nodes ->
                    let groups = nodes |> List.choose asGroup

                    if List.length groups <> List.length nodes then
                        List.head nodes,
                        [
                            GenerationError.ConflictingDeclarations (
                                fullPath,
                                "more than one declaration produces a case at this address"
                            )
                        ]
                    else
                        let first = List.head groups

                        if groups |> List.exists (fun g -> g.DisplayName <> first.DisplayName) then
                            List.head nodes,
                            [
                                GenerationError.ConflictingDeclarations (fullPath, "group display names differ")
                            ]
                        else
                            let children, errors =
                                groups
                                |> List.collect (fun g -> g.Children)
                                |> mergeGenerated (Some fullPath) true

                            ManifestNode.Group
                                { first with
                                    Tags = groups |> List.collect (fun g -> g.Tags) |> List.distinct
                                    Provenance = groups |> List.tryPick (fun g -> g.Provenance)
                                    Children = children
                                },
                            errors
            )
            |> List.fold (fun (nodes, errors) (n, e) -> (n :: nodes, errors @ e)) ([], [])

        List.rev merged @ unkeyed, errors

    /// Pure generation over several declarations: `candidateFiles` maps each declaration to
    /// its candidate file list (see `generateForDeclaration`). Declarations may share a
    /// group path: their groups merge, so independent families can contribute cases to the
    /// same group; colliding cases are errors.
    let generate (declarations : (FileFamilyDeclaration * string list) list) : Result<Manifest, GenerationError list> =
        let nodes, errors =
            declarations
            |> List.map (fun (d, files) -> generateForDeclaration d files)
            |> List.fold
                (fun (nodes, errors) r ->
                    match r with
                    | Ok node -> (node :: nodes, errors)
                    | Error e -> (nodes, e :: errors)
                )
                ([], [])

        let merged, mergeErrors = mergeGenerated None false (List.rev nodes)

        match List.rev errors @ mergeErrors with
        | [] ->
            Ok
                {
                    Nodes = merged
                }
        | errors -> Error errors

    /// Enumerates files below `root`, restricted to the declaration's static directory
    /// prefix, returning project-root-relative '/'-separated paths. This is the only
    /// filesystem effect in generation.
    let internal enumerateCandidates (root : string) (declaration : FileFamilyDeclaration) : string list =
        let prefix = GlobPattern.staticDirectoryPrefix declaration.Include

        let dir =
            (root, prefix) ||> List.fold (fun acc p -> System.IO.Path.Combine (acc, p))

        if not (System.IO.Directory.Exists dir) then
            []
        else
            let rootFull =
                System.IO.Path.GetFullPath root |> fun p -> p.TrimEnd [| '/' ; '\\' |]

            System.IO.Directory.EnumerateFiles (dir, "*", System.IO.SearchOption.AllDirectories)
            |> Seq.map (fun f ->
                let full = System.IO.Path.GetFullPath f

                full.Substring(rootFull.Length).TrimStart([| '/' ; '\\' |]).Replace ('\\', '/')
            )
            |> List.ofSeq

    /// Expands each declaration against the filesystem under `root` and generates the
    /// manifest. Discovery-by-generation is bounded, isolated work: it enumerates
    /// directories and computes addresses; it never loads or executes test code.
    ///
    /// A missing `root` is an error: a mistyped root must fail loudly, not masquerade as an
    /// empty project. (A missing glob-prefix directory *within* an existing root is fine and
    /// yields an empty family.)
    let generateFromDirectory
        (root : string)
        (declarations : FileFamilyDeclaration list)
        : Result<Manifest, GenerationError list>
        =
        if not (System.IO.Directory.Exists root) then
            Error [ GenerationError.RootNotFound root ]
        else
            declarations |> List.map (fun d -> d, enumerateCandidates root d) |> generate
