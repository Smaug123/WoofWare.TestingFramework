namespace WoofWare.TestingFramework

/// A piece of one glob component.
[<RequireQualifiedAccess>]
type GlobPart =
    | Literal of string
    /// Represented by '?'
    | AnyChar
    /// Represented by '*' (does not match the '/' character, which exclusively separates components)
    | AnyRun

/// One '/'-separated component of a glob pattern.
[<RequireQualifiedAccess>]
type GlobComponent =
    | Parts of GlobPart list
    /// The component "**": matches zero or more whole path components.
    | AnyDirectories

/// A reason why we were unable to parse a string as a glob or a component of a glob.
[<RequireQualifiedAccess>]
type GlobParseError =
    | WasEmpty
    /// The '%' sign is reserved for a future MSBuild-like escaping character.
    | ContainsPercent of original : string
    | ContainsEmptyComponent of original : string
    /// A double star may only be an *entire* component; a *part* of a component which
    /// contains a double star is rejected.
    | ContainsDoubleStar of globComponent : string

[<RequireQualifiedAccess>]
module GlobParseError =
    let describe (g : GlobParseError) : string =
        match g with
        | GlobParseError.WasEmpty -> "glob pattern may not be empty"
        | GlobParseError.ContainsPercent s ->
            $"glob pattern '%s{s}' contains '%%', which is reserved for a future escaping syntax"
        | GlobParseError.ContainsEmptyComponent s -> $"glob pattern '%s{s}' contains an empty component"
        | GlobParseError.ContainsDoubleStar s -> $"'**' may only be a whole path component, but got component '%s{s}'"

/// A glob over '/'-separated relative paths. Construct with `GlobPattern.parse`.
///
/// Grammar: components are separated by '/'; a component that is exactly "**" matches zero or
/// more path components; within any other component, '*' matches any run of non-'/'
/// characters and '?' matches exactly one non-'/' character. Matching is ordinal and
/// case-sensitive. "**" may not appear inside a component ("a**" is rejected). The '%'
/// character is reserved for a future escaping syntax and is rejected wherever it appears.
type GlobPattern =
    private
        {
            Components : GlobComponent list
        }

[<RequireQualifiedAccess>]
module GlobPattern =

    let components (p : GlobPattern) : GlobComponent list = p.Components

    let internal ofComponents (components : GlobComponent list) : GlobPattern option =
        match components with
        | [] -> None
        | _ ->
            Some
                {
                    Components = components
                }

    let private parseComponent (s : string) : Result<GlobComponent, GlobParseError> =
        if s = "**" then
            Ok GlobComponent.AnyDirectories
        elif s.Contains "**" then
            Error (GlobParseError.ContainsDoubleStar s)
        else
            let parts = ResizeArray<GlobPart> ()
            let literal = System.Text.StringBuilder ()

            let flush () =
                if literal.Length > 0 then
                    parts.Add (GlobPart.Literal (literal.ToString ()))
                    literal.Clear () |> ignore

            for c in s do
                match c with
                | '*' ->
                    flush ()
                    parts.Add GlobPart.AnyRun
                | '?' ->
                    flush ()
                    parts.Add GlobPart.AnyChar
                | c -> literal.Append c |> ignore

            flush ()
            Ok (GlobComponent.Parts (List.ofSeq parts))

    /// Parses a pattern such as "Cases/**/*.json". Empty patterns, leading or trailing '/',
    /// and empty components are rejected.
    let parse (s : string) : Result<GlobPattern, GlobParseError> =
        if System.String.IsNullOrEmpty s then
            Error GlobParseError.WasEmpty
        elif s.Contains '%' then
            // Reserved so that a future %XX escaping syntax (matching the Segment encoding
            // and MSBuild's value escaping) cannot change the meaning of any pattern that
            // parses today.
            Error (GlobParseError.ContainsPercent s)
        else
            let components = s.Split '/'

            if components |> Array.exists System.String.IsNullOrEmpty then
                Error (GlobParseError.ContainsEmptyComponent s)
            else
                (Ok [], components)
                ||> Array.fold (fun acc c ->
                    match acc with
                    | Error e -> Error e
                    | Ok acc ->
                        match parseComponent c with
                        | Error e -> Error e
                        | Ok parsed -> Ok (parsed :: acc)
                )
                |> Result.map (fun acc ->
                    {
                        Components = List.rev acc
                    }
                )

    let private renderPart (p : GlobPart) : string =
        match p with
        | GlobPart.Literal s -> s
        | GlobPart.AnyChar -> "?"
        | GlobPart.AnyRun -> "*"

    /// Round-trip representation of this glob.
    let toString (p : GlobPattern) : string =
        p.Components
        |> List.map (fun c ->
            match c with
            | GlobComponent.AnyDirectories -> "**"
            | GlobComponent.Parts parts -> parts |> List.map renderPart |> String.concat ""
        )
        |> String.concat "/"

    /// Matches one path component against the parts of one non-"**" pattern component, by
    /// dynamic programming over (part index, character index) so that matching stays
    /// polynomial even for adversarial patterns.
    let private matchComponent (parts : GlobPart[]) (s : string) : bool =
        let partCount = parts.Length
        let n = s.Length
        // matches.[i, j] = "parts i.. match s j..".
        let matches = Array2D.create (partCount + 1) (n + 1) false
        matches.[partCount, n] <- true

        for i = partCount - 1 downto 0 do
            for j = n downto 0 do
                matches.[i, j] <-
                    match parts.[i] with
                    | GlobPart.Literal lit ->
                        j + lit.Length <= n
                        && System.String.CompareOrdinal (s, j, lit, 0, lit.Length) = 0
                        && matches.[i + 1, j + lit.Length]
                    | GlobPart.AnyChar -> j < n && matches.[i + 1, j + 1]
                    | GlobPart.AnyRun ->
                        let mutable k = j
                        let mutable found = false

                        while not found && k <= n do
                            if matches.[i + 1, k] then found <- true else k <- k + 1

                        found

        matches.[0, 0]

    /// Whether the '/'-separated relative path `path` matches the pattern. The path is taken
    /// literally: no normalisation is applied. Dynamic programming over (component index,
    /// path-component index) keeps matching polynomial in the pattern and path sizes, even
    /// for patterns with many "**" components.
    let isMatch (pattern : GlobPattern) (path : string) : bool =
        let components =
            pattern.Components
            |> List.map (fun c ->
                match c with
                | GlobComponent.AnyDirectories -> None
                | GlobComponent.Parts parts -> Some (Array.ofList parts)
            )
            |> Array.ofList

        let pathParts = path.Split '/'
        let componentCount = components.Length
        let partCount = pathParts.Length
        // matches.[i, j] = "components i.. match pathParts j..".
        let matches = Array2D.create (componentCount + 1) (partCount + 1) false
        matches.[componentCount, partCount] <- true

        for i = componentCount - 1 downto 0 do
            for j = partCount downto 0 do
                matches.[i, j] <-
                    match components.[i] with
                    // "**": match zero components here, or consume one and stay on "**".
                    | None -> matches.[i + 1, j] || (j < partCount && matches.[i, j + 1])
                    | Some parts -> j < partCount && matchComponent parts pathParts.[j] && matches.[i + 1, j + 1]

        matches.[0, 0]

    /// The leading fully-literal *directory* components of the pattern: literal components
    /// with no wildcards, stopping at the first wildcard-bearing component and never
    /// including the pattern's final component. Every matching path starts with these
    /// components; generation strips them when deriving test addresses.
    let staticDirectoryPrefix (pattern : GlobPattern) : string list =
        let rec go (components : GlobComponent list) : string list =
            match components with
            | []
            | [ _ ] -> []
            | c :: rest ->
                match c with
                | GlobComponent.AnyDirectories -> []
                | GlobComponent.Parts [ GlobPart.Literal lit ] -> lit :: go rest
                | GlobComponent.Parts _ -> []

        go pattern.Components
