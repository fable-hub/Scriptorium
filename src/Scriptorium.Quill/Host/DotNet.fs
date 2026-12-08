namespace Scriptorium.Quill

module internal DotNetHost =

    // `Async.StartChild(computation, ms)` counts from the moment the body is queued, so a saturated
    // thread pool fails a body that has not started yet.
    let inline withTimeout (ms: int) (computation: Async<unit>) : Async<unit> =
        Async.FromContinuations(fun (resolve, reject, _cancel) ->
            let mutable settled = false

            let settle f =
                if not settled then
                    settled <- true
                    f ()

            Async.StartImmediate(
                async {
                    // Armed here rather than around `computation` so the budget starts with
                    // the body. Arming needs a thread of its own, which a saturated pool can
                    // delay - erring towards a late timeout, never an early one.
                    do!
                        Async.StartChild(
                            async {
                                do! Async.Sleep ms

                                settle (fun () ->
                                    reject (
                                        System.TimeoutException(
                                            $"Test timed out after {ms}ms"
                                        )
                                    )
                                )
                            }
                        )
                        |> Async.Ignore

                    try
                        do! computation
                        settle (fun () -> resolve ())
                    with ex ->
                        settle (fun () -> reject ex)
                }
            )
        )

    // Must be inline, or Fable also compiles it for the other targets.
    let inline create () : IHost =
        { new IHost with
            member _.Platform = DotNet

            member _.ProcessorCount = System.Environment.ProcessorCount
            member _.InitTerminal() = ()
            member _.WriteRaw(text) = System.Console.Write(text)

            member _.Now() =
                float (System.Diagnostics.Stopwatch.GetTimestamp()) * 1000.
                / float System.Diagnostics.Stopwatch.Frequency

            member _.ExceptionTypeName(ex) =
                match ex.GetType().FullName with
                | null
                | "" -> None
                | name -> Some name

            member _.ExceptionStackTrace(ex) =
                match ex.StackTrace with
                | null
                | "" -> None
                | trace -> Some trace

            member _.WaitForTurn = None

            member _.CreateCounter() =
                let count = [| -1 |]

                { new ICounter with
                    member _.Next() =
                        System.Threading.Interlocked.Increment(&count.[0])
                }

            member _.WithTimeout(ms, computation) = withTimeout ms computation
            member _.WatchEarlyExit(onResult, _) = onResult
            member _.Run(run) = Async.RunSynchronously run
        }
