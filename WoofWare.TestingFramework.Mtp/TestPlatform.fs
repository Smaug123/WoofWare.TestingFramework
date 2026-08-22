namespace WoofWare.TestingFramework.Mtp

open System
open System.Threading.Tasks
open Microsoft.Testing.Platform.Builder
open Microsoft.Testing.Platform.Capabilities.TestFramework
open Microsoft.Testing.Platform.CommandLine
open Microsoft.Testing.Platform.Extensions.CommandLine
open Microsoft.Testing.Platform.Extensions.TestFramework
open Microsoft.Testing.Platform.MSBuild
open WoofWare.TestingFramework

/// Microsoft.Testing.Platform entry point for a test executable.
[<RequireQualifiedAccess>]
module TestPlatform =

    /// Runs the suite under Microsoft.Testing.Platform: the platform owns the command
    /// line (`--list-tests`, `--treenode-filter`, ...), extended with `--root` and
    /// `--manifest`. The manifest tooling verbs `--write-manifest` and
    /// `--verify-manifest` are not test sessions, so they are delegated to the classic
    /// `TestProgram` command line instead of starting the platform.
    let runTask (definition : TestSuiteDefinition) (argv : string[]) : Task<int> =
        let isManifestVerb (arg : string) : bool =
            arg = "--write-manifest" || arg = "--verify-manifest"

        if argv |> Array.exists isManifestVerb then
            Task.FromResult (TestProgram.run definition argv)
        else
            task {
                let! builder = TestApplication.CreateBuilderAsync (argv, TestApplicationOptions ())

                // Microsoft.Testing.Platform.MSBuild normally registers this hook through a
                // generated source file, which we suppress because generated F# appended after
                // the consumer's Program.fs breaks the entry-point-last rule. The hook teaches
                // the application the `--internal-msbuild-node` option, which is how `dotnet test`
                // on the .NET 8/9 SDKs launches a Microsoft.Testing.Platform application.
                TestingPlatformBuilderHook.AddExtensions (builder, argv)

                builder.CommandLine.AddProvider (
                    Func<ICommandLineOptionsProvider> (fun () ->
                        ManifestCommandLineProvider () :> ICommandLineOptionsProvider
                    )
                )

                builder.RegisterTestFramework (
                    (fun _ ->
                        TestFrameworkCapabilities (Array.empty<ITestFrameworkCapability>) :> ITestFrameworkCapabilities
                    ),
                    (fun _ serviceProvider ->
                        let commandLineOptions =
                            match serviceProvider.GetService typeof<ICommandLineOptions> with
                            | :? ICommandLineOptions as options -> options
                            | _ -> failwith "the platform did not provide ICommandLineOptions"

                        WoofWareTestFramework (definition, commandLineOptions) :> ITestFramework
                    )
                )
                |> ignore<ITestApplicationBuilder>

                use! app = builder.BuildAsync ()
                return! app.RunAsync ()
            }

    /// `runTask`, synchronously: `[<EntryPoint>] let main argv = TestPlatform.run suite argv`.
    let run (definition : TestSuiteDefinition) (argv : string[]) : int =
        (runTask definition argv).GetAwaiter().GetResult ()
