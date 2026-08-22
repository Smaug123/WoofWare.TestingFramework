namespace WoofWare.TestingFramework

/// A half-open textual range within a file, 1-based lines and columns.
type SourceRange =
    {
        StartLine : int
        StartColumn : int
        EndLine : int
        EndColumn : int
    }

/// A place in the world a test derives from: a file, optionally narrowed to a range within
/// it. `Range = None` means the whole file is the location (the natural span for a
/// file-per-test case).
type SourceLocation =
    {
        /// Project-relative where possible; the consumer decides how to resolve it.
        File : string
        Range : SourceRange option
    }

/// The role a location plays in the derivation of a test. A generated test is defined by a
/// derivation, not by any single location; roles distinguish the participants.
[<RequireQualifiedAccess>]
type OriginRole =
    /// The data that distinguishes this test from its siblings (e.g. the input file of a
    /// file-backed test). "Go to source" on a leaf should prefer this.
    | CaseInput
    /// The declaration that brought the family of tests into existence (e.g. a glob
    /// declaration).
    | FamilyDeclaration
    /// The code that executes the test (where a breakpoint belongs).
    | TestImplementation
    /// The site at which a generator or template was instantiated.
    | GeneratorInvocation
    /// The definition of the generator or template itself.
    | GeneratorDefinition

/// One participant in the derivation of a test.
type TestOrigin =
    {
        Role : OriginRole
        Location : SourceLocation
        Description : string option
    }

/// The full derivation of a test node: the primary origin (the default navigation target)
/// plus any related origins.
type Provenance =
    {
        Primary : TestOrigin
        Related : TestOrigin list
    }

[<RequireQualifiedAccess>]
module Provenance =
    let ofPrimary (origin : TestOrigin) : Provenance =
        {
            Primary = origin
            Related = []
        }
