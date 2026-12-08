namespace Scriptorium.Quill

open Fable.Core.BeamInterop

module internal BeamHost =

    let inline now () : float =
        emitErlExpr () "(erlang:monotonic_time(microsecond) / 1000)"

    let inline withTimeout (ms: int) (computation: Async<unit>) : Async<unit> =
        async {
            let start = now ()

            try
                let! timeoutable = Async.StartChild(computation, ms)
                do! timeoutable
            with :? System.TimeoutException ->
                return raise (System.TimeoutException($"Test timed out after {ms}ms"))

            // Async.StartChild can return normally even when the budget was blown.
            // A mutable object cannot cross into a BEAM child process, so the body cannot
            // time itself and the budget is measured from here instead.
            if int (now () - start) >= ms then
                return raise (System.TimeoutException($"Test timed out after {ms}ms"))
        }

    // Must be inline, or Fable also compiles it for the other targets.
    let inline create () : IHost =
        { new IHost with
            member _.Platform = Beam
            member _.ProcessorCount = emitErlExpr () "erlang:system_info(schedulers_online)"

            // `standard_io` and `standard_error` default to latin1 under `erl -noshell`: any codepoint
            // > 255 is then printed as an escape (U+2717 shows up as an escaped literal instead of ✗) and
            // UTF-8 binaries passed to `io:put_chars` are re-encoded as mojibake. The `+pc unicode` VM
            // flag does NOT fix this - it only affects printable-list detection in `~p`.
            member _.InitTerminal() =
                emitErlStatement () "io:setopts(standard_io, [{encoding, unicode}])"
                emitErlStatement () "io:setopts(standard_error, [{encoding, unicode}])"

            // io:put_chars writes the binary without a trailing newline.
            member _.WriteRaw(text) = emitErlStatement text "io:put_chars($0)"
            member _.Now() = now ()

            // Fable lowers every F# exception to a bare `#{message => Binary}` map - no type tag - so
            // there is nothing on the term to name.
            member _.ExceptionTypeName(_) = None

            // The BEAM keeps the stacktrace on the catch clause, not on the exception term, so by the
            // time Fable hands the value to an F# `with` binding it is already gone.
            member _.ExceptionStackTrace(_) = None
            member _.WaitForTurn = None

            member _.CreateCounter() =
                // The only counter that BEAM processes can share.
                let count: obj = emitErlExpr () "atomics:new(1, [])"

                { new ICounter with
                    member _.Next() =
                        emitErlExpr count "(atomics:add_get($0, 1, 1) - 1)"
                }

            member _.WithTimeout(ms, computation) = withTimeout ms computation
            member _.WatchEarlyExit(onResult, _) = onResult

            // On the BEAM the run is synchronous; halt/1 exits the VM with the test exit code
            // (the analog of process.exit), so `erl` returns non-zero when tests fail.
            member _.Run(run) =
                let exitCode = Async.RunSynchronously run
                emitErlStatement exitCode "halt($0)"
                exitCode
        }
