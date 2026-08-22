namespace WoofWare.TestingFramework.Example

open WoofWare.TestingFramework

module Program =

    [<EntryPoint>]
    let main (argv : string[]) : int =
        // Cases/ is copied next to the executable, so default the root there; an explicit
        // --root (or --manifest, whose own directory then becomes the root) wins.
        let argv =
            if argv |> Array.exists (fun a -> a = "--root" || a = "--manifest") then
                argv
            else
                Array.append argv [| "--root" ; System.AppContext.BaseDirectory |]

        TestProgram.run ExampleSuite.suite argv
