namespace WoofWare.TestingFramework.Tests

open FsCheck
open FsCheck.FSharp
open FsUnitTyped
open NUnit.Framework
open WoofWare.TestingFramework

[<TestFixture>]
[<Parallelizable(ParallelScope.All)>]
module TestCondition =

    let private propertyConfig : Config = Config.QuickThrowOnFailure.WithMaxTest 1000

    let private withEnv : Gen<Condition * ConditionEnvironment> =
        gen {
            let! c = Generators.condition
            let! env = Generators.conditionEnvironment
            return c, env
        }

    [<Test>]
    let ``Not is logical negation`` () : unit =
        let property (c : Condition, env : ConditionEnvironment) : unit =
            Condition.eval env (Condition.Not c) |> shouldEqual (not (Condition.eval env c))

        Check.One (propertyConfig, Prop.forAll (Arb.fromGen withEnv) property)

    [<Test>]
    let ``And and Or are logical conjunction and disjunction`` () : unit =
        let property (a : Condition, b : Condition, env : ConditionEnvironment) : unit =
            Condition.eval env (Condition.And (a, b))
            |> shouldEqual (Condition.eval env a && Condition.eval env b)

            Condition.eval env (Condition.Or (a, b))
            |> shouldEqual (Condition.eval env a || Condition.eval env b)

        let arb =
            Arb.fromGen (
                gen {
                    let! a = Generators.condition
                    let! b = Generators.condition
                    let! env = Generators.conditionEnvironment
                    return a, b, env
                }
            )

        Check.One (propertyConfig, Prop.forAll arb property)

    [<Test>]
    let ``environment-variable leaves consult exactly the snapshot`` () : unit =
        let property (name : string, value : string, env : ConditionEnvironment) : unit =
            Condition.eval env (Condition.EnvironmentVariableSet name)
            |> shouldEqual (Map.containsKey name env.EnvironmentVariables)

            Condition.eval env (Condition.EnvironmentVariableEquals (name, value))
            |> shouldEqual (Map.tryFind name env.EnvironmentVariables = Some value)

        let arb =
            Arb.fromGen (
                gen {
                    let! name = Generators.nameSegmentString
                    let! value = Generators.nameSegmentString
                    let! env = Generators.conditionEnvironment
                    return name, value, env
                }
            )

        Check.One (propertyConfig, Prop.forAll arb property)

    [<Test>]
    let ``OnPlatform is platform equality`` () : unit =
        let property (p : Platform, env : ConditionEnvironment) : unit =
            Condition.eval env (Condition.OnPlatform p) |> shouldEqual (p = env.Platform)

        let arb =
            Arb.fromGen (
                gen {
                    let! p = Generators.platform
                    let! env = Generators.conditionEnvironment
                    return p, env
                }
            )

        Check.One (propertyConfig, Prop.forAll arb property)

    [<Test>]
    let ``capture reflects the process environment`` () : unit =
        let env = ConditionEnvironment.capture ()
        // PATH is set in any environment this test runs in.
        Condition.eval env (Condition.EnvironmentVariableSet "PATH") |> shouldEqual true

        Condition.eval env (Condition.EnvironmentVariableSet "WOOFWARE_SURELY_NOT_SET_9Z")
        |> shouldEqual false
