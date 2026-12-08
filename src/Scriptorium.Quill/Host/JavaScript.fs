namespace Scriptorium.Quill

open Fable.Core
open Fable.Core.JsInterop

module internal JavaScriptHost =

    [<Emit("performance.now()")>]
    let now () : float = jsNative

    [<Emit("setTimeout($0, $1)")>]
    let setTimeout (callback: unit -> unit) (ms: int) : obj = jsNative

    [<Emit("clearTimeout($0)")>]
    let clearTimeout (id: obj) : unit = jsNative

    [<Emit("(globalThis.setImmediate ?? ((f) => setTimeout(f, 0)))($0)")>]
    let setImmediate (callback: unit -> unit) : unit = jsNative

    [<Emit("console.error($0)")>]
    let logError (error: obj) : unit = jsNative

    [<Emit("process.exit($0)")>]
    let exit (exitCode: int) : unit = jsNative

    // Node exits on its own, skipping any pending `await`, once nothing is scheduled.
    [<Emit("process.exitCode = 1")>]
    let failOnEarlyExit () : unit = jsNative

    [<Emit("process.once('beforeExit', $0)")>]
    let onBeforeExit (callback: unit -> unit) : unit = jsNative

    // A pending `setTimeout` holds the Node event loop open past the end of the run.
    let inline withTimeout (ms: int) (computation: Async<unit>) : Async<unit> =
        Async.FromContinuations(fun (resolve, reject, _cancel) ->
            let mutable settled = false
            let mutable timerId: obj = null

            let settle f =
                if not settled then
                    settled <- true
                    clearTimeout timerId
                    f ()

            // Set the timer before starting the computation so timerId is always
            // assigned by the time settle() could be called from the async side.
            timerId <-
                setTimeout
                    (fun () ->
                        settle (fun () ->
                            reject (System.TimeoutException($"Test timed out after {ms}ms"))
                        )
                    )
                    ms

            // Start the real computation.
            Async.StartImmediate(
                async {
                    try
                        do! computation
                        settle (fun () -> resolve ())
                    with ex ->
                        settle (fun () -> reject ex)
                }
            )
        )

    // Node can only run timers and I/O when no test is holding the thread.
    //
    // Without turns, async test A times out: its timer cannot fire until every sync test is done.
    //
    //   tests   [A starts][ B ][ C ][ D ][ E ][ F ] ...
    //   Node                                            [A's timer fires, too late]
    //
    // With turns, Node gets the thread back once tests have held it for `sliceMs`.
    //
    //   tests   [A starts][ B ][ C ]                           [ D ][ E ][ F ]        ...
    //   Node                        [A's timer fires, A ends]                 [ idle ]
    //           |---- sliceMs -----|                           |-- sliceMs --|
    //
    // Before each test:
    //
    //   slice over, or tests already waiting?
    //     |-- no --> start the test
    //     '-- yes -> waiting queue -> schedule -> Node's turn -> drain -> start the test
    //                                    ^                         |
    //                                    '-- tests still waiting --'
    let inline createWaitForTurn () : Async<unit> =
        // How long tests can hold the thread before Node gets it back.
        let sliceMs = 5.
        // Each function starts one test.
        let waiting = System.Collections.Generic.Queue<unit -> unit>()
        let sliceStart = ref (now ())
        let isScheduled = ref false

        let isSliceOver () = now () - sliceStart.Value >= sliceMs

        let rec schedule () =
            if waiting.Count > 0 && not isScheduled.Value then
                isScheduled.Value <- true
                // Node runs the timers and I/O that are ready before calling `drain`.
                setImmediate drain

        and drain () =
            isScheduled.Value <- false
            sliceStart.Value <- now ()

            while waiting.Count > 0 && not (isSliceOver ()) do
                let startTest = waiting.Dequeue()
                startTest ()

            schedule ()

        // Runs before each test. Calling `resolve` starts the test.
        Async.FromContinuations(fun (resolve, _, _) ->
            // Tests already waiting go first.
            if waiting.Count = 0 && not (isSliceOver ()) then
                resolve ()
            else
                // Keep `resolve` for `drain` to call after Node's turn.
                waiting.Enqueue resolve
                schedule ()
        )

    // Must be inline, or Fable also compiles it for the other targets.
    let inline create () : IHost =
        let pendingRuns = ref 0
        let worstExitCode = ref 0
        let waitForTurn = createWaitForTurn ()

        { new IHost with
            // TypeScript compiles to and runs on the JavaScript runtime, so it reports as JavaScript.
            member _.Platform = JavaScript

            member _.ProcessorCount =
                emitJsExpr () "globalThis.navigator?.hardwareConcurrency ?? 4"

            member _.InitTerminal() = ()

            member _.WriteRaw(text) =
                emitJsStatement
                    text
                    "(typeof process !== 'undefined' && process.stdout) ? process.stdout.write($0) : console.log($0)"

            member _.Now() = now ()

            member _.ExceptionTypeName(ex) =
                let name: string =
                    emitJsExpr ex "($0 && $0.constructor && $0.constructor.name) || ''"

                match name with
                | "" -> None
                | value -> Some value

            member _.ExceptionStackTrace(ex) =
                // fable-library's `Exception` is deliberately not derived from `Error` (fable#2160), so
                // only a natively thrown error carries a stack.
                let trace: string = emitJsExpr ex "($0 && $0.stack) || ''"

                match trace with
                | "" -> None
                | value -> Some value

            member _.WaitForTurn = Some waitForTurn

            member _.CreateCounter() =
                let count = ref -1

                { new ICounter with
                    member _.Next() =
                        count.Value <- count.Value + 1
                        count.Value
                }

            member _.WithTimeout(ms, computation) = withTimeout ms computation

            member _.WatchEarlyExit(onResult, onEarlyExit) =
                let received = ResizeArray<TestResult>()
                onBeforeExit (fun () -> onEarlyExit (List.ofSeq received))

                fun result ->
                    received.Add result
                    onResult result

            member _.Run(run) =
                // StartAsPromise returns Promise<int>. We can't block on JS, so the process exits
                // once every run has finished - the function return value is ignored.
                failOnEarlyExit ()
                pendingRuns.Value <- pendingRuns.Value + 1

                let finish (exitCode: int) =
                    pendingRuns.Value <- pendingRuns.Value - 1
                    worstExitCode.Value <- max worstExitCode.Value exitCode

                    if pendingRuns.Value = 0 then
                        exit worstExitCode.Value

                let onError (error: obj) =
                    logError error
                    finish 1

                let promise = Async.StartAsPromise run
                emitJsStatement (promise, finish, onError) "$0.then($1, $2)"
                0
        }
