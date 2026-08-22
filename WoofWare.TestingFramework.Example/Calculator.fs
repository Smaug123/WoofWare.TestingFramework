namespace WoofWare.TestingFramework.Example

/// The system under test: a calculator for expressions over non-negative integer literals
/// with '+', '-', '*', and parentheses. '*' binds tighter than '+' and '-'; '+' and '-'
/// associate to the left.
[<RequireQualifiedAccess>]
module Calculator =

    [<RequireQualifiedAccess>]
    type private Token =
        | Int of int
        | Plus
        | Minus
        | Star
        | LParen
        | RParen

    let private tokenise (input : string) : Result<Token list, string> =
        let rec go (i : int) (acc : Token list) : Result<Token list, string> =
            if i >= input.Length then
                Ok (List.rev acc)
            else
                match input.[i] with
                | ' '
                | '\t' -> go (i + 1) acc
                | '+' -> go (i + 1) (Token.Plus :: acc)
                | '-' -> go (i + 1) (Token.Minus :: acc)
                | '*' -> go (i + 1) (Token.Star :: acc)
                | '(' -> go (i + 1) (Token.LParen :: acc)
                | ')' -> go (i + 1) (Token.RParen :: acc)
                | c when System.Char.IsDigit c ->
                    let mutable j = i

                    while j < input.Length && System.Char.IsDigit input.[j] do
                        j <- j + 1

                    go j (Token.Int (int (input.Substring (i, j - i))) :: acc)
                | c -> Error (sprintf "unexpected character '%c' at position %d" c i)

        go 0 []

    let rec private parseExpr (tokens : Token list) : Result<int * Token list, string> =
        match parseTerm tokens with
        | Error e -> Error e
        | Ok (first, rest) ->
            let rec go (acc : int) (tokens : Token list) : Result<int * Token list, string> =
                match tokens with
                | Token.Plus :: rest ->
                    match parseTerm rest with
                    | Error e -> Error e
                    | Ok (term, rest) -> go (acc + term) rest
                | Token.Minus :: rest ->
                    match parseTerm rest with
                    | Error e -> Error e
                    | Ok (term, rest) -> go (acc - term) rest
                | tokens -> Ok (acc, tokens)

            go first rest

    and private parseTerm (tokens : Token list) : Result<int * Token list, string> =
        match parseFactor tokens with
        | Error e -> Error e
        | Ok (first, rest) ->
            let rec go (acc : int) (tokens : Token list) : Result<int * Token list, string> =
                match tokens with
                | Token.Star :: rest ->
                    match parseFactor rest with
                    | Error e -> Error e
                    | Ok (factor, rest) -> go (acc * factor) rest
                | tokens -> Ok (acc, tokens)

            go first rest

    and private parseFactor (tokens : Token list) : Result<int * Token list, string> =
        match tokens with
        | Token.Int n :: rest -> Ok (n, rest)
        | Token.LParen :: rest ->
            match parseExpr rest with
            | Error e -> Error e
            | Ok (value, Token.RParen :: rest) -> Ok (value, rest)
            | Ok (_, _) -> Error "expected ')'"
        | _ -> Error "expected an integer or '('"

    /// Evaluates an expression, e.g. `eval "2 + 3 * 4" = Ok 14`.
    let eval (input : string) : Result<int, string> =
        match tokenise input with
        | Error e -> Error e
        | Ok tokens ->
            match parseExpr tokens with
            | Error e -> Error e
            | Ok (value, []) -> Ok value
            | Ok (_, _ :: _) -> Error "trailing tokens after expression"
