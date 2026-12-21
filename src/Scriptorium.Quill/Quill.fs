namespace Scriptorium.Quill

open Scriptorium.Ink
open Scriptorium.Parchment
open Scriptorium.Parchment.Sinks
open Scriptorium.Quill.Prelude

module internal Advanced =

    /// Whether the tree has a focused test that would run under <c>config</c>: a focused test that is
    /// pending or skipped on this target does not switch the run to focus mode.
    let hasFocusedWith (config: TestConfig) (tests: TestCase list) : bool =
        let runs (mark: TestMark) (configurer: TestConfig -> TestConfig) (inherited: TestConfig) =
            mark <> TestMark.Pending && not (configurer inherited).Skip

        let rec anyRuns (inherited: TestConfig) test =
            match test with
            | TestCase.SyncTest def -> runs def.Mark def.Configurer inherited
            | TestCase.AsyncTest def -> runs def.Mark def.Configurer inherited
            | TestCase.TestList def ->
                def.Mark <> TestMark.Pending
                && List.exists (anyRuns (def.Configurer inherited)) def.Tests

        let rec check (inherited: TestConfig) test =
            match test with
            | TestCase.SyncTest def -> def.Mark = TestMark.Focused && runs def.Mark def.Configurer inherited
            | TestCase.AsyncTest def -> def.Mark = TestMark.Focused && runs def.Mark def.Configurer inherited
            | TestCase.TestList def when def.Mark = TestMark.Focused -> anyRuns inherited test
            | TestCase.TestList def when def.Mark = TestMark.Pending -> false
            | TestCase.TestList def -> List.exists (check (def.Configurer inherited)) def.Tests

        List.exists (check config) tests

    let hasFocused (tests: TestCase list) : bool = hasFocusedWith TestConfig.Default tests

    /// Collects every leaf test path in the tree as a string list (root → leaf).
    let collectPaths (tests: TestCase list) : string list list =
        let rec collect (path: string list) test =
            match test with
            | TestCase.SyncTest def -> [ List.rev (def.Name :: path) ]
            | TestCase.AsyncTest def -> [ List.rev (def.Name :: path) ]
            | TestCase.TestList def -> def.Tests |> List.collect (collect (def.Name :: path))

        tests |> List.collect (collect [])

    /// Returns the full paths of any tests that share a path with another test.
    let findDuplicatePaths (tests: TestCase list) : string list =
        collectPaths tests
        |> List.groupBy id
        |> List.choose (fun (path, group) ->
            if group.Length > 1 then
                Some(path |> String.concat " > ")
            else
                None
        )

    let indent (depth: int) = System.String(' ', depth * 2)

    /// OSC 8 hyperlink: clicking opens the file at the given line in the terminal.
    /// The visible text uses a relative path; the URL uses the absolute path.
    let fileLink (filePath: string) (lineNumber: int) =
        let url = $"file://%s{filePath}:%d{lineNumber}"

        let rel =
            if filePath.StartsWith(cwd) then
                filePath.[cwd.Length + 1 ..]
            else
                filePath

        let display = $"%s{rel}:%d{lineNumber}"
        sprintf "\x1b]8;;%s\x1b\\%s\x1b]8;;\x1b\\" url display

    let waitForTurn (job: Async<'a>) : Async<'a> =
        match Host.current.WaitForTurn with
        | Some turn ->
            async {
                do! turn
                return! job
            }
        | None -> job

    let runSequentially (asyncs: Async<'a list> list) : Async<'a list> =
        async {
            let results = ResizeArray()

            for a in asyncs do
                let! r = a
                results.AddRange(r)

            return List.ofSeq results
        }

    /// Runs `jobs` with at most `maxParallel` of them in flight, returning the results in the order
    /// the jobs were given.
    ///
    /// Each worker runs one job at a time, taking the next job in the list until none are left:
    ///
    ///     worker 0   [ job 0                    ][ job 5 ]
    ///     worker 1   [ job 1 ][ job 3 ][ job 4 ][ job 6 ]
    ///     worker 2   [ job 2                         ]
    let runBounded (maxParallel: int) (jobs: Async<'a list> list) : Async<'a list> =
        // Down to the job count so no worker is left idle, up to 1 so an empty `jobs` - or a
        // nonsensical `maxParallel` of zero - still yields a runnable worker.
        let workerCount = max 1 (min maxParallel (List.length jobs))

        if workerCount = 1 then
            runSequentially jobs
        else
            async {
                // Shared by all the workers, so that each job is taken once.
                let counter = Host.current.CreateCounter()

                // Started `workerCount` times. Each start gets its own variables.
                let worker =
                    async {
                        // Not shared, as BEAM processes cannot read each other's arrays.
                        let jobs = Array.ofList jobs
                        let collected = ResizeArray()
                        let index = ref (counter.Next())

                        while index.Value < jobs.Length do
                            let! result = jobs.[index.Value]
                            collected.Add(index.Value, result)
                            index.Value <- counter.Next()

                        return List.ofSeq collected
                    }

                // The one and only Async.Parallel in the runner, which is what makes the bound
                // global rather than per test list.
                let! results = List.replicate workerCount worker |> Async.Parallel

                // Workers finish jobs out of order, so sort the results by job index.
                return results |> List.ofArray |> List.concat |> List.sortBy fst |> List.collect snd
            }

    let execute
        (anyFocused: bool)
        (globalConfig: TestConfig)
        (maxParallel: int)
        (onResult: TestResult -> unit)
        (tests: TestCase list)
        : Async<TestResult list>
        =
        // Splits the tree into independently schedulable jobs, in tree order, so the bound on how
        // many run at once is global rather than per list. A sequenced list collapses to a single
        // job chaining its children, which is what keeps its ordering under that bound.
        let rec jobsFor
            (path: string list)
            (focusedAncestor: bool)
            (inheritedConfig: TestConfig)
            (test: TestCase)
            : Async<TestResult list> list
            =
            // Handles the full leaf lifecycle: pending/skip checks, stopwatch, result building,
            // and error handling.
            let runLeaf
                (def: TestDefinition<_>)
                (makeBody: TestConfig -> UniversalStopwatch -> Async<unit>)
                =
                let effectiveConfig = def.Configurer inheritedConfig
                let currentPath = def.Name :: path

                // Report a result and return it as a single-element list.
                let report r =
                    onResult r
                    async { return [ r ] }

                let skipped reason =
                    TestResult.Skipped
                        {
                            Path = currentPath
                            FilePath = def.FilePath
                            LineNumber = def.LineNumber
                            Reason = reason
                        }

                // Author explicitly marked this test as pending (xtest / todo).
                // The body is never executed regardless of focus mode or config.
                if def.Mark = TestMark.Pending then
                    report (
                        TestResult.Pending
                            {
                                Path = currentPath
                                FilePath = def.FilePath
                                LineNumber = def.LineNumber
                            }
                    )
                elif effectiveConfig.Skip then
                    report (skipped SkipReason.Configured)
                elif anyFocused && not focusedAncestor && def.Mark = TestMark.Normal then
                    report (skipped SkipReason.NotFocused)
                else
                    let sw = UniversalStopwatch()

                    let passed () =
                        TestResult.Passed
                            {
                                Path = currentPath
                                FilePath = def.FilePath
                                LineNumber = def.LineNumber
                                Duration = sw.ElapsedMs()
                                SlowThresholdMs = effectiveConfig.SlowThresholdMs
                            }

                    let failed (ex: exn) =
                        TestResult.Failed
                            {
                                Path = currentPath
                                Message = exceptionMessage ex
                                ExceptionType = exceptionTypeName ex
                                StackTrace = exceptionStackTrace ex
                                FilePath = def.FilePath
                                LineNumber = def.LineNumber
                                Duration = sw.ElapsedMs()
                                SlowThresholdMs = effectiveConfig.SlowThresholdMs
                            }

                    async {
                        try
                            do! makeBody effectiveConfig sw
                            return! report (passed ())
                        with ex ->
                            return! report (failed ex)
                    }

            match test with
            | TestCase.SyncTest ctx ->
                [
                    async {
                        return!
                            runLeaf
                                ctx
                                (fun effectiveConfig sw ->
                                    async {
                                        let testCtx =
                                            {
                                                Name = ctx.Name
                                                FilePath = ctx.FilePath
                                                Path = List.rev (ctx.Name :: path)
                                                Store = TestStore()
                                            }

                                        // The clock starts here, not where the job was entered: on
                                        // a cooperative runtime the scheduler can run other tests
                                        // between the two, and that wait is not this test's.
                                        sw.Restart()
                                        ctx.Body(testCtx)
                                        // Retroactive timeout check: synchronous code cannot be
                                        // interrupted mid-execution, so we check the wall clock
                                        // after the body returns and fail if it ran over budget.
                                        let elapsed = sw.ElapsedMs()

                                        match effectiveConfig.TimeoutMs with
                                        | Some ms when elapsed >= ms ->
                                            raise (
                                                System.TimeoutException(
                                                    $"Test timed out after {ms}ms"
                                                )
                                            )
                                        | _ -> ()
                                    }
                                )
                    }
                    |> waitForTurn
                ]

            | TestCase.AsyncTest ctx ->
                [
                    async {
                        return!
                            runLeaf
                                ctx
                                (fun effectiveConfig _ ->
                                    let testCtx =
                                        {
                                            Name = ctx.Name
                                            FilePath = ctx.FilePath
                                            Path = List.rev (ctx.Name :: path)
                                            Store = TestStore()
                                        }

                                    match effectiveConfig.TimeoutMs with
                                    | None -> ctx.Body(testCtx)
                                    | Some ms -> Host.current.WithTimeout(ms, ctx.Body(testCtx))
                                )
                    }
                    |> waitForTurn
                ]

            | TestCase.TestList ctx ->
                let listConfig = ctx.Configurer inheritedConfig
                let currentPath = ctx.Name :: path

                match ctx.Mark with
                | TestMark.Pending ->
                    let rec collectPending p tc =
                        match tc with
                        | TestCase.SyncTest def ->
                            [
                                TestResult.Pending
                                    {
                                        Path = def.Name :: p
                                        FilePath = def.FilePath
                                        LineNumber = def.LineNumber
                                    }
                            ]
                        | TestCase.AsyncTest def ->
                            [
                                TestResult.Pending
                                    {
                                        Path = def.Name :: p
                                        FilePath = def.FilePath
                                        LineNumber = def.LineNumber
                                    }
                            ]
                        | TestCase.TestList def ->
                            def.Tests |> List.collect (collectPending (def.Name :: p))

                    [
                        async {
                            let pending = ctx.Tests |> List.collect (collectPending currentPath)
                            pending |> List.iter onResult
                            return pending
                        }
                    ]

                | TestMark.Focused
                | TestMark.Normal ->
                    let focused = focusedAncestor || ctx.Mark = TestMark.Focused

                    let childJobs =
                        ctx.Tests |> List.collect (jobsFor currentPath focused listConfig)

                    if ctx.IsSequential then
                        [ runSequentially childJobs ]
                    else
                        childJobs

        tests |> List.collect (jobsFor [] false globalConfig) |> runBounded maxParallel

    let isSlow (r: PassedResult) = r.Duration > r.SlowThresholdMs

    let passedColor (r: PassedResult) : (string -> string) =
        if isSlow r then
            yellow
        else
            green

    let formatMs (r: PassedResult) = passedColor r $"{r.Duration}ms"

    let printResults (logger: Logger) (results: TestResult list) : unit =
        let getPath result =
            match result with
            | TestResult.Passed r -> r.Path
            | TestResult.Failed r -> r.Path
            | TestResult.Skipped r -> r.Path
            | TestResult.Pending r -> r.Path

        results
        |> List.fold
            (fun lastPath result ->
                let fullPath = getPath result |> List.rev
                let listParts = fullPath |> List.take (fullPath.Length - 1)
                let lastListParts = lastPath |> List.take (max 0 (lastPath.Length - 1))

                let shared =
                    Seq.zip listParts lastListParts
                    |> Seq.takeWhile (fun (a, b) -> a = b)
                    |> Seq.length

                for i in shared .. listParts.Length - 1 do
                    logger.info $"%s{indent i}%s{bold listParts[i]}"

                let depth = fullPath.Length - 1
                let name = List.last fullPath

                match result with
                | TestResult.Passed r ->
                    let check = passedColor r "✓"
                    logger.info $"%s{indent depth}{check} {name} {formatMs r}"
                | TestResult.Skipped _ ->
                    let dimDash = dim "-"
                    let dimName = dim name
                    logger.info $"%s{indent depth}{dimDash} {dimName}"
                | TestResult.Pending _ ->
                    let yellowStar = yellow "*"
                    let dimName = dim name
                    logger.info $"%s{indent depth}{yellowStar} {dimName}"
                | TestResult.Failed r ->
                    let redCross = red "✗"
                    let boldName = red name
                    let dimDuration = dim $"{r.Duration}ms"
                    logger.error $"%s{indent depth}{redCross} {boldName} {dimDuration}"

                    r.Message.Split('\n')
                    |> Array.iter (fun line ->
                        // let redLine = red line
                        logger.error $"%s{indent depth}  {line}"
                    )

                    let link = fileLink r.FilePath r.LineNumber
                    let dimLink = dim $"at {link}"
                    logger.error $"%s{indent depth}  {dimLink}"

                fullPath
            )
            []
        |> ignore

    let logger = Parchment.Create(Universal.console ())

    let printDot (result: TestResult) : unit =
        let dot =
            match result with
            | TestResult.Passed r -> passedColor r "·"
            | TestResult.Failed _ -> red "x"
            | TestResult.Skipped _ -> dim "-"
            | TestResult.Pending _ -> yellow "*"

        if supportsColor StandardStream.Output then
            Host.current.WriteRaw dot
        else
            Host.current.WriteRaw(stripStyles dot)

    let printRunReport (report: TestRunReport) : unit =
        logger.info ""
        logger.info ""
        printResults logger report.Results
        logger.info ""

        // Native AOT cannot run the number formats of printf, such as %02d.
        let twoDigits (value: int) = (string value).PadLeft(2, '0')

        let durationStr =
            if report.Duration < 1000 then
                $"{report.Duration}ms"
            else
                let hundredths = (report.Duration + 5) / 10
                $"{hundredths / 100}.{twoDigits (hundredths % 100)}s".Replace(".00s", "s")

        let startAt =
            $"{twoDigits report.StartTime.Hour}:{twoDigits report.StartTime.Minute}:{twoDigits report.StartTime.Second}"

        let parts =
            [
                if report.FailedCount > 0 then
                    red $"{report.FailedCount} failed"
                if isCI && report.AnyFocused then
                    red "focused (not allowed in CI)"
                if report.PassedCount > 0 then
                    (green >> bold) $"{report.PassedCount} passed"
                if report.SkippedCount > 0 then
                    dim $"{report.SkippedCount} skipped"
                if report.PendingCount > 0 then
                    yellow $"{report.PendingCount} pending"
            ]
            |> String.concat " | "

        let labelTests = dim ("Tests".PadLeft(9))
        let labelStartAt = dim ("Start at".PadLeft(9))
        let labelDuration = dim ("Duration".PadLeft(9))
        let totalStr = dim $"({report.TotalCount})"

        logger.info $"{labelTests}  {parts} {totalStr}"
        logger.info $"{labelStartAt}  {startAt}"
        logger.info $"{labelDuration}  {durationStr}"
        logger.info ""

    /// The CI guard against committed ftest/ftestList. Runs whatever reporters are registered,
    /// so that dropping the console reporter cannot silently drop the explanation for the
    /// non-zero exit code.
    let warnFocusedInCI (report: TestRunReport) : unit =
        if isCI && report.AnyFocused then
            logger.warning (
                red "CI: focused tests detected - ftest/ftestList must not be committed."
            )

            logger.warning ""

    let buildReport
        (anyFocused: bool)
        (startTime: System.DateTime)
        (duration: int)
        (results: TestResult list)
        : TestRunReport
        =
        let countOf predicate =
            results |> List.filter predicate |> List.length

        let passed =
            countOf (
                function
                | TestResult.Passed _ -> true
                | _ -> false
            )

        let failed =
            countOf (
                function
                | TestResult.Failed _ -> true
                | _ -> false
            )

        let skipped =
            countOf (
                function
                | TestResult.Skipped _ -> true
                | _ -> false
            )

        let pending =
            countOf (
                function
                | TestResult.Pending _ -> true
                | _ -> false
            )

        {
            Results = results
            StartTime = startTime
            Duration = duration
            PassedCount = passed
            FailedCount = failed
            SkippedCount = skipped
            PendingCount = pending
            TotalCount = passed + failed + skipped + pending
            AnyFocused = anyFocused
        }

    let notifyResult (reporters: Reporter list) (result: TestResult) : unit =
        for reporter in reporters do
            reporter.OnResult result

    let printEarlyExit (tests: TestCase list) (results: TestResult list) : unit =
        let finished =
            results
            |> List.map (
                function
                | TestResult.Passed r -> r.Path
                | TestResult.Failed r -> r.Path
                | TestResult.Skipped r -> r.Path
                | TestResult.Pending r -> r.Path
            )
            |> List.map (List.rev >> String.concat " > ")
            |> Set.ofList

        let unfinished =
            collectPaths tests
            |> List.map (String.concat " > ")
            |> List.filter (finished.Contains >> not)

        if not unfinished.IsEmpty then
            logger.error ""
            logger.error ""

            results
            |> List.filter _.IsFailed
            |> printResults logger

            logger.error ""

            logger.error (
                red "The run ended early: a test is waiting for something that never completes."
            )

            logger.error "Tests that did not finish:"

            for path in unfinished |> List.truncate 10 do
                logger.error $"  {path}"

            if unfinished.Length > 10 then
                logger.error $"  ... and {unfinished.Length - 10} more"

    let notifyRunComplete (reporters: Reporter list) (report: TestRunReport) : unit =
        for reporter in reporters do
            reporter.OnRunComplete report

open Advanced

[<RequireQualifiedAccess>]
module Reporters =

    /// Writes the run to the terminal: a dot per result as it lands, then the result tree,
    /// the summary, and the CI guard warning.
    let console: Reporter =
        {
            OnResult = printDot
            OnRunComplete = printRunReport
        }

type Runner =

    static member runTestsWith
        (configurer: TestConfig -> TestConfig, reporters: Reporter list, tests: TestCase list)
        =
        initTerminal ()
        let duplicates = findDuplicatePaths tests

        if not duplicates.IsEmpty then
            logger.error (red "Duplicate test paths detected - each test must have a unique path.")
            logger.error (red "The following test(s) share a path with another test:")
            logger.error ""

            for dup in duplicates do
                let cross = red "✗"
                logger.error $"  {cross} {dup}"

            logger.error ""

            async { return 1 } |> Host.current.Run
        else

            let globalConfig = configurer TestConfig.Default
            let anyFocused = hasFocusedWith globalConfig tests
            let sw = UniversalStopwatch()
            let now = System.DateTime.Now

            let onResult =
                Host.current.WatchEarlyExit(notifyResult reporters, printEarlyExit tests)

            async {
                let! results = execute anyFocused globalConfig processorCount onResult tests

                let report = buildReport anyFocused now (sw.ElapsedMs()) results
                notifyRunComplete reporters report
                warnFocusedInCI report

                let exitCode =
                    if report.FailedCount <> 0 then
                        1
                    else if isCI && report.AnyFocused then
                        1
                    else
                        0

                return exitCode
            }
            |> Host.current.Run

    static member runTestsWith
        (configurer: TestConfig -> TestConfig, reporters: Reporter list, test: TestCase)
        =
        Runner.runTestsWith (configurer, reporters, [ test ])

    static member runTestsWith(configurer: TestConfig -> TestConfig, tests: TestCase list) =
        Runner.runTestsWith (configurer, [ Reporters.console ], tests)

    static member runTestsWith(configurer: TestConfig -> TestConfig, test: TestCase) =
        Runner.runTestsWith (configurer, [ Reporters.console ], [ test ])

    static member runTests(reporters: Reporter list, tests: TestCase list) =
        Runner.runTestsWith (id, reporters, tests)

    static member runTests(reporters: Reporter list, test: TestCase) =
        Runner.runTestsWith (id, reporters, [ test ])

    static member runTests(tests: TestCase list) =
        Runner.runTestsWith (id, [ Reporters.console ], tests)

    static member runTests(test: TestCase) =
        Runner.runTestsWith (id, [ Reporters.console ], [ test ])
