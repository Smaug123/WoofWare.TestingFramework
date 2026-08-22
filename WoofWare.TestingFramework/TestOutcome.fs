namespace WoofWare.TestingFramework

/// The result of executing one test body. Bodies report failure by returning
/// `TestOutcome.Failed`; the runner additionally converts any exception a body throws into a
/// `Failed` outcome, so assertion libraries that throw still work.
[<RequireQualifiedAccess>]
type TestOutcome =
    | Passed
    | Failed of message : string
    | Skipped of reason : string

/// An executable test body in canonical form: given the run's cancellation token, produce a
/// task for the outcome. Executed only when the test is actually run: never during
/// discovery.
///
/// This is the single representation the engine interprets. Synchronous functions, F#
/// `Async`, and `Task`-returning functions all adapt onto it via the `TestBody` module (and
/// the corresponding `Test.*` combinators), so the authoring style is sugar, not
/// architecture. The token is part of the signature from the start so that cancellation can
/// reach bodies without ever changing this type.
type TestBody = System.Threading.CancellationToken -> System.Threading.Tasks.Task<TestOutcome>

[<RequireQualifiedAccess>]
module TestBody =

    /// A synchronous body: runs entirely on the runner's thread and does not observe
    /// cancellation.
    let ofSync (body : unit -> TestOutcome) : TestBody =
        fun _ -> System.Threading.Tasks.Task.FromResult (body ())

    /// An F# asynchronous body. The computation is started with the run's cancellation
    /// token, so cancelling the run cancels the computation.
    let ofAsync (body : Async<TestOutcome>) : TestBody =
        fun ct -> Async.StartImmediateAsTask (body, cancellationToken = ct)

    /// A task-returning body: the canonical form, named for symmetry.
    let ofTask (body : System.Threading.CancellationToken -> System.Threading.Tasks.Task<TestOutcome>) : TestBody = body

/// The input handed to a file-family handler for one case.
type FileCase =
    {
        /// The matched file's path relative to the manifest root, '/'-separated: the case's
        /// stable input key.
        ProjectRelativePath : string
        /// Absolute path to the file, for reading.
        FullPath : string
    }

/// The single handler for a file-backed family: receives one resolved case input and
/// produces the body that executes it. Running one case never requires enumerating or
/// reading any sibling case. Construct via `FamilyHandlerRegistration.create` (synchronous),
/// `createAsync`, or `createTask`.
type FileFamilyHandler = FileCase -> TestBody
