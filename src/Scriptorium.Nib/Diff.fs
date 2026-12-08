namespace Scriptorium.Nib

open Scriptorium.Ink

module Diff =

    // ---------------------------------------------------------------------------
    // Generic LCS-based diff engine
    //
    // Fable does not support Array2D, so the DP table is a flat 1D array
    // with manual (i, j) → i*(n+1)+j indexing.
    // ---------------------------------------------------------------------------

    [<NoComparison; NoEquality>]
    type private Op<'a> =
        | Keep of 'a
        | OnlyLeft of 'a // only in expected
        | OnlyRight of 'a // only in actual

    let private computeOps<'a when 'a: equality> (left: 'a[]) (right: 'a[]) : Op<'a> list =
        let m = left.Length
        let n = right.Length
        let cols = n + 1
        let dp = Array.create ((m + 1) * cols) 0

        for i in 1..m do
            for j in 1..n do
                if left.[i - 1] = right.[j - 1] then
                    dp.[i * cols + j] <- dp.[(i - 1) * cols + (j - 1)] + 1
                else
                    dp.[i * cols + j] <- max dp.[(i - 1) * cols + j] dp.[i * cols + (j - 1)]

        let result = ResizeArray()
        let mutable i = m
        let mutable j = n

        while i > 0 || j > 0 do
            if i > 0 && j > 0 && left.[i - 1] = right.[j - 1] then
                result.Add(Keep left.[i - 1])
                i <- i - 1
                j <- j - 1
            elif j > 0 && (i = 0 || dp.[i * cols + (j - 1)] >= dp.[(i - 1) * cols + j]) then
                result.Add(OnlyRight right.[j - 1])
                j <- j - 1
            else
                result.Add(OnlyLeft left.[i - 1])
                i <- i - 1

        result |> Seq.rev |> Seq.toList

    let private commonPrefix<'a when 'a: equality> (left: 'a[]) (right: 'a[]) : int =
        let limit = min left.Length right.Length
        let mutable i = 0

        while i < limit && left.[i] = right.[i] do
            i <- i + 1

        i

    let private commonSuffix<'a when 'a: equality> (prefix: int) (left: 'a[]) (right: 'a[]) : int =
        let limit = min left.Length right.Length - prefix
        let mutable i = 0

        while i < limit && left.[left.Length - 1 - i] = right.[right.Length - 1 - i] do
            i <- i + 1

        i

    // On Python, Array.sub rejects an empty slice at the end of the array.
    let private slice (arr: 'a[]) (start: int) (length: int) : 'a[] =
        if length = 0 then
            [||]
        else
            Array.sub arr start length

    /// Above this many cells the LCS table is too costly.
    let private maxCells = 4_000_000.0

    let private lineDiff (left: string[]) (right: string[]) : Op<string> list =
        let prefix = commonPrefix left right
        let suffix = commonSuffix prefix left right
        let midLeft = slice left prefix (left.Length - prefix - suffix)
        let midRight = slice right prefix (right.Length - prefix - suffix)

        [
            for i in 0 .. prefix - 1 do
                yield Keep left.[i]

            if float midLeft.Length * float midRight.Length > maxCells then
                for line in midLeft do
                    yield OnlyLeft line

                for line in midRight do
                    yield OnlyRight line
            else
                yield! computeOps midLeft midRight

            for i in left.Length - suffix .. left.Length - 1 do
                yield Keep left.[i]
        ]

    // ---------------------------------------------------------------------------
    // Character-level diff: accumulates consecutive same-type ops into strings
    // ---------------------------------------------------------------------------

    let private charOps (expected: char[]) (actual: char[]) : Op<string> list =
        computeOps expected actual
        |> List.fold
            (fun acc op ->
                // The Op<char> annotation is load-bearing on the BEAM target, not decoration.
                // Without it F# generalizes this binding to Op<'a> -> Op<string>, so `string c`
                // is applied at a generic type. BEAM represents char as a plain integer - the
                // same runtime form as int - so the erased-generic path can only emit
                // fable_convert:to_string, which sees an integer and prints the codepoint:
                // a diff of "1" against "2" then renders as 49 against 50. Pinning the type
                // (or marking the binding inline) lets the compiler resolve char statically.
                let toStr (op: Op<char>) =
                    match op with
                    | Keep c -> Keep(string c)
                    | OnlyLeft c -> OnlyLeft(string c)
                    | OnlyRight c -> OnlyRight(string c)

                match acc, op with
                | Keep a :: rest, Keep b -> Keep(a + string b) :: rest
                | OnlyLeft a :: rest, OnlyLeft b -> OnlyLeft(a + string b) :: rest
                | OnlyRight a :: rest, OnlyRight b -> OnlyRight(a + string b) :: rest
                | _ -> toStr op :: acc
            )
            []
        |> List.rev

    /// Lines up to this length are shown whole.
    let private maxLineLength = 100

    /// Characters shown on each side of a difference.
    let private contextChars = 30

    /// Longest differing section that is compared and shown.
    let private maxDiffLength = 500

    let private cropKept (ops: Op<string> list) : Op<string> list =
        let last = ops.Length - 1
        let start (s: string) = s.Substring(0, contextChars)
        let finish (s: string) = s.Substring(s.Length - contextChars)

        ops
        |> List.mapi (fun i op ->
            match op with
            | Keep s when i = 0 && s.Length > contextChars + 3 -> Keep("..." + finish s)
            | Keep s when i = last && s.Length > contextChars + 3 -> Keep(start s + "...")
            | Keep s when s.Length > 2 * contextChars + 3 -> Keep(start s + "..." + finish s)
            | op -> op
        )

    let private charDiff (expected: string) (actual: string) : Op<string> list =
        let left = expected.ToCharArray()
        let right = actual.ToCharArray()
        let prefix = commonPrefix left right
        let suffix = commonSuffix prefix left right
        let midLeft = left.Length - prefix - suffix
        let midRight = right.Length - prefix - suffix
        let isCut = midLeft > maxDiffLength || midRight > maxDiffLength

        let ops =
            [
                if prefix > 0 then
                    yield Keep(expected.Substring(0, prefix))

                yield!
                    charOps
                        (slice left prefix (min midLeft maxDiffLength))
                        (slice right prefix (min midRight maxDiffLength))

                if isCut then
                    yield Keep "..."
                elif suffix > 0 then
                    yield Keep(expected.Substring(left.Length - suffix))
            ]

        if max left.Length right.Length > maxLineLength then
            cropKept ops
        else
            ops

    // ---------------------------------------------------------------------------
    // Rendering
    //
    // Two levels of visual emphasis, inspired by Meld:
    //   - Line level  : entire +/- lines are colored green/red
    //   - Char level  : differing chars within a paired line are bold + bright
    // ---------------------------------------------------------------------------

    // Expected side of a paired char diff:
    //   context chars  → plain (no distraction)
    //   expected-only  → bright green foreground
    let private renderExpected (ops: Op<string> list) : string =
        ops
        |> List.map (
            function
            | Keep s -> s
            | OnlyLeft s -> green s
            | OnlyRight _ -> ""
        )
        |> String.concat ""

    // Actual side of a paired char diff:
    //   context chars  → plain
    //   actual-only    → bright red foreground
    let private renderActual (ops: Op<string> list) : string =
        ops
        |> List.map (
            function
            | Keep s -> s
            | OnlyLeft _ -> ""
            | OnlyRight s -> red s
        )
        |> String.concat ""

    // Render one hunk of changed lines.
    // Pairs up expected-only and actual-only lines for char-level highlighting.
    // Paired lines: green/red prefix + plain context + bg-highlighted diff chars.
    // Surplus lines: prefix + whole content highlighted in bg color.
    let private renderHunk (leftLines: string[]) (rightLines: string[]) : string list =
        let pairs = min leftLines.Length rightLines.Length

        [
            for i in 0 .. pairs - 1 do
                let ops = charDiff leftLines.[i] rightLines.[i]
                yield green "+ " + renderExpected ops
                yield red "- " + renderActual ops

            for i in pairs .. leftLines.Length - 1 do
                yield green ("+ " + leftLines.[i])

            for i in pairs .. rightLines.Length - 1 do
                yield red ("- " + rightLines.[i])
        ]

    /// Unchanged lines shown on each side of a difference.
    let private contextLines = 3

    /// Longest multi-line diff that is shown.
    let private maxLines = 60

    let private renderKept (isFirst: bool) (isLast: bool) (kept: string[]) : string list =
        let before = if isFirst then 0 else contextLines
        let after = if isLast then 0 else contextLines
        let hidden = kept.Length - before - after
        let show line = dim ("  " + line)

        if hidden < 2 then
            kept |> Array.map show |> List.ofArray
        else
            [
                for i in 0 .. before - 1 do
                    yield show kept.[i]

                yield dim $"  ... {hidden} unchanged lines"

                for i in kept.Length - after .. kept.Length - 1 do
                    yield show kept.[i]
            ]

    // Renders a line-level diff op list into a single string with newlines.
    let private renderLineDiff (ops: Op<string> list) : string =
        let lines = ResizeArray<string>()
        let arr = ops |> List.toArray
        let mutable i = 0

        let isKeep op =
            match op with
            | Keep _ -> true
            | _ -> false

        while i < arr.Length && lines.Count <= maxLines do
            let start = i

            if isKeep arr.[i] then
                let kept = ResizeArray<string>()

                while i < arr.Length && isKeep arr.[i] do
                    match arr.[i] with
                    | Keep line -> kept.Add line
                    | _ -> ()

                    i <- i + 1

                renderKept (start = 0) (i = arr.Length) (kept.ToArray()) |> List.iter lines.Add
            else
                let leftLines = ResizeArray<string>()
                let rightLines = ResizeArray<string>()

                while i < arr.Length && not (isKeep arr.[i]) do
                    match arr.[i] with
                    | OnlyLeft l -> leftLines.Add(l)
                    | OnlyRight r -> rightLines.Add(r)
                    | Keep _ -> ()

                    i <- i + 1

                renderHunk
                    (leftLines.ToArray() |> Array.truncate maxLines)
                    (rightLines.ToArray() |> Array.truncate maxLines)
                |> List.iter lines.Add

        if lines.Count > maxLines then
            let shown = lines |> Seq.truncate maxLines |> List.ofSeq
            shown @ [ dim "  ... diff cut here" ] |> String.concat "\n"
        else
            lines |> String.concat "\n"

    // An unescaped \r moves the cursor, which makes CRLF and LF text look identical.
    let private showCarriageReturns (s: string) : string =
        // On BEAM, "\r\n" is a single grapheme and replacing "\r" does not match it.
        s.Replace("\r\n", "\\r\n").Replace("\r", "\\r")

    /// <summary>
    /// Formats a colored diff between <c>expectedStr</c> and <c>actualStr</c>.
    /// </summary>
    /// <remarks>
    /// Only the differences are shown, with a little unchanged text around them.
    ///
    /// - Single-line: char-level diff.
    /// - Multi-line: line-level diff, with char-level highlights on paired changed lines.
    /// </remarks>
    let format (expectedStr: string) (actualStr: string) : string =
        let expectedStr = showCarriageReturns expectedStr
        let actualStr = showCarriageReturns actualStr

        if expectedStr = actualStr then
            "\n  The values are different, but they print the same text."

        elif expectedStr.Contains("\n") || actualStr.Contains("\n") then
            "\n" + renderLineDiff (lineDiff (expectedStr.Split('\n')) (actualStr.Split('\n')))

        else
            let ops = charDiff expectedStr actualStr
            let expLabel = green "+"
            let actLabel = red "-"
            $"\n  {expLabel} {renderExpected ops}\n  {actLabel} {renderActual ops}"
