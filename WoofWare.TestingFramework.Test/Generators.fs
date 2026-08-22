namespace WoofWare.TestingFramework.Tests

open FsCheck.FSharp
open FsCheck
open WoofWare.TestingFramework

/// FsCheck generators for the framework's core types. Alphabets are deliberately tiny and
/// include the escaping-relevant characters ('/', '%', '2', '5', 'F') so that collisions and
/// tricky encodings are actually exercised.
[<RequireQualifiedAccess>]
module Generators =

    let private stringOf (alphabet : char list) (minLength : int) (maxLength : int) : Gen<string> =
        gen {
            let! n = Gen.choose (minLength, maxLength)
            let! chars = Gen.listOfLength n (Gen.elements alphabet)
            return System.String (Array.ofList chars)
        }

    /// Non-empty strings over an alphabet stressing segment escaping.
    let segmentString : Gen<string> =
        stringOf [ 'a' ; 'b' ; '/' ; '%' ; '2' ; '5' ; 'F' ; '.' ; ' ' ] 1 6

    let segment : Gen<Segment> =
        segmentString
        |> Gen.map (fun s ->
            match Segment.make s with
            | Some s -> s
            | None -> failwith "generator invariant: segment strings are non-empty"
        )

    /// A segment which is also a valid (trimmed, non-whitespace) test name, as produced by
    /// the code-declaration combinators.
    let nameSegmentString : Gen<string> =
        stringOf [ 'a' ; 'b' ; 'c' ; 'd' ; 'e' ; 'f' ; 'g' ; 'h' ] 1 4

    let testPath : Gen<TestPath> =
        gen {
            let! n = Gen.choose (1, 3)
            let! segments = Gen.listOfLength n segment

            match TestPath.ofSegments segments with
            | Some p -> return p
            | None -> return failwith "generator invariant: non-empty segment list"
        }

    let testId : Gen<TestId> = testPath |> Gen.map TestId.ofPath

    let testName : Gen<TestName> =
        nameSegmentString
        |> Gen.map (fun s ->
            match TestName.make s with
            | Some n -> n
            | None -> failwith "generator invariant: letters are not whitespace"
        )

    let tag : Gen<Tag> =
        nameSegmentString
        |> Gen.map (fun s ->
            match Tag.make s with
            | Some t -> t
            | None -> failwith "generator invariant: letters are not whitespace"
        )

    let familyId : Gen<FamilyId> =
        nameSegmentString
        |> Gen.map (fun s ->
            match FamilyId.make s with
            | Some f -> f
            | None -> failwith "generator invariant: letters are not whitespace"
        )

    let platform : Gen<Platform> =
        Gen.oneof
            [
                Gen.constant Platform.Linux
                Gen.constant Platform.MacOS
                Gen.constant Platform.Windows
                nameSegmentString |> Gen.map Platform.Other
            ]

    let rec private conditionSized (size : int) : Gen<Condition> =
        let leaves =
            [
                nameSegmentString |> Gen.map Condition.EnvironmentVariableSet
                gen {
                    let! name = nameSegmentString
                    let! value = nameSegmentString
                    return Condition.EnvironmentVariableEquals (name, value)
                }
                platform |> Gen.map Condition.OnPlatform
            ]

        if size <= 0 then
            Gen.oneof leaves
        else
            let sub = conditionSized (size / 2)

            Gen.oneof
                [
                    yield! leaves
                    yield sub |> Gen.map Condition.Not
                    yield
                        gen {
                            let! a = sub
                            let! b = sub
                            return Condition.And (a, b)
                        }
                    yield
                        gen {
                            let! a = sub
                            let! b = sub
                            return Condition.Or (a, b)
                        }
                ]

    let condition : Gen<Condition> = Gen.sized conditionSized

    let conditionEnvironment : Gen<ConditionEnvironment> =
        gen {
            let! platform = platform
            let! n = Gen.choose (0, 4)

            let! vars =
                Gen.listOfLength
                    n
                    (gen {
                        let! name = nameSegmentString
                        let! value = nameSegmentString
                        return name, value
                    })

            return
                {
                    Platform = platform
                    EnvironmentVariables = Map.ofList vars
                }
        }

    let private sourceRange : Gen<SourceRange> =
        gen {
            let! startLine = Gen.choose (1, 100)
            let! startColumn = Gen.choose (1, 100)
            let! endLine = Gen.choose (1, 100)
            let! endColumn = Gen.choose (1, 100)

            return
                {
                    StartLine = startLine
                    StartColumn = startColumn
                    EndLine = endLine
                    EndColumn = endColumn
                }
        }

    let private originRole : Gen<OriginRole> =
        Gen.elements
            [
                OriginRole.CaseInput
                OriginRole.FamilyDeclaration
                OriginRole.TestImplementation
                OriginRole.GeneratorInvocation
                OriginRole.GeneratorDefinition
            ]

    let testOrigin : Gen<TestOrigin> =
        gen {
            let! role = originRole
            let! file = stringOf [ 'a' ; 'b' ; '/' ; '.' ] 1 8
            let! range = Gen.optionOf sourceRange
            let! description = Gen.optionOf nameSegmentString

            return
                {
                    Role = role
                    Location =
                        {
                            File = file
                            Range = range
                        }
                    Description = description
                }
        }

    let provenance : Gen<Provenance> =
        gen {
            let! primary = testOrigin
            let! n = Gen.choose (0, 2)
            let! related = Gen.listOfLength n testOrigin

            return
                {
                    Primary = primary
                    Related = related
                }
        }

    let private manifestCase : Gen<ManifestCase> =
        gen {
            let! path = testPath
            let! displayName = testName
            let! family = familyId
            let! inputPath = stringOf [ 'a' ; 'b' ; '/' ; '.' ] 1 8
            let! n = Gen.choose (0, 2)
            let! tags = Gen.listOfLength n tag
            let! provenance = Gen.optionOf provenance

            return
                {
                    Path = path
                    DisplayName = displayName
                    Family = family
                    Input = CaseInputReference.File inputPath
                    Tags = tags
                    Provenance = provenance
                }
        }

    let rec private manifestNodeSized (size : int) : Gen<ManifestNode> =
        if size <= 0 then
            manifestCase |> Gen.map ManifestNode.Case
        else
            Gen.frequency
                [
                    3, manifestCase |> Gen.map ManifestNode.Case
                    2,
                    gen {
                        let! path = testPath
                        let! displayName = testName
                        let! n = Gen.choose (0, 2)
                        let! tags = Gen.listOfLength n tag
                        let! provenance = Gen.optionOf provenance
                        let! childCount = Gen.choose (0, 3)
                        let! children = Gen.listOfLength childCount (manifestNodeSized (size / 2))

                        return
                            ManifestNode.Group
                                {
                                    Path = path
                                    DisplayName = displayName
                                    Tags = tags
                                    Provenance = provenance
                                    Children = children
                                }
                    }
                    1,
                    gen {
                        let! condition = Gen.resize 3 condition
                        let! inner = manifestNodeSized (size / 2)
                        return ManifestNode.Guarded (condition, inner)
                    }
                ]

    let manifest : Gen<Manifest> =
        gen {
            let! n = Gen.choose (0, 3)
            let! nodes = Gen.listOfLength n (Gen.sized manifestNodeSized |> Gen.resize 6)

            return
                {
                    Nodes = nodes
                }
        }
