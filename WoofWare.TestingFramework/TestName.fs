namespace WoofWare.TestingFramework

/// The name of a test, as displayed to a human reading a test report.
///
/// Construct with `TestName.make`, which is the only way to obtain one; a `TestName` is
/// therefore proof that the name is non-empty and has no leading or trailing whitespace.
[<Struct>]
type TestName =
    private
        {
            Name : string
        }

[<RequireQualifiedAccess>]
module TestName =
    /// Returns None if `s` is null, or is entirely whitespace. Any surrounding whitespace is
    /// stripped: a name is identified up to the whitespace around it.
    let make (s : string) : TestName option =
        if System.String.IsNullOrWhiteSpace s then
            None
        else
            Some
                {
                    Name = s.Trim ()
                }

    let toString (name : TestName) : string = name.Name
