namespace Scriptorium.Quill

type internal ICounter =
    /// Returns 0, then 1, 2..., and never the same number twice, even to tests running at the same
    /// time.
    abstract Next: unit -> int

type internal IHost =
    abstract Platform: TargetPlatform
    /// How many tests the runtime can genuinely run at once. Every target reports the count the
    /// process is actually allowed to use rather than the machine's core count, so a container or
    /// a CI runner with a restricted quota is respected.
    abstract ProcessorCount: int
    /// Put the terminal into a state where the runner's output renders correctly.
    abstract InitTerminal: unit -> unit
    /// Raw write without a trailing newline - used for the live dot progress line.
    abstract WriteRaw: text: string -> unit
    /// Milliseconds from an arbitrary origin.
    abstract Now: unit -> float
    /// The runtime type name of an exception, or <c>None</c> when the target cannot report one.
    abstract ExceptionTypeName: ex: exn -> string option
    /// The stack trace of an exception, or <c>None</c> when the target records none.
    abstract ExceptionStackTrace: ex: exn -> string option
    /// Awaited before each test, on targets where the tests already running need it to make
    /// progress on their timers and I/O.
    abstract WaitForTurn: Async<unit> option
    abstract CreateCounter: unit -> ICounter
    /// Run <c>computation</c>, failing with a timeout message if it exceeds <c>ms</c>. The budget
    /// covers the body only.
    abstract WithTimeout: ms: int * computation: Async<unit> -> Async<unit>
    /// Wrap <c>onResult</c> so that <c>onEarlyExit</c> gets the results received so far if the
    /// process ends before the run does.
    abstract WatchEarlyExit:
        onResult: (TestResult -> unit) * onEarlyExit: (TestResult list -> unit) ->
            (TestResult -> unit)
    /// Run the tests and end the process with their exit code where the target needs it.
    abstract Run: run: Async<int> -> int
