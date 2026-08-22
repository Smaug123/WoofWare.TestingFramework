namespace WoofWare.TestingFramework

open System.Text.Json.Nodes

type internal ResultBuilder () =
    member _.Bind (x : Result<'a, 'e>, f : 'a -> Result<'b, 'e>) : Result<'b, 'e> = Result.bind f x
    member _.Return (x : 'a) : Result<'a, 'e> = Ok x
    member _.ReturnFrom (x : Result<'a, 'e>) : Result<'a, 'e> = x
    member _.Zero () : Result<unit, 'e> = Ok ()

[<AutoOpen>]
module internal ResultBuilderInstance =
    let result : ResultBuilder = ResultBuilder ()

[<RequireQualifiedAccess>]
module internal ResultList =
    /// Applies `f` to each element, succeeding with all results iff every application
    /// succeeds; otherwise fails with the first error.
    let traverse (f : 'a -> Result<'b, 'e>) (xs : 'a list) : Result<'b list, 'e> =
        (Ok [], xs)
        ||> List.fold (fun acc x ->
            match acc with
            | Error e -> Error e
            | Ok acc ->
                match f x with
                | Error e -> Error e
                | Ok b -> Ok (b :: acc)
        )
        |> Result.map List.rev

/// Explicit JSON access helpers over System.Text.Json.Nodes, all returning Result with a
/// context path in the error message. We serialize by hand rather than by reflection so that
/// the wire format is an explicit, stable contract.
[<RequireQualifiedAccess>]
module internal Json =

    let asObject (context : string) (node : JsonNode) : Result<JsonObject, string> =
        match node with
        | :? JsonObject as o -> Ok o
        | _ -> Error $"%s{context}: expected an object"

    let asArray (context : string) (node : JsonNode) : Result<JsonArray, string> =
        match node with
        | :? JsonArray as a -> Ok a
        | _ -> Error $"%s{context}: expected an array"

    let asString (context : string) (node : JsonNode) : Result<string, string> =
        match node with
        | :? JsonValue as v ->
            match v.TryGetValue<string> () with
            | true, s -> Ok s
            | false, _ -> Error $"%s{context}: expected a string"
        | _ -> Error $"%s{context}: expected a string"

    let asInt (context : string) (node : JsonNode) : Result<int, string> =
        match node with
        | :? JsonValue as v ->
            match v.TryGetValue<int> () with
            | true, i -> Ok i
            | false, _ -> Error $"%s{context}: expected an integer"
        | _ -> Error $"%s{context}: expected an integer"

    let getField (context : string) (name : string) (o : JsonObject) : Result<JsonNode, string> =
        match o.TryGetPropertyValue name with
        | true, node when not (isNull node) -> Ok node
        | _, _ -> Error $"%s{context}: missing field '%s{name}'"

    /// Ok None if the field is absent or null.
    let getOptionalField (_context : string) (name : string) (o : JsonObject) : Result<JsonNode option, string> =
        match o.TryGetPropertyValue name with
        | true, node when not (isNull node) -> Ok (Some node)
        | _, _ -> Ok None

    let getString (context : string) (name : string) (o : JsonObject) : Result<string, string> =
        getField context name o |> Result.bind (asString $"%s{context}.%s{name}")

    let getInt (context : string) (name : string) (o : JsonObject) : Result<int, string> =
        getField context name o |> Result.bind (asInt $"%s{context}.%s{name}")

    let str (s : string) : JsonNode = JsonValue.Create s :> JsonNode

    let num (i : int) : JsonNode = JsonValue.Create i :> JsonNode

    let arr (nodes : JsonNode list) : JsonNode =
        let a = JsonArray ()

        for n in nodes do
            a.Add n

        a :> JsonNode

    let obj (fields : (string * JsonNode) list) : JsonNode =
        let o = JsonObject ()

        for name, value in fields do
            o.Add (name, value)

        o :> JsonNode
