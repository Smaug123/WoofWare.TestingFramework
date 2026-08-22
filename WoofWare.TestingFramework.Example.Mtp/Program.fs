namespace WoofWare.TestingFramework.Example.Mtp

open WoofWare.TestingFramework.Example
open WoofWare.TestingFramework.Mtp

module Program =

    [<EntryPoint>]
    let main (argv : string[]) : int =
        // The same suite as the classic entry point, run under
        // Microsoft.Testing.Platform: the platform owns the command line, and the
        // adapter defaults the golden-file root to the executable's directory.
        TestPlatform.run ExampleSuite.suite argv
