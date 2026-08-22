namespace WoofWare.TestingFramework

/// Registers the handler for one family. Handlers are registered independently of topology:
/// a single handler may serve several file-family declarations and any externally supplied
/// manifest that references its family. Binding checks that no family is registered twice
/// and that every declared or referenced family has a handler.
type FamilyHandlerRegistration =
    {
        Family : FamilyId
        Handler : FileFamilyHandler
        /// Where the handler is implemented, if known. Recorded as a
        /// `TestImplementation` origin on every case the handler serves, so "go to
        /// implementation" is addressable separately from the case's input file and its
        /// declaration.
        HandlerLocation : SourceLocation option
    }

[<RequireQualifiedAccess>]
module FamilyHandlerRegistration =
    /// Registers a synchronous handler.
    let create (family : FamilyId) (handler : FileCase -> TestOutcome) : FamilyHandlerRegistration =
        {
            Family = family
            Handler = fun case -> TestBody.ofSync (fun () -> handler case)
            HandlerLocation = None
        }

    /// Registers a handler whose body is an F# asynchronous computation, started with the
    /// run's cancellation token.
    let createAsync (family : FamilyId) (handler : FileCase -> Async<TestOutcome>) : FamilyHandlerRegistration =
        {
            Family = family
            Handler = fun case -> TestBody.ofAsync (handler case)
            HandlerLocation = None
        }

    /// Registers a task-returning handler: the canonical `FileFamilyHandler` form.
    let createTask (family : FamilyId) (handler : FileFamilyHandler) : FamilyHandlerRegistration =
        {
            Family = family
            Handler = handler
            HandlerLocation = None
        }

/// Everything a test assembly declares: code-declared (build-static) topology, the family
/// handler registry, plus file-family declarations whose case topology is project-static —
/// derivable from the declarations and a directory listing, with no need to load or run
/// this assembly.
type TestSuiteDefinition =
    {
        Tree : TestTree list
        /// The family-handler registry, independent of topology.
        Handlers : FamilyHandlerRegistration list
        /// Project-static declarations, expanded by generation (or `--write-manifest`).
        FileFamilies : FileFamilyDeclaration list
    }

[<RequireQualifiedAccess>]
module TestSuiteDefinition =
    let empty : TestSuiteDefinition =
        {
            Tree = []
            Handlers = []
            FileFamilies = []
        }

/// A manifest paired with the directory its relative file inputs resolve against.
type LoadedManifest =
    {
        Manifest : Manifest
        /// Absolute or process-relative directory; `CaseInputReference.File` paths are
        /// resolved against it.
        Root : string
    }

[<RequireQualifiedAccess>]
module LoadedManifest =
    /// Loads the manifests at `paths`, resolving each against `root` (or, when `root` is
    /// None, against the manifest's own directory). When `paths` is empty, the suite's
    /// file-family declarations are expanded against `root` (default ".") instead, so a
    /// consumer with no pre-generated manifest still sees its project-static topology.
    /// Reports every failure, not just the first.
    let load
        (root : string option)
        (paths : string list)
        (definition : TestSuiteDefinition)
        : Result<LoadedManifest list, string list>
        =
        match paths with
        | [] ->
            let root = root |> Option.defaultValue "."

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
                        match root with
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
