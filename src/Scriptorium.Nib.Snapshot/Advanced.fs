namespace Scriptorium.Nib.Snapshot

open Scriptorium.Nib
open Fable.Core.JsInterop

module Advanced =

#if FABLE_COMPILER_JAVASCRIPT || FABLE_COMPILER_TYPESCRIPT
    let private fs: obj = importAll "fs"
    let private path: obj = importAll "path"
#endif

    let shouldUpdateSnapshots (config: SnapshotConfig) : bool =
        let envVar = config.UpdateEnvironmentVariable
#if FABLE_COMPILER_JAVASCRIPT || FABLE_COMPILER_TYPESCRIPT
        emitJsExpr envVar "!!process.env[$0]"
#endif
#if FABLE_COMPILER_PYTHON
        Fable.Core.PyInterop.emitPyExpr envVar "bool(__import__('os').environ.get($0))"
#endif
#if !(FABLE_COMPILER_JAVASCRIPT || FABLE_COMPILER_TYPESCRIPT || FABLE_COMPILER_PYTHON)
        System.Environment.GetEnvironmentVariable(envVar)
        |> System.String.IsNullOrEmpty
        |> not
#endif

    let snapshotFilePath (config: SnapshotConfig) (testFilePath: string) : string =
#if FABLE_COMPILER_JAVASCRIPT || FABLE_COMPILER_TYPESCRIPT
        let dir = path?dirname (testFilePath)
        let baseName = path?basename (testFilePath)
        path?join (dir, config.DirectoryName, baseName + config.Extension)
#endif
#if FABLE_COMPILER_PYTHON
        let dir: string = Fable.Core.PyInterop.emitPyExpr testFilePath "__import__('os').path.dirname($0)"
        let baseName: string = Fable.Core.PyInterop.emitPyExpr testFilePath "__import__('os').path.basename($0)"
        dir + "/" + config.DirectoryName + "/" + baseName + config.Extension
#endif
#if !(FABLE_COMPILER_JAVASCRIPT || FABLE_COMPILER_TYPESCRIPT || FABLE_COMPILER_PYTHON)
        let dir = System.IO.Path.GetDirectoryName(testFilePath)
        let fileName = System.IO.Path.GetFileName(testFilePath) + config.Extension
        System.IO.Path.Combine(dir, config.DirectoryName, fileName)
#endif

    let readFile (pathStr: string) : string option =
#if FABLE_COMPILER_JAVASCRIPT || FABLE_COMPILER_TYPESCRIPT
        try
            fs?readFileSync (pathStr, "utf8") |> Some
        with _ ->
            None
#endif
#if FABLE_COMPILER_PYTHON
        // fable-library's File.ReadAllText reads in text mode, which turns CRLF into LF.
        try
            Fable.Core.PyInterop.emitPyExpr pathStr "open($0, encoding='utf-8', newline='').read()"
            |> Some
        with _ ->
            None
#endif
#if !(FABLE_COMPILER_JAVASCRIPT || FABLE_COMPILER_TYPESCRIPT || FABLE_COMPILER_PYTHON)
        try
            System.IO.File.ReadAllText(pathStr) |> Some
        with _ ->
            None
#endif

    let writeFile (pathStr: string) (content: string) : unit =
#if FABLE_COMPILER_JAVASCRIPT || FABLE_COMPILER_TYPESCRIPT
        let dir = path?dirname (pathStr)

        if not (fs?existsSync (dir)) then
            fs?mkdirSync (
                dir,
                {|
                    recursive = true
                |}
            )

        fs?writeFileSync (pathStr, content, "utf8")
#endif
#if FABLE_COMPILER_PYTHON
        let dir: string = Fable.Core.PyInterop.emitPyExpr pathStr "__import__('os').path.dirname($0)"
        Fable.Core.PyInterop.emitPyStatement dir "__import__('os').makedirs($0, exist_ok=True)"
        // fable-library's File.WriteAllText writes CRLF and the locale encoding on Windows.
        Fable.Core.PyInterop.emitPyStatement
            (pathStr, content)
            "with open($0, 'w', encoding='utf-8', newline='') as f: f.write($1)"
#endif
#if !(FABLE_COMPILER_JAVASCRIPT || FABLE_COMPILER_TYPESCRIPT || FABLE_COMPILER_PYTHON)
        let dir = System.IO.Path.GetDirectoryName(pathStr)

        if not (System.IO.Directory.Exists(dir)) then
            System.IO.Directory.CreateDirectory(dir) |> ignore

        System.IO.File.WriteAllText(pathStr, content)
#endif

#if FABLE_COMPILER_PYTHON
    // Same JSON shapes as the toJSON methods of fable-library-js.
    [<Literal>]
    let private pythonJsonDumps =
        "__import__('json').dumps($0, indent=2, default=lambda o: ("
        + "str(o) if isinstance(o, __import__('decimal').Decimal) "
        + "else float(o) if type(o).__name__ in ('Float32', 'Float64') "
        + "else int(o) if hasattr(o, '__int__') and not isinstance(o, (bool, int, float)) "
        + "else (o.name if len(o.fields) == 0 else [o.name, *o.fields]) if hasattr(type(o), 'cases') and hasattr(o, 'tag') "
        + "else [[k, v] for k, v in o.items()] if isinstance(o, __import__('collections.abc').abc.Mapping) "
        + "else list(o) if isinstance(o, __import__('collections.abc').abc.Iterable) "
        + "else {s: getattr(o, s) for s in type(o).__slots__} if getattr(type(o), '__slots__', None) "
        + "else vars(o)))"
#endif

    let defaultSerialize (value: 'a) : string =
#if FABLE_COMPILER_JAVASCRIPT || FABLE_COMPILER_TYPESCRIPT
        // JSON.stringify returns undefined for undefined, which is how Fable represents None and unit.
        emitJsExpr value "JSON.stringify($0, null, 2) ?? 'null'"
#endif
#if FABLE_COMPILER_PYTHON
        Fable.Core.PyInterop.emitPyExpr value pythonJsonDumps
#endif
#if !(FABLE_COMPILER_JAVASCRIPT || FABLE_COMPILER_TYPESCRIPT || FABLE_COMPILER_PYTHON)
        let options = System.Text.Json.JsonSerializerOptions(WriteIndented = true)
        System.Text.Json.JsonSerializer.Serialize(value, options)
#endif

    let normalizeNewlines (text: string) : string = text.Replace("\r\n", "\n")

    let hasCarriageReturn (content: string) : bool = content.Contains("\r")

    let crlfMessage (snapPath: string) (extension: string) : string =
        $"Snapshot file '{snapPath}' has CRLF line endings. Snapshot files must use LF: add '*{extension} text eol=lf' to .gitattributes and check the file out again."

    // Content lines starting with `===`, after any backslashes, are stored with one extra leading backslash.
    let private isMarkerLike (line: string) = line.TrimStart('\\').StartsWith("===")

    let private escapeLine (line: string) =
        if isMarkerLike line then "\\" + line else line

    let private unescapeLine (line: string) =
        if line.StartsWith("\\") && isMarkerLike line then
            line.Substring(1)
        else
            line

    let parseSnapshotFile (content: string) : Map<string, string> =
        let rec parse lines snapshots name contentLines inContent =
            match lines with
            | [] -> snapshots
            | line :: rest ->
                if inContent then
                    if line = "=== end-snapshot ===" then
                        parse rest (Map.add name (String.concat "\n" (List.rev contentLines)) snapshots) "" [] false
                    else
                        parse rest snapshots name (unescapeLine line :: contentLines) true
                elif line.Length > 7 && line.StartsWith("=== ") && line.EndsWith(" ===") then
                    parse rest snapshots (line.Substring(4, line.Length - 8)) [] true
                else
                    parse rest snapshots name contentLines inContent

        parse (content.Split('\n') |> Array.toList) Map.empty "" [] false

    let formatSnapshotFile (snapshots: Map<string, string>) : string =
        snapshots
        |> Map.toSeq
        |> Seq.collect (fun (name, content) ->
            seq {
                $"=== {name} ==="

                if not (System.String.IsNullOrEmpty(content)) then
                    content.Split('\n') |> Array.map escapeLine |> String.concat "\n"

                "=== end-snapshot ==="
                ""
            }
        )
        |> String.concat "\n"

#if !(FABLE_COMPILER_JAVASCRIPT || FABLE_COMPILER_TYPESCRIPT || FABLE_COMPILER_PYTHON)
    let private fileLocks =
        System.Collections.Concurrent.ConcurrentDictionary<string, obj>()

    let private withFileLock (pathStr: string) (action: unit -> 'r) : 'r =
        let key = System.IO.Path.GetFullPath(pathStr)
        lock (fileLocks.GetOrAdd(key, fun _ -> obj ())) action
#else
    let private withFileLock (_: string) (action: unit -> 'r) : 'r = action ()
#endif

    let runSnapshot
        (config: SnapshotConfig)
        (snapshotName: string)
        (testFilePath: string)
        (update: bool)
        (serialize: 'a -> string)
        (value: 'a)
        : bool * string option
        =
        let snapPath = snapshotFilePath config testFilePath
        let actual = normalizeNewlines (serialize value)

        withFileLock snapPath (fun () ->
            let content = readFile snapPath

            let snapshots =
                match content with
                | Some content -> parseSnapshotFile (normalizeNewlines content)
                | None -> Map.empty

            if not update && content |> Option.exists hasCarriageReturn then
                false, None
            elif update then
                let newSnapshots = Map.add snapshotName actual snapshots
                writeFile snapPath (formatSnapshotFile newSnapshots)
                true, None
            else
                match Map.tryFind snapshotName snapshots with
                | Some expected ->
                    if actual = expected then
                        true, None
                    else
                        false, Some expected
                | None ->
                    if config.AutoCreate && not Scriptorium.Quill.Prelude.isCI then
                        let newSnapshots = Map.add snapshotName actual snapshots
                        writeFile snapPath (formatSnapshotFile newSnapshots)
                        true, None
                    else
                        false, None
        )
