namespace WoofWare.TestingFramework

/// A half-open textual range within a file. (Inclusive of the start, exclusive of the end.)
///
/// WoofWare.TestingFramework doesn't have an opinion about the semantics: this is purely for
/// tooling (e.g. to power "jump to the definition of a test").
/// However, MSTest has set the convention of 1-indexed line numbers, and 0-indexed columns
/// measured in UTF-16 code units, so we strongly recommend you use those semantics.
type SourceRange =
    {
        /// Inclusive, 1-indexed.
        StartLine : int
        /// Inclusive, measured in UTF-16 code units, 0-indexed.
        StartColumn : int
        /// 1-indexed; the line containing the (exclusive) end position.
        EndLine : int
        /// Exclusive, measured in UTF-16 code units, 0-indexed.
        EndColumn : int
    }

/// A place in the world a test derives from: a file, optionally narrowed to a range within
/// it.
type SourceLocation =
    {
        /// A consumer such as Rider decides how to resolve this; it's not relevant to the test runner,
        /// and is there purely for tooling (e.g. to power "jump to the definition of this test").
        ///
        /// WoofWare.TestingFramework has no opinion, but a natural choice would be a path relative
        /// to the test .fsproj file's directory.
        File : string
        /// `Range = None` means the whole file is the location - for example,
        /// perhaps this test case was automatically generated from a data file.
        Range : SourceRange option
    }

/// The role a location plays in the derivation of a test.
///
/// The framework derives tests in several different ways, and a source location has
/// somewhat different meaning depending on how the test was derived; and there may
/// be several locations associated with a test (e.g. "the code that interprets arbitrary
/// data files as test input" vs "the data file which is the input to this test").
/// `OriginRole` identifies why this location is relevant to the test.
[<RequireQualifiedAccess>]
type OriginRole =
    /// For a test defined programmatically by parameterising a test over different inputs,
    /// this identifies where the input was specified.
    /// For example, the input data file for a single test in a file-backed test collection.
    /// ("Go to source" on a leaf should probably prefer this, if available.)
    | CaseInput
    /// For a test defined programmatically by parameterising a test over different inputs,
    /// this identifies where the range of the parameters was specified.
    /// For example, the glob specification identifying the input data files for a file-backed test collection.
    | FamilyDeclaration
    /// The code that executes the test (where a breakpoint belongs).
    | TestImplementation
    /// The site at which a generator or template was instantiated.
    /// (No part of the framework yet emits generated tests in this sense; it's intended for the programmatic
    /// construction of tests from some user-defined DSL or source generator.)
    | GeneratorInvocation
    /// The definition of the generator or template which one instantiates at various inputs to produce tests.
    /// (No part of the framework yet emits generated tests in this sense; it's intended for the programmatic
    /// construction of tests from some user-defined DSL or source generator.)
    | GeneratorDefinition

/// A single input to the answer to "why does this test exist?".
///
/// You are expected to interact with this through the `Provenance` type.
type TestOrigin =
    {
        /// Tag describing why this piece of data is relevant to the existence of the test.
        Role : OriginRole
        /// Where this piece of data came from.
        Location : SourceLocation
        /// Human-readable description.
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
