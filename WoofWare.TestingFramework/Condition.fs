namespace WoofWare.TestingFramework

/// The operating-system family a guard can test for.
[<RequireQualifiedAccess>]
type Platform =
    | Linux
    | MacOS
    | Windows
    /// Any platform not covered above, identified by name. Two `Other` values are the same
    /// platform iff the names are equal (ordinal).
    | Other of name : string

/// A guard predicate, represented as data so that guarded subtrees remain statically visible:
/// a tool can display a guarded subtree without evaluating the guard, and the runner reports
/// unmet guards as skips rather than silently dropping topology.
///
/// Evaluation is pure: `Condition.eval` consumes an explicit `ConditionEnvironment` snapshot,
/// so what a condition means is a function of the condition and the snapshot alone.
[<RequireQualifiedAccess>]
type Condition =
    /// True iff the named environment variable is set (to anything, including "").
    | EnvironmentVariableSet of name : string
    /// True iff the named environment variable is set and equal (ordinal) to `value`.
    | EnvironmentVariableEquals of name : string * value : string
    | OnPlatform of Platform
    | Not of Condition
    | And of Condition * Condition
    | Or of Condition * Condition

/// A snapshot of the parts of the world that conditions may consult.
type ConditionEnvironment =
    {
        Platform : Platform
        EnvironmentVariables : Map<string, string>
    }

[<RequireQualifiedAccess>]
module ConditionEnvironment =

    /// Captures the current process's platform and environment variables. This is the only
    /// effectful entry point; everything downstream of it is pure.
    let capture () : ConditionEnvironment =
        let platform : Platform =
            if
                System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform
                    System.Runtime.InteropServices.OSPlatform.Linux
            then
                Platform.Linux
            elif
                System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform
                    System.Runtime.InteropServices.OSPlatform.OSX
            then
                Platform.MacOS
            elif
                System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform
                    System.Runtime.InteropServices.OSPlatform.Windows
            then
                Platform.Windows
            else
                Platform.Other System.Runtime.InteropServices.RuntimeInformation.OSDescription

        let vars =
            System.Environment.GetEnvironmentVariables ()
            |> Seq.cast<System.Collections.DictionaryEntry>
            |> Seq.choose (fun entry ->
                match entry.Key, entry.Value with
                | (:? string as k), (:? string as v) -> Some (k, v)
                | _, _ -> None
            )
            |> Map.ofSeq

        {
            Platform = platform
            EnvironmentVariables = vars
        }

[<RequireQualifiedAccess>]
module Platform =
    let describe (p : Platform) : string =
        match p with
        | Platform.Linux -> "linux"
        | Platform.MacOS -> "macos"
        | Platform.Windows -> "windows"
        | Platform.Other name -> sprintf "other(%s)" name

[<RequireQualifiedAccess>]
module Condition =

    let rec eval (env : ConditionEnvironment) (c : Condition) : bool =
        match c with
        | Condition.EnvironmentVariableSet name -> Map.containsKey name env.EnvironmentVariables
        | Condition.EnvironmentVariableEquals (name, value) ->
            match Map.tryFind name env.EnvironmentVariables with
            | None -> false
            | Some v -> System.String.Equals (v, value, System.StringComparison.Ordinal)
        | Condition.OnPlatform p -> p = env.Platform
        | Condition.Not c -> not (eval env c)
        | Condition.And (a, b) -> eval env a && eval env b
        | Condition.Or (a, b) -> eval env a || eval env b

    /// A human-readable rendering, used in skip reasons and listings.
    let rec describe (c : Condition) : string =
        match c with
        | Condition.EnvironmentVariableSet name -> sprintf "env %s is set" name
        | Condition.EnvironmentVariableEquals (name, value) -> sprintf "env %s = %s" name value
        | Condition.OnPlatform p -> sprintf "platform is %s" (Platform.describe p)
        | Condition.Not c -> sprintf "not (%s)" (describe c)
        | Condition.And (a, b) -> sprintf "(%s) and (%s)" (describe a) (describe b)
        | Condition.Or (a, b) -> sprintf "(%s) or (%s)" (describe a) (describe b)
