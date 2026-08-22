namespace WoofWare.TestingFramework

open System.Text.Json.Nodes

/// Identifies a family of tests that share one handler: the manifest describes the cases,
/// and the test assembly registers exactly one handler per family. Construct with
/// `FamilyId.make`; a `FamilyId` is proof the identifier is non-empty with no surrounding
/// whitespace.
[<Struct>]
type FamilyId =
    private
        {
            FamilyId : string
        }

[<RequireQualifiedAccess>]
module FamilyId =
    /// Returns None if `s` is null or entirely whitespace. Surrounding whitespace is
    /// stripped.
    let make (s : string) : FamilyId option =
        if System.String.IsNullOrWhiteSpace s then
            None
        else
            Some
                {
                    FamilyId = s.Trim ()
                }

    let toString (f : FamilyId) : string = f.FamilyId

/// How the runner locates the input of a manifest case at execution time.
[<RequireQualifiedAccess>]
type CaseInputReference =
    /// A path relative to the manifest's root directory, '/'-separated.
    | File of relativePath : string

/// A leaf in a manifest: one test case belonging to a family. The case's address relative to
/// its parent is `Path`; a multi-segment path denotes implicit intermediate groups (e.g. a
/// file in a subdirectory).
type ManifestCase =
    {
        Path : TestPath
        DisplayName : TestName
        Family : FamilyId
        Input : CaseInputReference
        Tags : Tag list
        Provenance : Provenance option
    }

/// A node in a manifest: the project-static part of a test plan, serializable and readable
/// without loading or executing any test code.
[<RequireQualifiedAccess>]
type ManifestNode =
    | Case of ManifestCase
    | Group of ManifestGroup
    /// The wrapped node exists in the topology regardless of the condition; the condition
    /// decides at run time whether its tests execute or are skipped.
    | Guarded of Condition * ManifestNode

and ManifestGroup =
    {
        Path : TestPath
        DisplayName : TestName
        Tags : Tag list
        Provenance : Provenance option
        Children : ManifestNode list
    }

/// A serializable description of project-static test topology. This is the artifact that
/// makes discovery possible without a build: it can be generated from project data (e.g. glob
/// declarations plus a directory listing) and consumed by any tool.
type Manifest =
    {
        Nodes : ManifestNode list
    }

[<RequireQualifiedAccess>]
module internal ConditionJson =

    let private platformToJson (p : Platform) : JsonNode =
        match p with
        | Platform.Linux -> Json.obj [ "kind", Json.str "linux" ]
        | Platform.MacOS -> Json.obj [ "kind", Json.str "macos" ]
        | Platform.Windows -> Json.obj [ "kind", Json.str "windows" ]
        | Platform.Other name -> Json.obj [ "kind", Json.str "other" ; "name", Json.str name ]

    let private platformOfJson (context : string) (node : JsonNode) : Result<Platform, string> =
        result {
            let! o = Json.asObject context node
            let! kind = Json.getString context "kind" o

            match kind with
            | "linux" -> return Platform.Linux
            | "macos" -> return Platform.MacOS
            | "windows" -> return Platform.Windows
            | "other" ->
                let! name = Json.getString context "name" o
                return Platform.Other name
            | k -> return! Error (sprintf "%s: unknown platform kind '%s'" context k)
        }

    let rec toJson (c : Condition) : JsonNode =
        match c with
        | Condition.EnvironmentVariableSet name -> Json.obj [ "kind", Json.str "env-set" ; "name", Json.str name ]
        | Condition.EnvironmentVariableEquals (name, value) ->
            Json.obj
                [
                    "kind", Json.str "env-equals"
                    "name", Json.str name
                    "value", Json.str value
                ]
        | Condition.OnPlatform p -> Json.obj [ "kind", Json.str "platform" ; "platform", platformToJson p ]
        | Condition.Not c -> Json.obj [ "kind", Json.str "not" ; "condition", toJson c ]
        | Condition.And (a, b) -> Json.obj [ "kind", Json.str "and" ; "left", toJson a ; "right", toJson b ]
        | Condition.Or (a, b) -> Json.obj [ "kind", Json.str "or" ; "left", toJson a ; "right", toJson b ]

    let rec ofJson (context : string) (node : JsonNode) : Result<Condition, string> =
        result {
            let! o = Json.asObject context node
            let! kind = Json.getString context "kind" o

            match kind with
            | "env-set" ->
                let! name = Json.getString context "name" o
                return Condition.EnvironmentVariableSet name
            | "env-equals" ->
                let! name = Json.getString context "name" o
                let! value = Json.getString context "value" o
                return Condition.EnvironmentVariableEquals (name, value)
            | "platform" ->
                let! p = Json.getField context "platform" o
                let! p = platformOfJson (sprintf "%s.platform" context) p
                return Condition.OnPlatform p
            | "not" ->
                let! c = Json.getField context "condition" o
                let! c = ofJson (sprintf "%s.condition" context) c
                return Condition.Not c
            | "and" ->
                let! l = Json.getField context "left" o
                let! l = ofJson (sprintf "%s.left" context) l
                let! r = Json.getField context "right" o
                let! r = ofJson (sprintf "%s.right" context) r
                return Condition.And (l, r)
            | "or" ->
                let! l = Json.getField context "left" o
                let! l = ofJson (sprintf "%s.left" context) l
                let! r = Json.getField context "right" o
                let! r = ofJson (sprintf "%s.right" context) r
                return Condition.Or (l, r)
            | k -> return! Error (sprintf "%s: unknown condition kind '%s'" context k)
        }

[<RequireQualifiedAccess>]
module internal ProvenanceJson =

    let private roleToString (r : OriginRole) : string =
        match r with
        | OriginRole.CaseInput -> "case-input"
        | OriginRole.FamilyDeclaration -> "family-declaration"
        | OriginRole.TestImplementation -> "test-implementation"
        | OriginRole.GeneratorInvocation -> "generator-invocation"
        | OriginRole.GeneratorDefinition -> "generator-definition"

    let private roleOfString (context : string) (s : string) : Result<OriginRole, string> =
        match s with
        | "case-input" -> Ok OriginRole.CaseInput
        | "family-declaration" -> Ok OriginRole.FamilyDeclaration
        | "test-implementation" -> Ok OriginRole.TestImplementation
        | "generator-invocation" -> Ok OriginRole.GeneratorInvocation
        | "generator-definition" -> Ok OriginRole.GeneratorDefinition
        | s -> Error (sprintf "%s: unknown origin role '%s'" context s)

    let private rangeToJson (r : SourceRange) : JsonNode =
        Json.obj
            [
                "startLine", Json.num r.StartLine
                "startColumn", Json.num r.StartColumn
                "endLine", Json.num r.EndLine
                "endColumn", Json.num r.EndColumn
            ]

    let private rangeOfJson (context : string) (node : JsonNode) : Result<SourceRange, string> =
        result {
            let! o = Json.asObject context node
            let! startLine = Json.getInt context "startLine" o
            let! startColumn = Json.getInt context "startColumn" o
            let! endLine = Json.getInt context "endLine" o
            let! endColumn = Json.getInt context "endColumn" o

            return
                {
                    StartLine = startLine
                    StartColumn = startColumn
                    EndLine = endLine
                    EndColumn = endColumn
                }
        }

    let private originToJson (origin : TestOrigin) : JsonNode =
        [
            yield "role", Json.str (roleToString origin.Role)
            yield "file", Json.str origin.Location.File
            match origin.Location.Range with
            | None -> ()
            | Some r -> yield "range", rangeToJson r
            match origin.Description with
            | None -> ()
            | Some d -> yield "description", Json.str d
        ]
        |> Json.obj

    let private originOfJson (context : string) (node : JsonNode) : Result<TestOrigin, string> =
        result {
            let! o = Json.asObject context node
            let! role = Json.getString context "role" o
            let! role = roleOfString (sprintf "%s.role" context) role
            let! file = Json.getString context "file" o
            let! range = Json.getOptionalField context "range" o

            let! range =
                match range with
                | None -> Ok None
                | Some r -> rangeOfJson (sprintf "%s.range" context) r |> Result.map Some

            let! description = Json.getOptionalField context "description" o

            let! description =
                match description with
                | None -> Ok None
                | Some d -> Json.asString (sprintf "%s.description" context) d |> Result.map Some

            return
                {
                    Role = role
                    Location =
                        {
                            File = file
                            Range = range
                        }
                    Description = description
                }
        }

    let toJson (p : Provenance) : JsonNode =
        Json.obj
            [
                "primary", originToJson p.Primary
                "related", Json.arr (p.Related |> List.map originToJson)
            ]

    let ofJson (context : string) (node : JsonNode) : Result<Provenance, string> =
        result {
            let! o = Json.asObject context node
            let! primary = Json.getField context "primary" o
            let! primary = originOfJson (sprintf "%s.primary" context) primary
            let! related = Json.getField context "related" o
            let! related = Json.asArray (sprintf "%s.related" context) related

            let! related =
                related
                |> List.ofSeq
                |> ResultList.traverse (originOfJson (sprintf "%s.related" context))

            return
                {
                    Primary = primary
                    Related = related
                }
        }

[<RequireQualifiedAccess>]
module Manifest =

    /// The manifest wire-format version this library reads and writes. Readers reject other
    /// versions loudly rather than guessing.
    [<Literal>]
    let currentVersion : int = 1

    let private tagsToJson (tags : Tag list) : JsonNode =
        Json.arr (tags |> List.map (Tag.toString >> Json.str))

    let private tagsOfJson (context : string) (node : JsonNode) : Result<Tag list, string> =
        result {
            let! a = Json.asArray context node

            return!
                a
                |> List.ofSeq
                |> ResultList.traverse (fun t ->
                    result {
                        let! s = Json.asString context t

                        match Tag.make s with
                        | None -> return! Error (sprintf "%s: invalid tag '%s'" context s)
                        | Some tag -> return tag
                    }
                )
        }

    let private provenanceField (p : Provenance option) : (string * JsonNode) list =
        match p with
        | None -> []
        | Some p -> [ "provenance", ProvenanceJson.toJson p ]

    let private provenanceOfObject (context : string) (o : JsonObject) : Result<Provenance option, string> =
        result {
            let! p = Json.getOptionalField context "provenance" o

            match p with
            | None -> return None
            | Some p ->
                let! p = ProvenanceJson.ofJson (sprintf "%s.provenance" context) p
                return Some p
        }

    let private inputToJson (input : CaseInputReference) : JsonNode =
        match input with
        | CaseInputReference.File path -> Json.obj [ "kind", Json.str "file" ; "path", Json.str path ]

    let private inputOfJson (context : string) (node : JsonNode) : Result<CaseInputReference, string> =
        result {
            let! o = Json.asObject context node
            let! kind = Json.getString context "kind" o

            match kind with
            | "file" ->
                let! path = Json.getString context "path" o
                return CaseInputReference.File path
            | k -> return! Error (sprintf "%s: unknown input kind '%s'" context k)
        }

    let rec private nodeToJson (node : ManifestNode) : JsonNode =
        match node with
        | ManifestNode.Case case ->
            [
                yield "kind", Json.str "case"
                yield "path", Json.str (TestPath.toString case.Path)
                yield "displayName", Json.str (TestName.toString case.DisplayName)
                yield "family", Json.str (FamilyId.toString case.Family)
                yield "input", inputToJson case.Input
                yield "tags", tagsToJson case.Tags
                yield! provenanceField case.Provenance
            ]
            |> Json.obj
        | ManifestNode.Group group ->
            [
                yield "kind", Json.str "group"
                yield "path", Json.str (TestPath.toString group.Path)
                yield "displayName", Json.str (TestName.toString group.DisplayName)
                yield "tags", tagsToJson group.Tags
                yield! provenanceField group.Provenance
                yield "children", Json.arr (group.Children |> List.map nodeToJson)
            ]
            |> Json.obj
        | ManifestNode.Guarded (condition, node) ->
            Json.obj
                [
                    "kind", Json.str "guarded"
                    "condition", ConditionJson.toJson condition
                    "node", nodeToJson node
                ]

    let rec private nodeOfJson (context : string) (node : JsonNode) : Result<ManifestNode, string> =
        result {
            let! o = Json.asObject context node
            let! kind = Json.getString context "kind" o

            match kind with
            | "case" ->
                let! path = Json.getString context "path" o

                let! path =
                    match TestPath.parse path with
                    | None -> Error (sprintf "%s.path: invalid path '%s'" context path)
                    | Some p -> Ok p

                let! displayName = Json.getString context "displayName" o

                let! displayName =
                    match TestName.make displayName with
                    | None -> Error (sprintf "%s.displayName: invalid name" context)
                    | Some n -> Ok n

                let! family = Json.getString context "family" o

                let! family =
                    match FamilyId.make family with
                    | None -> Error (sprintf "%s.family: invalid family id" context)
                    | Some f -> Ok f

                let! input = Json.getField context "input" o
                let! input = inputOfJson (sprintf "%s.input" context) input
                let! tags = Json.getField context "tags" o
                let! tags = tagsOfJson (sprintf "%s.tags" context) tags
                let! provenance = provenanceOfObject context o

                return
                    ManifestNode.Case
                        {
                            Path = path
                            DisplayName = displayName
                            Family = family
                            Input = input
                            Tags = tags
                            Provenance = provenance
                        }
            | "group" ->
                let! path = Json.getString context "path" o

                let! path =
                    match TestPath.parse path with
                    | None -> Error (sprintf "%s.path: invalid path '%s'" context path)
                    | Some p -> Ok p

                let! displayName = Json.getString context "displayName" o

                let! displayName =
                    match TestName.make displayName with
                    | None -> Error (sprintf "%s.displayName: invalid name" context)
                    | Some n -> Ok n

                let! tags = Json.getField context "tags" o
                let! tags = tagsOfJson (sprintf "%s.tags" context) tags
                let! provenance = provenanceOfObject context o
                let! children = Json.getField context "children" o
                let! children = Json.asArray (sprintf "%s.children" context) children

                let! children =
                    children
                    |> List.ofSeq
                    |> List.mapi (fun i c -> (i, c))
                    |> ResultList.traverse (fun (i, c) -> nodeOfJson (sprintf "%s.children[%d]" context i) c)

                return
                    ManifestNode.Group
                        {
                            Path = path
                            DisplayName = displayName
                            Tags = tags
                            Provenance = provenance
                            Children = children
                        }
            | "guarded" ->
                let! condition = Json.getField context "condition" o
                let! condition = ConditionJson.ofJson (sprintf "%s.condition" context) condition
                let! inner = Json.getField context "node" o
                let! inner = nodeOfJson (sprintf "%s.node" context) inner
                return ManifestNode.Guarded (condition, inner)
            | k -> return! Error (sprintf "%s: unknown node kind '%s'" context k)
        }

    let toJsonNode (manifest : Manifest) : JsonNode =
        Json.obj
            [
                "version", Json.num currentVersion
                "nodes", Json.arr (manifest.Nodes |> List.map nodeToJson)
            ]

    let ofJsonNode (node : JsonNode) : Result<Manifest, string> =
        result {
            let! o = Json.asObject "manifest" node
            let! version = Json.getInt "manifest" "version" o

            if version <> currentVersion then
                return! Error (sprintf "manifest: unsupported version %d (expected %d)" version currentVersion)
            else
                let! nodes = Json.getField "manifest" "nodes" o
                let! nodes = Json.asArray "manifest.nodes" nodes

                let! nodes =
                    nodes
                    |> List.ofSeq
                    |> List.mapi (fun i n -> (i, n))
                    |> ResultList.traverse (fun (i, n) -> nodeOfJson (sprintf "manifest.nodes[%d]" i) n)

                return
                    {
                        Nodes = nodes
                    }
        }

    let toJson (manifest : Manifest) : string =
        let options = System.Text.Json.JsonSerializerOptions (WriteIndented = true)
        (toJsonNode manifest).ToJsonString options

    let ofJson (s : string) : Result<Manifest, string> =
        let parsed =
            try
                Ok (JsonNode.Parse s)
            with e ->
                Error (sprintf "manifest: invalid JSON: %s" e.Message)

        match parsed with
        | Error e -> Error e
        | Ok node ->
            if isNull node then
                Error "manifest: JSON document is null"
            else
                ofJsonNode node

    /// Writes the manifest to `path` as indented JSON.
    let save (path : string) (manifest : Manifest) : unit =
        System.IO.File.WriteAllText (path, toJson manifest)

    /// Reads a manifest from `path`.
    let load (path : string) : Result<Manifest, string> =
        if not (System.IO.File.Exists path) then
            Error (sprintf "manifest file not found: %s" path)
        else
            ofJson (System.IO.File.ReadAllText path)
