namespace WoofWare.TestingFramework

/// The name of a test, as displayed to a human reading a test report.
/// It is guaranteed not to start or end with whitespace.
///
/// Construct with `TestName.make`, which is the only way to obtain one.
[<Struct>]
type TestName =
    private
        {
            /// Smart constructor ensures that the name is non-empty and has no leading or trailing whitespace.
            Name : string
        }

[<RequireQualifiedAccess>]
module TestName =
    /// Returns None if `s` is null or is entirely whitespace. Any surrounding whitespace is
    /// stripped during construction.
    let make (s : string) : TestName option =
        if System.String.IsNullOrWhiteSpace s then
            None
        else
            Some
                {
                    Name = s.Trim ()
                }

    /// Round-trippable representation.
    let toString (name : TestName) : string = name.Name
