namespace WoofWare.TestingFramework

/// A label attached to a node in a test plan, used for filtering.
///
/// Construct with `Tag.make`.
///
/// A tag on a group applies to every test in that group's subtree.
[<Struct>]
type Tag =
    private
        {
            /// Smart constructor ensures that this is non-empty and has no leading or trailing whitespace.
            Tag : string
        }

[<RequireQualifiedAccess>]
module Tag =
    /// Returns None if `s` is null or entirely whitespace. Surrounding whitespace is
    /// stripped.
    let make (s : string) : Tag option =
        if System.String.IsNullOrWhiteSpace s then
            None
        else
            Some
                {
                    Tag = s.Trim ()
                }

    let toString (t : Tag) : string = t.Tag
