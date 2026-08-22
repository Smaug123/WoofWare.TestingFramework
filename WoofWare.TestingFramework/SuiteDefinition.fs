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
