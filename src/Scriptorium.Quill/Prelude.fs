namespace Scriptorium.Quill

module Prelude =

    let cwd: string = System.Environment.CurrentDirectory

    type UniversalStopwatch() =
        let mutable startTime = Host.current.Now()
        member _.Restart() : unit = startTime <- Host.current.Now()
        member _.ElapsedMs() : int = int (Host.current.Now() - startTime)

    let currentPlatform: TargetPlatform = Host.current.Platform

    let isCI: bool =
        System.Environment.GetEnvironmentVariable "CI"
        |> System.String.IsNullOrEmpty
        |> not

    /// How many tests the runtime can genuinely run at once.
    let processorCount: int = Host.current.ProcessorCount

    /// Put the terminal into a state where the runner's output renders correctly.
    let initTerminal () : unit = Host.current.InitTerminal()

    /// The runtime type name of an exception, or <c>None</c> when the target cannot report one.
    let exceptionTypeName (ex: exn) : string option = Host.current.ExceptionTypeName ex

    /// The stack trace of an exception, or <c>None</c> when the target records none.
    let exceptionStackTrace (ex: exn) : string option = Host.current.ExceptionStackTrace ex
