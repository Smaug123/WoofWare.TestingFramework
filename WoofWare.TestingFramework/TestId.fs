namespace WoofWare.TestingFramework

/// One component of a test address. Construct with `Segment.make`, which is the only way to
/// obtain one; a `Segment` is therefore proof that the component is non-empty.
///
/// A segment is an exact string: no trimming or normalisation is performed, because segments
/// are addresses and two addresses differing only in whitespace are different addresses.
[<Struct>]
type Segment =
    private
        {
            Segment : string
        }

[<RequireQualifiedAccess>]
module Segment =

    /// Returns None if `s` is null or empty. Any non-empty string is a valid segment,
    /// including strings containing '/' and '%' (these are escaped in the rendered form of a
    /// path).
    let make (s : string) : Segment option =
        if System.String.IsNullOrEmpty s then
            None
        else
            Some
                {
                    Segment = s
                }

    let toString (s : Segment) : string = s.Segment

    /// Renders a segment for inclusion in a path string: '%' becomes "%25" and '/' becomes
    /// "%2F", so that the rendered segment never contains a literal '/'.
    let internal escape (s : Segment) : string =
        let sb = System.Text.StringBuilder ()

        for c in s.Segment do
            match c with
            | '%' -> sb.Append "%25" |> ignore
            | '/' -> sb.Append "%2F" |> ignore
            | c -> sb.Append c |> ignore

        sb.ToString ()

    /// Inverse of `escape`. Strict: the input must be non-empty, must contain no literal '/',
    /// and every '%' must begin exactly "%25" or "%2F" (upper-case). Returns None otherwise,
    /// so that every segment has exactly one rendered form.
    let internal unescape (s : string) : Segment option =
        if System.String.IsNullOrEmpty s then
            None
        else

        let sb = System.Text.StringBuilder ()
        let mutable i = 0
        let mutable ok = true

        while ok && i < s.Length do
            match s.[i] with
            | '/' -> ok <- false
            | '%' ->
                if i + 2 < s.Length then
                    match s.[i + 1], s.[i + 2] with
                    | '2', '5' ->
                        sb.Append '%' |> ignore
                        i <- i + 2
                    | '2', 'F' ->
                        sb.Append '/' |> ignore
                        i <- i + 2
                    | _, _ -> ok <- false
                else
                    ok <- false
            | c -> sb.Append c |> ignore

            i <- i + 1

        if ok then make (sb.ToString ()) else None

/// A non-empty sequence of segments, used both for paths relative to some containing node
/// and (wrapped in `TestId`) for absolute test addresses.
///
/// The rendered form joins escaped segments with '/'; `TestPath.parse` inverts
/// `TestPath.toString` exactly.
type TestPath =
    private
        {
            Segments : Segment list
        }

[<RequireQualifiedAccess>]
module TestPath =

    /// Returns None if the list is empty.
    let ofSegments (segments : Segment list) : TestPath option =
        match segments with
        | [] -> None
        | _ ->
            Some
                {
                    Segments = segments
                }

    let singleton (s : Segment) : TestPath =
        {
            Segments = [ s ]
        }

    let segments (p : TestPath) : Segment list = p.Segments

    let append (a : TestPath) (b : TestPath) : TestPath =
        {
            Segments = a.Segments @ b.Segments
        }

    let toString (p : TestPath) : string =
        p.Segments |> List.map Segment.escape |> String.concat "/"

    /// Exact inverse of `toString`: returns None on the empty string, on empty components,
    /// and on any component that is not a canonically escaped segment.
    let parse (s : string) : TestPath option =
        if isNull s then
            None
        else
            s.Split '/'
            |> Seq.map Segment.unescape
            |> Seq.fold
                (fun acc seg ->
                    match acc, seg with
                    | Some acc, Some seg -> Some (seg :: acc)
                    | _, _ -> None
                )
                (Some [])
            |> Option.bind (List.rev >> ofSegments)

/// The absolute address of a node in a test plan: the path from the root of the plan to the
/// node. Distinct from `TestPath` (a relative path) so that the two cannot be confused.
///
/// Test identity is stable: it is derived from declared names and canonical relative paths,
/// never from array position or display names.
type TestId =
    private
        {
            Path : TestPath
        }

[<RequireQualifiedAccess>]
module TestId =

    /// The address of a root-level node reached by `p` from the plan root.
    let ofPath (p : TestPath) : TestId =
        {
            Path = p
        }

    let path (id : TestId) : TestPath = id.Path

    let segments (id : TestId) : Segment list = TestPath.segments id.Path

    /// The address of the node reached by following `p` from the node addressed by `id`.
    let child (id : TestId) (p : TestPath) : TestId =
        {
            Path = TestPath.append id.Path p
        }

    let toString (id : TestId) : string = TestPath.toString id.Path

    let parse (s : string) : TestId option = TestPath.parse s |> Option.map ofPath

    /// True iff `descendant` is `ancestor` itself or lies in the subtree rooted at
    /// `ancestor`.
    let isAncestorOrSelf (ancestor : TestId) (descendant : TestId) : bool =
        let rec go (a : Segment list) (d : Segment list) : bool =
            match a, d with
            | [], _ -> true
            | _, [] -> false
            | a1 :: arest, d1 :: drest -> a1 = d1 && go arest drest

        go (segments ancestor) (segments descendant)

    /// If `descendant` lies strictly below `ancestor`, the path from `ancestor` down to
    /// `descendant`; otherwise None.
    let relativeTo (ancestor : TestId) (descendant : TestId) : TestPath option =
        let rec go (a : Segment list) (d : Segment list) : TestPath option =
            match a, d with
            | [], rest -> TestPath.ofSegments rest
            | _, [] -> None
            | a1 :: arest, d1 :: drest -> if a1 = d1 then go arest drest else None

        go (segments ancestor) (segments descendant)
