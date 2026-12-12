module MainTests

open Fable.Core
open Fable.Core.JsInterop
open Scriptorium.Quill
open Scriptorium.Nib.Assertion

open type Scriptorium.Quill.Test
open type Scriptorium.Quill.Runner

// ---------------------------------------------------------------------------
// Helpers
// ---------------------------------------------------------------------------

/// Run a list of TestCase trees and return the results without printing.
let private runToResultsWith
    (configurer: TestConfig -> TestConfig)
    (tests: TestCase list)
    : Async<TestResult list>
    =
    let config = configurer TestConfig.Default
    let anyFocused = Advanced.hasFocusedWith config tests
    Advanced.execute anyFocused config Prelude.processorCount ignore tests

let private runToResults (tests: TestCase list) : Async<TestResult list> = runToResultsWith id tests

let private now = System.DateTime.Now

/// Run a list of TestCase trees under an explicit cap on how many run at once.
let private runToResultsBounded (maxParallel: int) (tests: TestCase list) : Async<TestResult list> =
    let anyFocused = Advanced.hasFocused tests
    Advanced.execute anyFocused TestConfig.Default maxParallel ignore tests

/// Blocks the thread for at least <c>ms</c>.
let private spin (ms: int) =
    let sw = Prelude.UniversalStopwatch()

    while sw.ElapsedMs() < ms do
        ()

// ---------------------------------------------------------------------------
// Running this file in another Node process, to observe how the process ends
// ---------------------------------------------------------------------------

let inline private runFixture (name: string) : Async<int * string> =
    Async.FromContinuations(fun (resolve, _, _) ->
        let execFile: obj = import "execFile" "node:child_process"
        let onExit (code: int) (stderr: string) = resolve (code, stderr)

        emitJsStatement
            (execFile, name, System.Func<_, _, _>(onExit))
            "$0(process.execPath, [...process.execArgv, process.argv[1]], { timeout: 20000, env: { ...process.env, QUILL_FIXTURE: $1 } }, (error, _, stderr) => $2(error ? error.code : 0, stderr))"
    )

let private failWithRaw (value: obj) : Async<unit> =
    Async.FromContinuations(fun (_, fail, _) -> fail (unbox<exn> value))

let private fixtures =
    Map.ofList
        [
            "fails-with-a-string",
            fun () -> runTests [ testAsync ("fails with a string", failWithRaw "boom") ]

            "never-completes",
            fun () ->
                runTests
                    [
                        testAsync ("never", noTimeout, Async.FromContinuations(fun _ -> ()))
                        test ("fails", fun _ -> failwith "lost failure")
                    ]

            "two-runs",
            fun () ->
                let first = runTests [ test ("passes", fun _ -> ()) ]

                let second =
                    runTests
                        [
                            testAsync (
                                "fails later",
                                async {
                                    do! Async.Sleep 50
                                    failwith "boom"
                                }
                            )
                        ]

                first + second

            "passes", fun () -> runTests [ test ("passes", fun _ -> ()) ]
        ]

let private processTests =
    if Compiler.isJavaScript || Compiler.isTypeScript then
        [
            testList (
                "Node process",
                [
                    testAsync (
                        "exits with 0 when every test passes",
                        timeout 20_000,
                        async {
                            let! code, _ = runFixture "passes"
                            assertThat code (isEqualTo 0)
                        }
                    )

                    testAsync (
                        "fails and names the test when one never completes",
                        timeout 20_000,
                        async {
                            let! code, stderr = runFixture "never-completes"

                            assertThat code (isEqualTo 1)

                            assertThat
                                stderr
                                (satisfy (fun s -> s.Contains "lost failure" && s.Contains "  never"))
                        }
                    )

                    testAsync (
                        "fails when only the last of several runs fails",
                        timeout 20_000,
                        async {
                            let! code, _ = runFixture "two-runs"
                            assertThat code (isEqualTo 1)
                        }
                    )

                    testAsync (
                        "reports a test that fails with a string",
                        timeout 20_000,
                        async {
                            let! code, stderr = runFixture "fails-with-a-string"

                            assertThat code (isEqualTo 1)

                            assertThat
                                stderr
                                (satisfy (fun s -> s.Contains "fails with a string" && s.Contains "boom"))
                        }
                    )
                ]
            )

            testList (
                "Failures that are not Error objects",
                [
                    for name, value in
                        [
                            "a string", box "boom"
                            "null", null
                            "undefined", emitJsExpr () "undefined"
                            "a number", box 42
                        ] do
                        testAsync (
                            $"a test that fails with {name} is reported as failed",
                            async {
                                let! results = runToResults [ testAsync ("raw", failWithRaw value) ]

                                match results with
                                | [ TestResult.Failed r ] -> assertThat r.Message isNotNull
                                | _ -> failwith "Expected one failed result"
                            }
                        )

                    testAsync (
                        "a test that fails with a string keeps the string as its message",
                        async {
                            let! results = runToResults [ testAsync ("raw", failWithRaw "boom") ]

                            match results with
                            | [ TestResult.Failed r ] -> assertThat r.Message (isEqualTo "boom")
                            | _ -> failwith "Expected one failed result"
                        }
                    )
                ]
            )
        ]
    else
        []

// ---------------------------------------------------------------------------
// Assertion helpers on TestResult
// ---------------------------------------------------------------------------

let private isPassed r =
    match r with
    | TestResult.Passed _ -> true
    | _ -> false

let private isFailed r =
    match r with
    | TestResult.Failed _ -> true
    | _ -> false

let private isSkipped r =
    match r with
    | TestResult.Skipped _ -> true
    | _ -> false

let private isPending r =
    match r with
    | TestResult.Pending _ -> true
    | _ -> false

let private passedCount rs =
    rs |> List.filter isPassed |> List.length

let private failedCount rs =
    rs |> List.filter isFailed |> List.length

let private skippedCount rs =
    rs |> List.filter isSkipped |> List.length

let private pathOf r =
    match r with
    | TestResult.Passed r -> List.rev r.Path
    | TestResult.Failed r -> List.rev r.Path
    | TestResult.Skipped r -> List.rev r.Path
    | TestResult.Pending r -> List.rev r.Path

let private durationOf r =
    match r with
    | TestResult.Passed r -> r.Duration
    | TestResult.Failed r -> r.Duration
    | _ -> failwith "Only a finished test carries a duration"

let private messageOf r =
    match r with
    | TestResult.Failed r -> r.Message
    | _ -> failwith "Only a failed test carries a message"

let private slowThresholdOf r =
    match r with
    | TestResult.Passed r -> r.SlowThresholdMs
    | TestResult.Failed r -> r.SlowThresholdMs
    | TestResult.Skipped _ -> failwith "Skipped has no slowThreshold"
    | TestResult.Pending _ -> failwith "Pending has no slowThreshold"

// ---------------------------------------------------------------------------
// Tests
// ---------------------------------------------------------------------------

[<EntryPoint>]
let main _ =

    let tests =
        testList (
            "Runner",
            [

                test (
                    "CI is detected unless the variable is empty, false or 0",
                    fun _ ->
                        for value in [ null; ""; " "; "false"; "FALSE"; "0" ] do
                            assertThat (Prelude.isCIValue value) isFalse

                        for value in [ "true"; "1"; "yes"; "github" ] do
                            assertThat (Prelude.isCIValue value) isTrue
                )

                testList (
                    "Test store",
                    [
                        test (
                            "a key reads back only its own value",
                            fun _ ->
                                let store = TestStore()
                                let first = TestStoreKey<int>()
                                let second = TestStoreKey<int>()

                                store.Set(first, 1)

                                assertThat (store.TryGet first) (isEqualTo (Some 1))
                                assertThat (store.TryGet second) (isEqualTo None)
                        )

                        test (
                            "Set replaces the previous value",
                            fun _ ->
                                let store = TestStore()
                                let key = TestStoreKey<string>()

                                store.Set(key, "a")
                                store.Set(key, "b")

                                assertThat (store.TryGet key) (isEqualTo (Some "b"))
                        )

                        testAsync (
                            "each test run gets an empty store",
                            fun _ ->
                                async {
                                    let key = TestStoreKey<bool>()

                                    let body (t: TestContext) =
                                        if t.Store.TryGet key = Some true then
                                            failwith "store was not empty"

                                        t.Store.Set(key, true)

                                    let inner =
                                        [
                                            test ("a", body)
                                            test ("b", body)
                                        ]

                                    let! first = runToResults inner
                                    let! second = runToResults inner

                                    assertThat (failedCount (first @ second)) (isEqualTo 0)
                                    assertThat (List.length (first @ second)) (isEqualTo 4)
                                }
                        )
                    ]
                )

                // ------------------------------------------------------------------
                // Basic pass / fail
                // ------------------------------------------------------------------

                testList (
                    "basic",
                    [

                        testAsync (
                            "passing test produces Passed result",
                            fun _ ->
                                async {
                                    let! results = runToResults [ test ("ok", fun _ -> ()) ]
                                    assertThat results (hasSize 1)
                                    assertThat (isPassed results[0]) isTrue
                                }
                        )

                        testAsync (
                            "failing test produces Failed result",
                            fun _ ->
                                async {
                                    let! results =
                                        runToResults [ test ("bad", fun _ -> failwith "boom") ]

                                    assertThat results (hasSize 1)
                                    assertThat (isFailed results[0]) isTrue
                                }
                        )

                        testAsync (
                            "multiple failing tests all produce Failed results",
                            fun _ ->
                                async {
                                    let! results =
                                        runToResults
                                            [
                                                test ("bad1", fun _ -> failwith "x")
                                                test ("bad2", fun _ -> failwith "y")
                                                test ("ok", fun _ -> ())
                                            ]

                                    assertThat (failedCount results) (isEqualTo 2)
                                    assertThat (passedCount results) (isEqualTo 1)
                                }
                        )

                        testAsync (
                            "Failed result carries the exception message",
                            fun _ ->
                                async {
                                    let! results =
                                        runToResults [ test ("bad", fun _ -> failwith "boom") ]

                                    match results[0] with
                                    | TestResult.Failed r -> assertThat r.Message (isEqualTo "boom")
                                    | other -> failwithf "Expected Failed, got %A" other
                                }
                        )

                        testAsync (
                            "path is [listName; testName] for nested test",
                            fun _ ->
                                async {
                                    let! results =
                                        runToResults
                                            [ testList ("MyList", [ test ("t", fun _ -> ()) ]) ]

                                    assertThat
                                        (pathOf results[0])
                                        (isEqualTo
                                            [
                                                "MyList"
                                                "t"
                                            ])
                                }
                        )

                    ]
                )

                // ------------------------------------------------------------------
                // xtest - skip
                // ------------------------------------------------------------------

                testList (
                    "xtest",
                    [

                        testAsync (
                            "xtest produces Pending result",
                            fun _ ->
                                async {
                                    let! results = runToResults [ xtest ("skip me", fun _ -> ()) ]

                                    assertThat results (hasSize 1)
                                    assertThat (isPending results[0]) isTrue
                                }
                        )

                        testAsync (
                            "xtest body is never executed",
                            fun _ ->
                                async {
                                    let mutable ran = false

                                    let! results =
                                        runToResults [ xtest ("skip me", fun _ -> ran <- true) ]

                                    assertThat ran isFalse
                                    assertThat (isPending results[0]) isTrue
                                }
                        )

                    ]
                )

                // ------------------------------------------------------------------
                // todo - placeholder
                // ------------------------------------------------------------------

                testList (
                    "todo",
                    [

                        testAsync (
                            "todo produces Pending result",
                            fun _ ->
                                async {
                                    let! results = runToResults [ todo "not implemented yet" ]

                                    assertThat results (hasSize 1)
                                    assertThat (isPending results[0]) isTrue
                                }
                        )

                    ]
                )

                // ------------------------------------------------------------------
                // ftest - focused
                // ------------------------------------------------------------------

                testList (
                    "ftest",
                    [

                        testAsync (
                            "a skipped focused test does not focus the run",
                            fun _ ->
                                async {
                                    let! results =
                                        runToResults
                                            [
                                                test ("normal", fun _ -> ())
                                                ftest ("focused", skipIf true, fun _ -> ())
                                            ]

                                    assertThat
                                        (pathOf (results |> List.find isPassed))
                                        (isEqualTo [ "normal" ])
                                }
                        )

                        testAsync (
                            "a focused list of pending tests does not focus the run",
                            fun _ ->
                                async {
                                    let! results =
                                        runToResults
                                            [
                                                test ("normal", fun _ -> ())
                                                ftestList ("focused", [ xtest ("pending", fun _ -> ()) ])
                                            ]

                                    assertThat
                                        (pathOf (results |> List.find isPassed))
                                        (isEqualTo [ "normal" ])
                                }
                        )

                        testAsync (
                            "a focused test in a skipped list does not focus the run",
                            fun _ ->
                                async {
                                    let! results =
                                        runToResultsWith
                                            id
                                            [
                                                test ("normal", fun _ -> ())
                                                testList (
                                                    "group",
                                                    skipIf true,
                                                    [ ftest ("focused", fun _ -> ()) ]
                                                )
                                            ]

                                    assertThat
                                        (pathOf (results |> List.find isPassed))
                                        (isEqualTo [ "normal" ])
                                }
                        )

                        testAsync (
                            "focused test runs, normal test is skipped",
                            fun _ ->
                                async {
                                    let! results =
                                        runToResults
                                            [
                                                test ("normal", fun _ -> ())
                                                ftest ("focused", fun _ -> ())
                                            ]

                                    assertThat (passedCount results) (isEqualTo 1)
                                    assertThat (skippedCount results) (isEqualTo 1)

                                    assertThat
                                        (pathOf (results |> List.find isPassed))
                                        (isEqualTo [ "focused" ])

                                    assertThat
                                        (pathOf (results |> List.find isSkipped))
                                        (isEqualTo [ "normal" ])
                                }
                        )

                        testAsync (
                            "multiple focused tests all run",
                            fun _ ->
                                async {
                                    let! results =
                                        runToResults
                                            [
                                                ftest ("f1", fun _ -> ())
                                                ftest ("f2", fun _ -> ())
                                                test ("n1", fun _ -> ())
                                            ]

                                    assertThat (passedCount results) (isEqualTo 2)
                                    assertThat (skippedCount results) (isEqualTo 1)
                                }
                        )

                    ]
                )

                // ------------------------------------------------------------------
                // xtestList - skips all children
                // ------------------------------------------------------------------

                testList (
                    "xtestList",
                    [

                        testAsync (
                            "xtestList marks all children as Pending",
                            fun _ ->
                                async {
                                    let! results =
                                        runToResults
                                            [
                                                xtestList (
                                                    "pending group",
                                                    [
                                                        test ("a", fun _ -> ())
                                                        test ("b", fun _ -> ())
                                                    ]
                                                )
                                            ]

                                    assertThat results (hasSize 2)

                                    assertThat
                                        (results |> List.filter isPending |> List.length)
                                        (isEqualTo 2)
                                }
                        )

                        testAsync (
                            "xtestList children bodies are never executed",
                            fun _ ->
                                async {
                                    let mutable count = 0

                                    let! _ =
                                        runToResults
                                            [
                                                xtestList (
                                                    "pending group",
                                                    [
                                                        test ("a", fun _ -> count <- count + 1)
                                                        test ("b", fun _ -> count <- count + 1)
                                                    ]
                                                )
                                            ]

                                    assertThat count (isEqualTo 0)
                                }
                        )

                    ]
                )

                // ------------------------------------------------------------------
                // ftestList - focused list runs all children, others skipped
                // ------------------------------------------------------------------

                testList (
                    "ftestList",
                    [

                        testAsync (
                            "ftestList children run, sibling normal tests are skipped",
                            fun _ ->
                                async {
                                    let! results =
                                        runToResults
                                            [
                                                ftestList (
                                                    "focused group",
                                                    [
                                                        test ("a", fun _ -> ())
                                                        test ("b", fun _ -> ())
                                                    ]
                                                )
                                                test ("outside", fun _ -> ())
                                            ]

                                    assertThat (passedCount results) (isEqualTo 2)
                                    assertThat (skippedCount results) (isEqualTo 1)
                                }
                        )

                    ]
                )

                // ------------------------------------------------------------------
                // testSequenced - sequential execution
                // ------------------------------------------------------------------

                testList (
                    "testSequenced",
                    [

                        testAsync (
                            "children run one after another",
                            // On the BEAM, this list is dispatched via the top-level Async.Parallel
                            // in `execute`, which runs it in a spawned, heap-isolated process, so the
                            // assertion can't observe its mutations to `order` (sequencing itself works).
                            skipIfBeam,
                            fun _ ->
                                async {
                                    let order = System.Collections.Generic.List<int>()

                                    let! _ =
                                        runToResults
                                            [
                                                testSequenced (
                                                    "seq",
                                                    [
                                                        // t1 sleeps before recording; if parallel t2 would fire first
                                                        testAsync (
                                                            "t1",
                                                            fun _ ->
                                                                async {
                                                                    do! Async.Sleep 50
                                                                    order.Add(1)
                                                                }
                                                        )
                                                        testAsync (
                                                            "t2",
                                                            fun _ -> async { order.Add(2) }
                                                        )
                                                    ]
                                                )
                                            ]

                                    assertThat
                                        (List.ofSeq order)
                                        (isEqualTo
                                            [
                                                1
                                                2
                                            ])
                                }
                        )

                    ]
                )

                // ------------------------------------------------------------------
                // CallerFilePath / CallerLineNumber
                // ------------------------------------------------------------------

                testList (
                    "caller info",
                    [

                        testAsync (
                            "Failed result carries non-empty filePath",
                            fun _ ->
                                async {
                                    let! results =
                                        runToResults [ test ("bad", fun _ -> failwith "x") ]

                                    match results[0] with
                                    | TestResult.Failed r ->
                                        assertThat (r.FilePath.Length > 0) isTrue
                                    | other -> failwithf "Expected Failed, got %A" other
                                }
                        )

                        testAsync (
                            "Failed result carries positive lineNumber",
                            fun _ ->
                                async {
                                    let! results =
                                        runToResults [ test ("bad", fun _ -> failwith "x") ]

                                    match results[0] with
                                    | TestResult.Failed r -> assertThat (r.LineNumber > 0) isTrue
                                    | other -> failwithf "Expected Failed, got %A" other
                                }
                        )

                        testAsync (
                            "Passed result carries caller info",
                            fun _ ->
                                async {
                                    let! results = runToResults [ test ("ok", fun _ -> ()) ]

                                    match results[0] with
                                    | TestResult.Passed r ->
                                        assertThat (r.FilePath.Length > 0) isTrue
                                        assertThat (r.LineNumber > 0) isTrue
                                    | other -> failwithf "Expected Passed, got %A" other
                                }
                        )

                        testAsync (
                            "Skipped result carries caller info",
                            fun _ ->
                                async {
                                    let! results =
                                        runToResults [ test ("skipped", skipIf true, fun _ -> ()) ]

                                    match results[0] with
                                    | TestResult.Skipped r ->
                                        assertThat (r.FilePath.Length > 0) isTrue
                                        assertThat (r.LineNumber > 0) isTrue
                                    | other -> failwithf "Expected Skipped, got %A" other
                                }
                        )

                        testAsync (
                            "Pending result carries caller info",
                            fun _ ->
                                async {
                                    let! results = runToResults [ xtest ("todo", fun _ -> ()) ]

                                    match results[0] with
                                    | TestResult.Pending r ->
                                        assertThat (r.FilePath.Length > 0) isTrue
                                        assertThat (r.LineNumber > 0) isTrue
                                    | other -> failwithf "Expected Pending, got %A" other
                                }
                        )

                        testAsync (
                            "Pending result under an xtestList carries caller info",
                            fun _ ->
                                async {
                                    let! results =
                                        runToResults
                                            [ xtestList ("list", [ test ("t", fun _ -> ()) ]) ]

                                    match results[0] with
                                    | TestResult.Pending r ->
                                        assertThat (r.FilePath.Length > 0) isTrue
                                        assertThat (r.LineNumber > 0) isTrue
                                    | other -> failwithf "Expected Pending, got %A" other
                                }
                        )

                    ]
                )

                // ------------------------------------------------------------------
                // Failure diagnostics
                // ------------------------------------------------------------------

                testList (
                    "failure diagnostics",
                    [

                        testAsync (
                            "Failed result names the exception type where the target reports one",
                            fun _ ->
                                async {
                                    let! results =
                                        runToResults [ test ("bad", fun _ -> failwith "boom") ]

                                    match results[0] with
                                    | TestResult.Failed r ->
                                        match Prelude.currentPlatform with
                                        | DotNet ->
                                            assertThat
                                                r.ExceptionType
                                                (isEqualTo (Some "System.Exception"))
                                        | JavaScript
                                        | Python ->
                                            assertThat
                                                r.ExceptionType
                                                (isEqualTo (Some "Exception"))
                                        // Fable lowers every F# exception to a bare map with no
                                        // type tag, so there is nothing to name.
                                        | Beam -> assertThat r.ExceptionType Option.isNone
                                    | other -> failwithf "Expected Failed, got %A" other
                                }
                        )

                        testAsync (
                            "Failed result carries a stack trace where the target records one",
                            fun _ ->
                                async {
                                    let! results =
                                        runToResults [ test ("bad", fun _ -> failwith "boom") ]

                                    match results[0] with
                                    | TestResult.Failed r ->
                                        match Prelude.currentPlatform with
                                        | DotNet
                                        | Python -> assertThat r.StackTrace Option.isSome
                                        // fable-library's Exception is not derived from Error, and
                                        // the BEAM keeps the stacktrace on the catch clause.
                                        | JavaScript
                                        | Beam -> assertThat r.StackTrace Option.isNone
                                    | other -> failwithf "Expected Failed, got %A" other
                                }
                        )

                    ]
                )

                // ------------------------------------------------------------------
                // Reporters
                // ------------------------------------------------------------------

                testList (
                    "reporters",
                    [

                        testAsync (
                            "every registered reporter sees every result",
                            skipIfBeam,
                            fun _ ->
                                async {
                                    let first = ResizeArray()
                                    let second = ResizeArray()

                                    let reporters =
                                        [
                                            { Reporter.Default with
                                                OnResult = fun r -> first.Add r
                                            }
                                            { Reporter.Default with
                                                OnResult = fun r -> second.Add r
                                            }
                                        ]

                                    let! results =
                                        Advanced.execute
                                            false
                                            TestConfig.Default
                                            Prelude.processorCount
                                            (Advanced.notifyResult reporters)
                                            [
                                                test ("a", fun _ -> ())
                                                test ("b", fun _ -> failwith "boom")
                                            ]

                                    assertThat results.Length (isEqualTo 2)
                                    assertThat first.Count (isEqualTo 2)
                                    assertThat second.Count (isEqualTo 2)
                                }
                        )

                        testAsync (
                            "every registered reporter sees the run report",
                            fun _ ->
                                async {
                                    let seen = ResizeArray()

                                    let reporters =
                                        [
                                            { Reporter.Default with
                                                OnRunComplete = fun r -> seen.Add r.TotalCount
                                            }
                                            { Reporter.Default with
                                                OnRunComplete = fun r -> seen.Add(r.TotalCount * 10)
                                            }
                                        ]

                                    let! results = runToResults [ test ("a", fun _ -> ()) ]
                                    let report = Advanced.buildReport false now 0 results
                                    Advanced.notifyRunComplete reporters report

                                    assertThat
                                        (List.ofSeq seen)
                                        (isEqualTo
                                            [
                                                1
                                                10
                                            ])
                                }
                        )

                        testAsync (
                            "a reporter left at its default is a no-op",
                            fun _ ->
                                async {
                                    let! results = runToResults [ test ("a", fun _ -> ()) ]
                                    let report = Advanced.buildReport false now 0 results

                                    Advanced.notifyResult [ Reporter.Default ] results[0]
                                    Advanced.notifyRunComplete [ Reporter.Default ] report

                                    assertThat results.Length (isEqualTo 1)
                                }
                        )

                        testAsync (
                            "the run report counts every outcome",
                            fun _ ->
                                async {
                                    let! results =
                                        runToResults
                                            [
                                                test ("pass", fun _ -> ())
                                                test ("fail", fun _ -> failwith "boom")
                                                test ("skip", skipIf true, fun _ -> ())
                                                xtest ("todo", fun _ -> ())
                                            ]

                                    let report = Advanced.buildReport false now 42 results

                                    assertThat report.PassedCount (isEqualTo 1)
                                    assertThat report.FailedCount (isEqualTo 1)
                                    assertThat report.SkippedCount (isEqualTo 1)
                                    assertThat report.PendingCount (isEqualTo 1)
                                    assertThat report.TotalCount (isEqualTo 4)
                                    assertThat report.Duration (isEqualTo 42)
                                    assertThat report.AnyFocused isFalse
                                }
                        )

                        testAsync (
                            "the run report records that the run was focused",
                            fun _ ->
                                async {
                                    let tests =
                                        [
                                            ftest ("focused", fun _ -> ())
                                            test ("sidelined", fun _ -> ())
                                        ]

                                    let anyFocused = Advanced.hasFocused tests
                                    let! results = runToResults tests
                                    let report = Advanced.buildReport anyFocused now 0 results

                                    assertThat report.AnyFocused isTrue
                                    assertThat report.Results.Length (isEqualTo 2)
                                }
                        )

                    ]
                )

                // ------------------------------------------------------------------
                // Skip reason
                // ------------------------------------------------------------------

                testList (
                    "skip reason",
                    [

                        testAsync (
                            "a configured skip reports SkipReason.Configured",
                            fun _ ->
                                async {
                                    let! results =
                                        runToResults [ test ("s", skipIf true, fun _ -> ()) ]

                                    match results[0] with
                                    | TestResult.Skipped r ->
                                        assertThat r.Reason (isEqualTo SkipReason.Configured)
                                    | other -> failwithf "Expected Skipped, got %A" other
                                }
                        )

                        testAsync (
                            "a test sidelined by focus mode reports SkipReason.NotFocused",
                            fun _ ->
                                async {
                                    let! results =
                                        runToResults
                                            [
                                                ftest ("focused", fun _ -> ())
                                                test ("sidelined", fun _ -> ())
                                            ]

                                    match results[1] with
                                    | TestResult.Skipped r ->
                                        assertThat r.Reason (isEqualTo SkipReason.NotFocused)
                                    | other -> failwithf "Expected Skipped, got %A" other
                                }
                        )

                        testAsync (
                            "a configured skip wins over focus mode",
                            fun _ ->
                                async {
                                    let! results =
                                        runToResults
                                            [
                                                ftest ("focused", fun _ -> ())
                                                test ("both", skipIf true, fun _ -> ())
                                            ]

                                    match results[1] with
                                    | TestResult.Skipped r ->
                                        assertThat r.Reason (isEqualTo SkipReason.Configured)
                                    | other -> failwithf "Expected Skipped, got %A" other
                                }
                        )

                    ]
                )

                yield! processTests

                testAsync (
                    "blocking sync tests do not make async tests time out",
                    skipIfPython >> skipIfBeam >> timeout 20_000,
                    fun _ ->
                        async {
                            let! results =
                                runToResults
                                    [
                                        for i in 1..100 do
                                            test ($"sync {i}", fun _ -> spin 10)

                                        for i in 1..8 do
                                            testAsync (
                                                $"async {i}",
                                                timeout 500,
                                                fun (_: TestContext) ->
                                                    async {
                                                        do! Async.Sleep 5
                                                        do! Async.Sleep 5
                                                    }
                                            )
                                    ]

                            assertThat (failedCount results) (isEqualTo 0)
                        }
                )

                // ------------------------------------------------------------------
                // Test Configuration (skipIf, timeout, etc.)
                // ------------------------------------------------------------------

                testList (
                    "TestConfig",
                    [

                        testAsync (
                            "skipIf(true) skips test via configurer",
                            fun _ ->
                                async {
                                    let! results =
                                        runToResults [ test ("skip me", skipIf true, fun _ -> ()) ]

                                    assertThat results (hasSize 1)
                                    assertThat (isSkipped results[0]) isTrue
                                }
                        )

                        testAsync (
                            "skipIf(false) runs test",
                            fun _ ->
                                async {
                                    let! results =
                                        runToResults [ test ("run me", skipIf false, fun _ -> ()) ]

                                    assertThat results (hasSize 1)
                                    assertThat (isPassed results[0]) isTrue
                                }
                        )

                        testAsync (
                            "composed configurers work together",
                            fun _ ->
                                async {
                                    // skipIf(false) >> timeout 1000 should not skip and set timeout
                                    let! results =
                                        runToResults
                                            [
                                                test (
                                                    "composed",
                                                    skipIf false >> timeout 1000,
                                                    fun _ -> ()
                                                )
                                            ]

                                    assertThat results (hasSize 1)
                                    assertThat (isPassed results[0]) isTrue
                                }
                        )

                        testAsync (
                            "timeout causes test to fail when exceeded",
                            fun _ ->
                                async {
                                    let! results =
                                        runToResults
                                            [
                                                testAsync (
                                                    "slow test",
                                                    timeout 100,
                                                    fun _ -> async { do! Async.Sleep 500 }
                                                )
                                            ]

                                    assertThat results (hasSize 1)
                                    assertThat (isFailed results[0]) isTrue
                                }
                        )

                        testAsync (
                            "an async timeout names the budget it blew",
                            fun _ ->
                                async {
                                    let! results =
                                        runToResults
                                            [
                                                testAsync (
                                                    "slow test",
                                                    timeout 100,
                                                    fun _ -> async { do! Async.Sleep 500 }
                                                )
                                            ]

                                    assertThat
                                        (messageOf results[0])
                                        (isEqualTo "Test timed out after 100ms")
                                }
                        )

                        testAsync (
                            "an async failure under a timeout keeps its message",
                            fun _ ->
                                async {
                                    let! results =
                                        runToResults
                                            [
                                                testAsync (
                                                    "fails fast",
                                                    timeout 1_000,
                                                    fun _ -> async { failwith "boom" }
                                                )
                                            ]

                                    assertThat (messageOf results[0]) (isEqualTo "boom")
                                }
                        )

                        testAsync (
                            "timeout causes sync test to fail when exceeded",
                            fun _ ->
                                async {
                                    let! results =
                                        runToResults
                                            [
                                                test (
                                                    "slow sync test",
                                                    timeout 1,
                                                    fun _ ->
                                                        // Busy-wait long enough to exceed the 1ms timeout.
                                                        // Uses DateTime so it works on both .NET and JavaScript.
                                                        let start = System.DateTime.UtcNow

                                                        while (System.DateTime.UtcNow - start)
                                                            .TotalMilliseconds < 50.0 do
                                                            ()
                                                )
                                            ]

                                    assertThat results (hasSize 1)
                                    assertThat (isFailed results[0]) isTrue
                                }
                        )

                        testAsync (
                            "skipIfJavaScript skips on JavaScript, runs on .NET",
                            fun _ ->
                                async {
                                    let! results =
                                        runToResults
                                            [ test ("platform", skipIfJavaScript, fun _ -> ()) ]

                                    assertThat results (hasSize 1)

                                    match Prelude.currentPlatform with
                                    | JavaScript -> assertThat (isSkipped results[0]) isTrue
                                    | DotNet
                                    | Python
                                    | Beam -> assertThat (isPassed results[0]) isTrue
                                }
                        )

                        testAsync (
                            "skipIfDotNet skips on .NET, runs on JavaScript",
                            fun _ ->
                                async {
                                    let! results =
                                        runToResults
                                            [ test ("platform", skipIfDotNet, fun _ -> ()) ]

                                    assertThat results (hasSize 1)

                                    match Prelude.currentPlatform with
                                    | DotNet -> assertThat (isSkipped results[0]) isTrue
                                    | JavaScript
                                    | Python
                                    | Beam -> assertThat (isPassed results[0]) isTrue
                                }
                        )

                    ]
                )

                // ------------------------------------------------------------------
                // Config inheritance (global → testList → test)
                // ------------------------------------------------------------------

                testList (
                    "Config inheritance",
                    [

                        testAsync (
                            "global slowThreshold is inherited by test",
                            fun _ ->
                                async {
                                    let! results =
                                        runToResultsWith
                                            (slowThreshold 500)
                                            [ test ("t", fun _ -> ()) ]

                                    assertThat (slowThresholdOf results[0]) (isEqualTo 500)
                                }
                        )

                        testAsync (
                            "testList slowThreshold overrides global",
                            fun _ ->
                                async {
                                    let! results =
                                        runToResultsWith
                                            (slowThreshold 500)
                                            [
                                                testList (
                                                    "list",
                                                    slowThreshold 200,
                                                    [ test ("t", fun _ -> ()) ]
                                                )
                                            ]

                                    assertThat (slowThresholdOf results[0]) (isEqualTo 200)
                                }
                        )

                        testAsync (
                            "test slowThreshold overrides testList",
                            fun _ ->
                                async {
                                    let! results =
                                        runToResultsWith
                                            (slowThreshold 500)
                                            [
                                                testList (
                                                    "list",
                                                    slowThreshold 200,
                                                    [ test ("t", slowThreshold 100, fun _ -> ()) ]
                                                )
                                            ]

                                    assertThat (slowThresholdOf results[0]) (isEqualTo 100)
                                }
                        )

                        testAsync (
                            "global timeout is inherited by async test",
                            fun _ ->
                                async {
                                    let! results =
                                        runToResultsWith
                                            (timeout 50)
                                            [
                                                testAsync (
                                                    "slow",
                                                    fun _ -> async { do! Async.Sleep 500 }
                                                )
                                            ]

                                    assertThat (isFailed results[0]) isTrue
                                }
                        )

                        testAsync (
                            "testList timeout overrides global",
                            fun _ ->
                                async {
                                    let! results =
                                        runToResultsWith
                                            (timeout 50)
                                            [
                                                testList (
                                                    "list",
                                                    timeout 2000,
                                                    [
                                                        testAsync (
                                                            "t",
                                                            fun _ -> async { do! Async.Sleep 100 }
                                                        )
                                                    ]
                                                )
                                            ]

                                    assertThat (isPassed results[0]) isTrue
                                }
                        )

                        testAsync (
                            "test timeout overrides testList",
                            fun _ ->
                                async {
                                    let! results =
                                        runToResults
                                            [
                                                testList (
                                                    "list",
                                                    timeout 50,
                                                    [
                                                        testAsync (
                                                            "t",
                                                            timeout 2000,
                                                            fun _ -> async { do! Async.Sleep 100 }
                                                        )
                                                    ]
                                                )
                                            ]

                                    assertThat (isPassed results[0]) isTrue
                                }
                        )

                        testAsync (
                            "testList Skip propagates to children",
                            fun _ ->
                                async {
                                    let! results =
                                        runToResults
                                            [
                                                testList (
                                                    "list",
                                                    skipIf true,
                                                    [
                                                        test ("a", fun _ -> ())
                                                        test ("b", fun _ -> ())
                                                    ]
                                                )
                                            ]

                                    assertThat (skippedCount results) (isEqualTo 2)
                                }
                        )

                    ]
                )

                // ------------------------------------------------------------------
                // Bounded parallelism
                // ------------------------------------------------------------------

                testList (
                    "parallelism cap",
                    [

                        testAsync (
                            "a cap of one runs the tests one after another",
                            // Same reason as testSequenced above: on the BEAM the jobs run in
                            // spawned, heap-isolated processes, so `trace` never sees their writes.
                            skipIfBeam,
                            fun _ ->
                                async {
                                    let trace = System.Collections.Generic.List<string>()

                                    let recorded name =
                                        testAsync (
                                            name,
                                            fun _ ->
                                                async {
                                                    trace.Add($"enter %s{name}")
                                                    do! Async.Sleep 20
                                                    trace.Add($"exit %s{name}")
                                                }
                                        )

                                    let! _ =
                                        runToResultsBounded
                                            1
                                            [
                                                recorded "a"
                                                recorded "b"
                                            ]

                                    assertThat
                                        (List.ofSeq trace)
                                        (isEqualTo
                                            [
                                                "enter a"
                                                "exit a"
                                                "enter b"
                                                "exit b"
                                            ])
                                }
                        )

                        testAsync (
                            "a slow test does not hold up the tests after it",
                            // On the BEAM, "first" never sees the write to `isThirdDone`.
                            skipIfBeam,
                            fun _ ->
                                async {
                                    let isThirdDone = ref false

                                    // With two workers, dealing the tests out upfront would leave
                                    // "third" waiting for "first".
                                    let waitForThird =
                                        async {
                                            let sw = Prelude.UniversalStopwatch()

                                            while not isThirdDone.Value && sw.ElapsedMs() < 3000 do
                                                do! Async.Sleep 10

                                            assertThat isThirdDone.Value (isEqualTo true)
                                        }

                                    let! results =
                                        runToResultsBounded
                                            2
                                            [
                                                testAsync ("first", fun _ -> waitForThird)
                                                test ("second", fun _ -> ())
                                                test ("third", fun _ -> isThirdDone.Value <- true)
                                            ]

                                    assertThat (List.forall isPassed results) (isEqualTo true)
                                }
                        )

                        testAsync (
                            "a slow test does not hold up the tests after it on the BEAM",
                            skipIf (not Compiler.isBeam),
                            fun _ ->
                                async {
                                    let sw = Prelude.UniversalStopwatch()

                                    let sleeping (ms: int) =
                                        testAsync ($"sleep {ms}", fun _ -> Async.Sleep ms)

                                    // Dealt out upfront, the slow tests share a worker: 1200 ms.
                                    let! _ =
                                        runToResultsBounded
                                            2
                                            [
                                                sleeping 600
                                                sleeping 1
                                                sleeping 600
                                                sleeping 2
                                            ]

                                    assertThat (sw.ElapsedMs()) (isLessThan 1100)
                                }
                        )

                        testAsync (
                            "every test runs once",
                            fun _ ->
                                async {
                                    let names = List.init 500 string

                                    let! results =
                                        names
                                        |> List.map (fun name -> test (name, fun _ -> ()))
                                        |> runToResultsBounded 8

                                    assertThat
                                        (results |> List.map (pathOf >> List.last))
                                        (isEqualTo names)
                                }
                        )

                        testAsync (
                            "results keep declaration order whatever the cap",
                            fun _ ->
                                async {
                                    let! results =
                                        runToResultsBounded
                                            2
                                            [
                                                testList (
                                                    "list",
                                                    [
                                                        testAsync (
                                                            "a",
                                                            fun _ -> async { do! Async.Sleep 30 }
                                                        )
                                                        test ("b", fun _ -> ())
                                                        testAsync (
                                                            "c",
                                                            fun _ -> async { do! Async.Sleep 10 }
                                                        )
                                                        test ("d", fun _ -> ())
                                                    ]
                                                )
                                            ]

                                    assertThat
                                        (results |> List.map (pathOf >> List.last))
                                        (isEqualTo
                                            [
                                                "a"
                                                "b"
                                                "c"
                                                "d"
                                            ])
                                }
                        )

                        testAsync (
                            "a sync test is timed from its body, not from when its job was entered",
                            fun _ ->
                                async {
                                    // Busy-waits rather than Async.Sleep: only work that holds on
                                    // to the runtime delays the lanes sharing it, which is what
                                    // used to leak into the last test's clock.
                                    let busy (name: string) =
                                        test (
                                            name,
                                            fun _ ->
                                                let start = System.DateTime.UtcNow

                                                while (System.DateTime.UtcNow - start)
                                                    .TotalMilliseconds < 100.0 do
                                                    ()
                                        )

                                    let! results =
                                        runToResultsBounded
                                            4
                                            [
                                                busy "busy1"
                                                busy "busy2"
                                                busy "busy3"
                                                busy "busy4"
                                                busy "busy5"
                                                test ("instant", fun _ -> ())
                                            ]

                                    let instant =
                                        results |> List.find (fun r -> pathOf r = [ "instant" ])

                                    assertThat (durationOf instant) (isLessThan 100)
                                }
                        )

                        testAsync (
                            "a sequenced list is one job, so the cap cannot split it",
                            skipIfBeam,
                            fun _ ->
                                async {
                                    let trace = System.Collections.Generic.List<string>()

                                    let step name =
                                        testAsync (
                                            name,
                                            fun _ ->
                                                async {
                                                    do! Async.Sleep 20
                                                    trace.Add(name)
                                                }
                                        )

                                    let! _ =
                                        runToResultsBounded
                                            4
                                            [
                                                testSequenced (
                                                    "seq",
                                                    [
                                                        step "a"
                                                        step "b"
                                                        step "c"
                                                    ]
                                                )
                                            ]

                                    assertThat
                                        (List.ofSeq trace)
                                        (isEqualTo
                                            [
                                                "a"
                                                "b"
                                                "c"
                                            ])
                                }
                        )

                    ]
                )

            ]
        )

    let fixture =
        System.Environment.GetEnvironmentVariable "QUILL_FIXTURE"
        |> Option.ofObj
        |> Option.bind (fun name -> Map.tryFind name fixtures)

    match fixture with
    | Some fixture -> fixture ()
    | None -> runTests tests
