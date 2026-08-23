namespace WoofWare.TestingFramework.Mtp

open System
open System.Threading.Tasks
open Microsoft.Testing.Platform.Builder
open Microsoft.Testing.Platform.Capabilities.TestFramework
open Microsoft.Testing.Platform.CommandLine
open Microsoft.Testing.Platform.Extensions.CommandLine
open Microsoft.Testing.Platform.Extensions.TestFramework
open WoofWare.TestingFramework

/// Microsoft.Testing.Platform entry point for a test executable.
[<RequireQualifiedAccess>]
module TestPlatform =

    /// Runs the suite under Microsoft.Testing.Platform: the platform owns the command
    /// line (`--list-tests`, `--treenode-filter`, ...), extended with `--root` and
    /// `--manifest`. The manifest tooling verbs `--write-manifest` and
    /// `--verify-manifest` are not test sessions, so they are delegated to the classic
    /// `TestProgram` command line instead of starting the platform.
    ///
    /// `registerExtensions` is the `AddSelfRegisteredExtensions` method of the
    /// `SelfRegisteredExtensions` type that Microsoft.Testing.Platform.MSBuild generates
    /// into your project: it registers every extension package you reference, including
    /// the MSBuild one that `dotnet test` needs on the .NET 8/9 SDKs.
    let runTask
        (registerExtensions : ITestApplicationBuilder * string[] -> unit)
        (definition : TestSuiteDefinition)
        (argv : string[])
        : Task<int>
        =
        let isManifestVerb (arg : string) : bool =
            arg = "--write-manifest" || arg = "--verify-manifest"

        if argv |> Array.exists isManifestVerb then
            Task.FromResult (TestProgram.run definition argv)
        else
            task {
                let! builder = TestApplication.CreateBuilderAsync (argv, TestApplicationOptions ())

                registerExtensions (builder, argv)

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

    /// `runTask`, synchronously:
    /// `[<EntryPoint>] let main argv =`
    /// `    TestPlatform.run SelfRegisteredExtensions.AddSelfRegisteredExtensions suite argv`.
    let run
        (registerExtensions : ITestApplicationBuilder * string[] -> unit)
        (definition : TestSuiteDefinition)
        (argv : string[])
        : int
        =
        (runTask registerExtensions definition argv).GetAwaiter().GetResult ()
