namespace Scriptorium.Quill

open Fable.Core.PyInterop

module internal PythonHost =

    let inline now () : float =
        emitPyExpr () "__import__('time').perf_counter() * 1000.0"

    let inline withTimeout (ms: int) (computation: Async<unit>) : Async<unit> =
        // Python drives its asyncs on one loop and BEAM on cheap processes, so neither starves
        // the way the .NET thread pool does; both raise a message-less timeout, hence the
        // relabelling. `Async.StartImmediate` is not an option on Python - it builds a detached
        // trampoline whose continuations never reach the caller.
        async {
            let start = now ()

            let timed =
                async {
                    do! computation
                    return int (now () - start)
                }

            let! completedAt =
                async {
                    try
                        let! timeoutable = Async.StartChild(timed, ms)
                        return! timeoutable
                    with :? System.TimeoutException ->
                        return raise (System.TimeoutException($"Test timed out after {ms}ms"))
                }

            // Async.StartChild can return normally even when the budget was blown.
            if completedAt >= ms then
                return raise (System.TimeoutException($"Test timed out after {ms}ms"))
        }

    // Must be inline, or Fable also compiles it for the other targets.
    let inline create () : IHost =
        { new IHost with
            member _.Platform = Python

            member _.ProcessorCount =
                // process_cpu_count() is 3.13+; sched_getaffinity is Linux-only. Both see the CPUs the
                // process may use, which cpu_count() - the last resort - does not: under an affinity
                // mask it reports the whole machine.
                emitPyExpr
                    ()
                    "(getattr(__import__('os'), 'process_cpu_count', None) or (getattr(__import__('os'), 'sched_getaffinity', None) and (lambda: len(__import__('os').sched_getaffinity(0)))) or __import__('os').cpu_count)() or 4"

            member _.InitTerminal() = ()

            member _.WriteRaw(text) =
                emitPyStatement
                    text
                    "__import__('sys').stdout.write($0); __import__('sys').stdout.flush()"

            member _.Now() = now ()

            member _.ExceptionTypeName(ex) =
                let name: string = emitPyExpr ex "type($0).__name__"

                match name with
                | "" -> None
                | value -> Some value

            member _.ExceptionStackTrace(ex) =
                let trace: string =
                    emitPyExpr
                        ex
                        "''.join(__import__('traceback').format_exception(type($0), $0, $0.__traceback__))"

                match trace with
                | "" -> None
                | value -> Some value

            member _.WaitForTurn = None

            member _.CreateCounter() =
                let count = ref -1

                { new ICounter with
                    member _.Next() =
                        count.Value <- count.Value + 1
                        count.Value
                }

            member _.WithTimeout(ms, computation) = withTimeout ms computation
            member _.WatchEarlyExit(onResult, _) = onResult
            member _.Run(run) = Async.RunSynchronously run
        }
