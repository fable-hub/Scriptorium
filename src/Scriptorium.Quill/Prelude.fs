namespace Scriptorium.Quill

module Prelude =

    let cwd: string = System.Environment.CurrentDirectory

    type UniversalStopwatch() =
        let mutable startTime = Host.current.Now()
        member _.Restart() : unit = startTime <- Host.current.Now()
        member _.ElapsedMs() : int = int (Host.current.Now() - startTime)

    let currentPlatform: TargetPlatform = Host.current.Platform

    let internal isCIValue (value: string) : bool =
        match (if isNull value then "" else value.Trim().ToLowerInvariant()) with
        | ""
        | "false"
        | "0" -> false
        | _ -> true

    /// Whether the <c>CI</c> environment variable is set to a value other than <c>false</c> or <c>0</c>.
    let isCI: bool = isCIValue (System.Environment.GetEnvironmentVariable "CI")

    /// How many tests the runtime can genuinely run at once.
    let processorCount: int = Host.current.ProcessorCount

    /// Put the terminal into a state where the runner's output renders correctly.
    let initTerminal () : unit = Host.current.InitTerminal()

    /// The message of an exception, or the failure value itself as text when JavaScript code
    /// rejected or threw something that is not an <c>Error</c>.
    let exceptionMessage (ex: exn) : string =
        if isNull (box ex) then
            "null"
        elif isNull ex.Message then
            string ex
        else
            ex.Message

    /// The runtime type name of an exception, or <c>None</c> when the target cannot report one.
    let exceptionTypeName (ex: exn) : string option = Host.current.ExceptionTypeName ex

    /// The stack trace of an exception, or <c>None</c> when the target records none.
    let exceptionStackTrace (ex: exn) : string option = Host.current.ExceptionStackTrace ex
