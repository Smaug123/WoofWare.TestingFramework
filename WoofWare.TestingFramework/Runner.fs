namespace WoofWare.TestingFramework

/// Which tests to run.
[<RequireQualifiedAccess>]
type Selection =
    | All
    /// Each id selects the entire subtree rooted at it (a leaf id selects that one test).
    /// Selecting inside an indexed family resolves the key directly, without enumerating the
    /// family; selecting inside a dynamic subtree honestly requires executing its factory.
    | Subtrees of TestId list
    /// Every test with this tag on itself or an ancestor.
    | Tagged of Tag

/// The result of one executed (or skipped) test.
type TestResult =
    {
        Id : TestId
        DisplayName : TestName
        Outcome : TestOutcome
        Duration : System.TimeSpan
    }

/// An event observed during a run, emitted in execution order.
[<RequireQualifiedAccess>]
type RunEvent =
    /// A test body is about to execute. Emitted only when a body actually starts: a test
    /// whose result is decided without running its body (an unmet guard, a failed
    /// expansion) finishes without starting.
    | TestStarted of id : TestId * displayName : TestName
    /// A result is final. Every entry of the report's `Results` is announced by exactly
    /// one of these, in the same order.
    | TestFinished of TestResult

/// The results of a run, in execution order.
type RunReport =
    {
        Results : TestResult list
        /// Explicit selectors (ids or a tag) that matched nothing in the plan. A non-empty
        /// list makes the run a failure: a mistyped selector must never produce a green
        /// zero-test run.
        UnmatchedSelectors : string list
        /// True iff cancellation was requested during the run, in which case `Results` may
        /// be incomplete (tests that had not started are absent, and an interrupted test
        /// reports as skipped). An interrupted run must not be read as a complete one.
        Interrupted : bool
    }

[<RequireQualifiedAccess>]
module RunReport =
    let private count (predicate : TestOutcome -> bool) (report : RunReport) : int =
        report.Results |> List.filter (fun r -> predicate r.Outcome) |> List.length

    let passedCount (report : RunReport) : int =
        report
        |> count (fun o ->
            match o with
            | TestOutcome.Passed -> true
            | TestOutcome.Failed _
            | TestOutcome.Skipped _ -> false
        )

    let failedCount (report : RunReport) : int =
        report
        |> count (fun o ->
            match o with
            | TestOutcome.Failed _ -> true
            | TestOutcome.Passed
            | TestOutcome.Skipped _ -> false
        )

    let skippedCount (report : RunReport) : int =
        report
        |> count (fun o ->
            match o with
            | TestOutcome.Skipped _ -> true
            | TestOutcome.Passed
            | TestOutcome.Failed _ -> false
        )

    let hasFailures (report : RunReport) : bool =
        failedCount report > 0 || not (List.isEmpty report.UnmatchedSelectors)

[<RequireQualifiedAccess>]
module Runner =

    /// Executes a body, converting any escaping exception into a Failed outcome and timing
    /// the execution. This is the only place test code meets the runner. An
    /// OperationCanceledException observed while the run's token is cancelled is
    /// cancellation, not failure, and reports as skipped.
    let private execute
        (observer : RunEvent -> unit)
        (ct : System.Threading.CancellationToken)
        (id : TestId)
        (displayName : TestName)
        (body : TestBody)
        : TestResult
        =
        observer (RunEvent.TestStarted (id, displayName))
        let watch = System.Diagnostics.Stopwatch.StartNew ()

        let outcome =
            try
                (body ct).GetAwaiter().GetResult ()
            with
            | :? System.OperationCanceledException when ct.IsCancellationRequested ->
                TestOutcome.Skipped "cancelled before completion"
            | e -> TestOutcome.Failed (sprintf "%O" e)

        watch.Stop ()

        let result =
            {
                Id = id
                DisplayName = displayName
                Outcome = outcome
                Duration = watch.Elapsed
            }

        observer (RunEvent.TestFinished result)
        result

    let private instant
        (observer : RunEvent -> unit)
        (id : TestId)
        (displayName : TestName)
        (outcome : TestOutcome)
        : TestResult
        =
        let result =
            {
                Id = id
                DisplayName = displayName
                Outcome = outcome
                Duration = System.TimeSpan.Zero
            }

        observer (RunEvent.TestFinished result)
        result

    /// True iff the node at `id` carrying effective `tags` is selected as a whole subtree.
    let private selectsSubtree (selection : Selection) (id : TestId) (tags : Tag list) : bool =
        match selection with
        | Selection.All -> true
        | Selection.Tagged tag -> List.contains tag tags
        | Selection.Subtrees ids -> ids |> List.exists (fun s -> TestId.isAncestorOrSelf s id)

    /// The selection ids lying strictly below `id`, as paths relative to `id`.
    let private selectionsBelow (selection : Selection) (id : TestId) : TestPath list =
        match selection with
        | Selection.All
        | Selection.Tagged _ -> []
        | Selection.Subtrees ids -> ids |> List.choose (TestId.relativeTo id)

    /// Whether the walk needs to look inside the node at `id` at all.
    let private interestedIn (selection : Selection) (id : TestId) (tags : Tag list) : bool =
        selectsSubtree selection id tags
        || not (List.isEmpty (selectionsBelow selection id))
        ||
        // A tag selection can be satisfied by a tag on a descendant group.
        (
            match selection with
            | Selection.Tagged _ -> true
            | Selection.All
            | Selection.Subtrees _ -> false
        )

    let private skipReason (unmet : Condition list) : string =
        unmet
        |> List.map Condition.describe
        |> String.concat "; "
        |> sprintf "guard not satisfied: %s"

    /// Checks a complete dynamic expansion before anything in it executes: every name must
    /// be a valid test name and unique among its siblings, or ids would collide. Returns the
    /// problems, path-prefixed for nested groups.
    let rec private validateDynamicTrees (trees : DynamicTree list) : string list =
        let mutable seen : Set<string> = Set.empty

        trees
        |> List.collect (fun tree ->
            let name =
                match tree with
                | DynamicTree.Case (name, _) -> name
                | DynamicTree.Group (name, _) -> name

            match TestName.make name with
            | None -> [ sprintf "dynamic node has invalid name %A" name ]
            | Some displayName ->

            let key = TestName.toString displayName

            if Set.contains key seen then
                [
                    sprintf "duplicate dynamic test name '%s': ids must be unique among siblings" key
                ]
            else
                seen <- Set.add key seen

                match tree with
                | DynamicTree.Case _ -> []
                | DynamicTree.Group (_, children) ->
                    validateDynamicTrees children |> List.map (sprintf "in group '%s': %s" key)
        )

    /// Executes a dynamic expansion that `validateDynamicTrees` has already accepted.
    let rec private walkDynamic
        (observer : RunEvent -> unit)
        (ct : System.Threading.CancellationToken)
        (selection : Selection)
        (wholeSubtreeSelected : bool)
        (parentId : TestId)
        (trees : DynamicTree list)
        : TestResult list
        =
        trees
        |> List.collect (fun tree ->
            let name =
                match tree with
                | DynamicTree.Case (name, _) -> name
                | DynamicTree.Group (name, _) -> name

            let displayName =
                match TestName.make name with
                | Some n -> n
                | None -> failwith "unreachable: the expansion was validated"

            let segment =
                match Segment.make (TestName.toString displayName) with
                | Some s -> s
                | None -> failwith "unreachable: a TestName is non-empty"

            let id = TestId.child parentId (TestPath.singleton segment)

            let selected =
                wholeSubtreeSelected
                || (
                    match selection with
                    | Selection.Subtrees ids -> ids |> List.exists (fun s -> TestId.isAncestorOrSelf s id)
                    | Selection.All
                    | Selection.Tagged _ -> false
                )

            let below =
                match selection with
                | Selection.Subtrees ids -> ids |> List.exists (fun s -> (TestId.relativeTo id s).IsSome)
                | Selection.All
                | Selection.Tagged _ -> false

            match tree with
            | DynamicTree.Case (_, body) ->
                if selected && not ct.IsCancellationRequested then
                    [ execute observer ct id displayName body ]
                else
                    []
            | DynamicTree.Group (_, children) ->
                if selected || below then
                    walkDynamic observer ct selection (wholeSubtreeSelected || selected) id children
                else
                    []
        )

    let rec private walk
        (observer : RunEvent -> unit)
        (ct : System.Threading.CancellationToken)
        (env : ConditionEnvironment)
        (selection : Selection)
        (parentId : TestId option)
        (inheritedTags : Tag list)
        (inheritedGuards : Condition list)
        (node : BoundNode)
        : TestResult list
        =
        let id =
            let path = TestPath.singleton node.Segment

            match parentId with
            | None -> TestId.ofPath path
            | Some parent -> TestId.child parent path

        let tags = inheritedTags @ node.Tags |> List.distinct
        let guards = inheritedGuards @ node.Guards

        if not (interestedIn selection id tags) then
            []
        else

        let unmetGuards () : Condition list =
            guards |> List.filter (fun g -> not (Condition.eval env g))

        match node.Payload with
        | BoundPayload.BGroup children ->
            children |> List.collect (walk observer ct env selection (Some id) tags guards)
        | BoundPayload.BCase body ->
            if not (selectsSubtree selection id tags) then
                []
            else
                match unmetGuards () with
                | [] ->
                    if ct.IsCancellationRequested then
                        []
                    else
                        [ execute observer ct id node.DisplayName body ]
                | unmet ->
                    [
                        instant observer id node.DisplayName (TestOutcome.Skipped (skipReason unmet))
                    ]
        | BoundPayload.BDynamic factory ->
            let wholeSubtree = selectsSubtree selection id tags
            let below = selectionsBelow selection id

            if not wholeSubtree && List.isEmpty below then
                []
            else
                match unmetGuards () with
                | _ :: _ as unmet ->
                    [
                        instant observer id node.DisplayName (TestOutcome.Skipped (skipReason unmet))
                    ]
                | [] when ct.IsCancellationRequested -> []
                | [] ->
                    let expanded =
                        try
                            Ok (factory ())
                        with e ->
                            Error (sprintf "dynamic factory failed: %O" e)

                    match expanded with
                    | Error message -> [ instant observer id node.DisplayName (TestOutcome.Failed message) ]
                    | Ok trees ->
                        // Validate the whole expansion before executing any of it: a
                        // malformed dynamic tree must not run its well-formed prefix first.
                        match validateDynamicTrees trees with
                        | _ :: _ as problems ->
                            [
                                instant
                                    observer
                                    id
                                    node.DisplayName
                                    (TestOutcome.Failed ("dynamic subtree is invalid: " + String.concat "; " problems))
                            ]
                        | [] -> walkDynamic observer ct selection wholeSubtree id trees
        | BoundPayload.BIndexedFamily (listKeys, runCase) ->
            let wholeSubtree = selectsSubtree selection id tags
            let below = selectionsBelow selection id

            if not wholeSubtree && List.isEmpty below then
                []
            else

            let runKey (key : Segment) (displayName : TestName) : TestResult =
                let caseId = TestId.child id (TestPath.singleton key)

                let resolved =
                    try
                        Ok (runCase key)
                    with e ->
                        Error (sprintf "%O" e)

                match resolved with
                | Error message -> instant observer caseId displayName (TestOutcome.Failed message)
                | Ok None ->
                    instant
                        observer
                        caseId
                        displayName
                        (TestOutcome.Failed (sprintf "family has no case with key '%s'" (Segment.toString key)))
                | Ok (Some body) -> execute observer ct caseId displayName body

            // A key addresses a leaf, so an indexed-case selector must be exactly one
            // segment below the family; deeper selectors address nothing and are reported
            // as unmatched rather than silently truncated to their first segment.
            let requestedKeys =
                below
                |> List.choose (fun path ->
                    match TestPath.segments path with
                    | [ key ] -> Some key
                    | _ -> None
                )
                |> List.distinct

            match unmetGuards () with
            | _ :: _ as unmet ->
                // Do not enumerate a guarded-off family: the guard may exist precisely
                // because enumeration is meaningless in this environment. One skip result
                // per requested address instead.
                if wholeSubtree then
                    [
                        instant observer id node.DisplayName (TestOutcome.Skipped (skipReason unmet))
                    ]
                else
                    requestedKeys
                    |> List.map (fun key ->
                        let caseId = TestId.child id (TestPath.singleton key)

                        instant
                            observer
                            caseId
                            (Naming.displayName (Segment.toString key))
                            (TestOutcome.Skipped (skipReason unmet))
                    )
            | [] ->
                if wholeSubtree then
                    let keys =
                        try
                            Ok (listKeys ())
                        with e ->
                            Error (sprintf "listing family keys failed: %O" e)

                    match keys with
                    | Error message -> [ instant observer id node.DisplayName (TestOutcome.Failed message) ]
                    | Ok keys ->
                        // Keys address cases, so duplicates would execute one logical case
                        // twice under colliding ids: refuse the whole family, before
                        // anything runs.
                        let duplicates =
                            keys
                            |> List.countBy fst
                            |> List.filter (fun (_, n) -> n > 1)
                            |> List.map (fst >> Segment.toString)

                        match duplicates with
                        | _ :: _ ->
                            [
                                instant
                                    observer
                                    id
                                    node.DisplayName
                                    (TestOutcome.Failed (
                                        sprintf
                                            "indexed family lists duplicate keys: %s"
                                            (String.concat ", " duplicates)
                                    ))
                            ]
                        | [] ->
                            keys
                            |> List.collect (fun (key, displayName) ->
                                if ct.IsCancellationRequested then
                                    []
                                else
                                    [ runKey key displayName ]
                            )
                else
                    // Direct lookup: the family's index is consulted only for the requested
                    // keys; the other cases are never constructed or enumerated.
                    requestedKeys
                    |> List.collect (fun key ->
                        if ct.IsCancellationRequested then
                            []
                        else
                            [ runKey key (Naming.displayName (Segment.toString key)) ]
                    )

    /// Every statically addressed node of the plan (groups, cases, family roots, dynamic
    /// roots), with its effective tags. Pure structure: no user code runs.
    let rec private staticNodes
        (parentId : TestId option)
        (inheritedTags : Tag list)
        (node : BoundNode)
        : (TestId * Tag list) list
        =
        let id =
            let path = TestPath.singleton node.Segment

            match parentId with
            | None -> TestId.ofPath path
            | Some parent -> TestId.child parent path

        let tags = inheritedTags @ node.Tags |> List.distinct

        (id, tags)
        :: (
            match node.Payload with
            | BoundPayload.BGroup children -> children |> List.collect (staticNodes (Some id) tags)
            | BoundPayload.BCase _
            | BoundPayload.BIndexedFamily _
            | BoundPayload.BDynamic _ -> []
        )

    /// Runs the selected tests and reports one result per selected test, in execution
    /// order, observing `cancellationToken`.
    ///
    /// Guarantees: bodies of unselected tests are not executed; a test whose effective
    /// guards are unmet is reported as Skipped, never silently dropped; an exception
    /// escaping any test body, family index, or dynamic factory becomes a Failed result
    /// rather than aborting the run; and every explicit selector that matched nothing —
    /// an id addressing no node, key, or dynamic descendant, or a tag no node carries —
    /// is reported in `UnmatchedSelectors`, so a mistyped selection can never be a green
    /// zero-test run.
    ///
    /// Cancellation: the token is handed to every body; once it fires, no further test
    /// starts, an in-flight body that raises OperationCanceledException reports as
    /// skipped, and the report's `Interrupted` flag is set — in which case
    /// `UnmatchedSelectors` is left empty, because an interrupted run cannot know what a
    /// selector would have matched.
    let runObserved
        (observer : RunEvent -> unit)
        (cancellationToken : System.Threading.CancellationToken)
        (env : ConditionEnvironment)
        (selection : Selection)
        (plan : BoundPlan)
        : RunReport
        =
        let results =
            plan.Roots
            |> List.collect (walk observer cancellationToken env selection None [] [])

        let unmatched =
            match selection with
            | Selection.All -> []
            | Selection.Subtrees ids ->
                let nodes = plan.Roots |> List.collect (staticNodes None [])

                ids
                |> List.distinct
                |> List.filter (fun s ->
                    // A selector is matched if its subtree contains a real node or a
                    // produced result, or if a non-passing result at an ancestor accounts
                    // for it (a skipped guarded family or dynamic root, or a failed
                    // expansion). A *passing* ancestor result never accounts for a deeper
                    // selector: it would mask a mistyped id.
                    let byNode = nodes |> List.exists (fun (n, _) -> TestId.isAncestorOrSelf s n)

                    let byResult =
                        results
                        |> List.exists (fun r ->
                            TestId.isAncestorOrSelf s r.Id
                            || (TestId.isAncestorOrSelf r.Id s
                                && (
                                    match r.Outcome with
                                    | TestOutcome.Passed -> false
                                    | TestOutcome.Failed _
                                    | TestOutcome.Skipped _ -> true
                                ))
                        )

                    not byNode && not byResult
                )
                |> List.map (fun s -> sprintf "id '%s' matched no test" (TestId.toString s))
            | Selection.Tagged tag ->
                let tagExists =
                    plan.Roots
                    |> List.collect (staticNodes None [])
                    |> List.exists (fun (_, tags) -> List.contains tag tags)

                if List.isEmpty results && not tagExists then
                    [ sprintf "tag '%s' matched no test" (Tag.toString tag) ]
                else
                    []

        let interrupted = cancellationToken.IsCancellationRequested

        {
            Results = results
            UnmatchedSelectors = (if interrupted then [] else unmatched)
            Interrupted = interrupted
        }

    /// `runObserved` with no observer.
    let runCancellable
        (cancellationToken : System.Threading.CancellationToken)
        (env : ConditionEnvironment)
        (selection : Selection)
        (plan : BoundPlan)
        : RunReport
        =
        runObserved ignore cancellationToken env selection plan

    /// `runCancellable` with no cancellation.
    let run (env : ConditionEnvironment) (selection : Selection) (plan : BoundPlan) : RunReport =
        runCancellable System.Threading.CancellationToken.None env selection plan
