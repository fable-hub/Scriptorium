module Scriptorium.Nib.Snapshot.Test.Main

open Scriptorium.Nib
open Scriptorium.Nib.Assertion
open Scriptorium.Nib.Snapshot

open type Scriptorium.Quill.Test
open type Scriptorium.Quill.Runner

open Scriptorium.Quill
open Scriptorium.Quill.Configurers
open Fable.Core

type Person =
    {
        Name: string
        Age: int
    }

type Shape =
    | Circle of float
    | Square of float
    | Empty

[<EntryPoint>]
let main _ =

    let tests =
        testSequenced (
            "Scriptorium.Nib.Snapshot",
            [

                // TEMP: deliberate mismatch to inspect output
                // test("diff output demo", fun _ ->
                //     let data = {| Name = "Alicd"; Age = 30 |}
                //     assertThat data (Snapshot.matches "first-run")
                // )

                test (
                    "matches existing snapshot via TestContext",
                    fun (t: TestContext) ->
                        let data =
                            {|
                                Name = "Alice"
                                Age = 30
                            |}

                        t.snapshot data
                )

                test (
                    "matches existing snapshot",
                    fun _ ->
                        let data =
                            {|
                                Name = "Alice"
                                Age = 30
                            |}

                        assertThat data (Snapshot.matches "first-run")
                )

                test (
                    "custom serializer works",
                    fun _ ->
                        let serialize x = $"custom:{x}"
                        assertThat 42 (Snapshot.matchesWith (serialize, "custom-serializer"))
                )

                test (
                    "mismatch fails with diff",
                    fun _ ->
                        assertThat "expected value" (Snapshot.matches "mismatch-test")

                        assertThat
                            (fun () -> assertThat "actual value" (Snapshot.matches "mismatch-test"))
                            throws
                )

                test (
                    "AutoCreate=false fails on missing snapshot",
                    fun _ ->
                        let cfg =
                            { SnapshotConfig.Default with
                                AutoCreate = false
                            }

                        assertThat
                            (fun () -> assertThat 99 (Snapshot.matches ("never-created", cfg)))
                            (throwsWithMessage
                                "Snapshot 'never-created' does not exist. Run with UPDATE_SNAPSHOTS=1 to create it.")
                )

                test (
                    "custom DirectoryName stores snapshot in configured directory",
                    fun _ ->
                        let cfg =
                            { SnapshotConfig.Default with
                                DirectoryName = "__custom__"
                            }

                        let data =
                            {|
                                Name = "Bob"
                                Age = 25
                            |}

                        assertThat data (Snapshot.matches ("custom-dir", cfg))
                )

                test (
                    "custom Extension stores snapshot with configured extension",
                    fun _ ->
                        let cfg =
                            { SnapshotConfig.Default with
                                Extension = ".json"
                            }

                        assertThat
                            42
                            (Snapshot.matchesWith (
                                (fun _ -> """{ "value": 42 }"""),
                                "custom-ext",
                                cfg
                            ))
                )

                testAsync (
                    "concurrent writes to one snapshot file keep every entry",
                    fun _ ->
                        async {
                            let cfg =
                                { SnapshotConfig.Default with
                                    DirectoryName = "__parallel__"
                                }

                            let testFile = __SOURCE_DIRECTORY__ + "/Main.fs"
                            let snapPath = Advanced.snapshotFilePath cfg testFile
                            Advanced.writeFile snapPath ""

                            let indices = [ 1..20 ]

                            let! _ =
                                indices
                                |> List.map (fun index ->
                                    async {
                                        return
                                            Advanced.runSnapshot
                                                cfg
                                                (sprintf "entry %02d" index)
                                                testFile
                                                true
                                                id
                                                $"content {index}"
                                    }
                                )
                                |> Async.Parallel

                            let expected =
                                indices
                                |> List.map (fun index -> sprintf "entry %02d" index, $"content {index}")
                                |> Map.ofList

                            let actual =
                                Advanced.readFile snapPath
                                |> Option.map Advanced.parseSnapshotFile
                                |> Option.defaultValue Map.empty

                            assertThat actual (isEqualTo expected)
                        }
                )

                test (
                    "default serializer keeps the data of F# values",
                    fun _ ->
                        let differs (a: 'T) (b: 'T) =
                            assertThat
                                (Advanced.defaultSerialize a)
                                (isNotEqualTo (Advanced.defaultSerialize b))

                        differs
                            {
                                Name = "Al"
                                Age = 3
                            }
                            {
                                Name = "Bob"
                                Age = 99
                            }

                        differs
                            [
                                1
                                2
                            ]
                            [ 7 ]

                        differs 1.5m 1.9m
                        differs (Map [ "a", 1 ]) (Map [ "a", 2 ])

                        differs
                            (Set
                                [
                                    1
                                    2
                                ])
                            (Set [ 3 ])

                        differs
                            [|
                                1.5
                                2.5
                            |]
                            [|
                                1.5
                                2.25
                            |]
                )

                test (
                    "default serializer keeps union cases",
                    skipIf Compiler.isDotnet,
                    fun _ ->
                        let differs (a: 'T) (b: 'T) =
                            assertThat
                                (Advanced.defaultSerialize a)
                                (isNotEqualTo (Advanced.defaultSerialize b))

                        differs (Circle 1.0) (Square 1.0)
                        differs (Circle 1.0) (Circle 2.0)
                        differs [ Empty ] [ Circle 1.0 ]
                )

                test (
                    "default serializer writes F# values as JSON",
                    skipIf Compiler.isDotnet,
                    fun _ ->
                        let value =
                            {|
                                Person =
                                    {
                                        Name = "Al"
                                        Age = 3
                                    }
                                Shapes =
                                    [
                                        Circle 1.5
                                        Empty
                                    ]
                                Price = 1.5m
                                Scores = Map [ "a", 1 ]
                            |}

                        let name, age =
                            if Compiler.isPython then
                                "name", "age"
                            else
                                "Name", "Age"

                        assertThat
                            (Advanced.defaultSerialize value)
                            (isEqualTo
                                $$"""{
  "Person": {
    "{{name}}": "Al",
    "{{age}}": 3
  },
  "Price": "1.5",
  "Scores": [
    [
      "a",
      1
    ]
  ],
  "Shapes": [
    [
      "Circle",
      1.5
    ],
    "Empty"
  ]
}""")
                )

                test (
                    "snapshot files with CRLF line endings fail with a hint",
                    fun _ ->
                        let cfg =
                            { SnapshotConfig.Default with
                                DirectoryName = "__crlf__"
                                AutoCreate = false
                            }

                        let testFile = __SOURCE_DIRECTORY__ + "/Main.fs"
                        let snapPath = Advanced.snapshotFilePath cfg testFile

                        let entries =
                            Map
                                [
                                    "multi-line", "line 1\nline 2"
                                    "other", "kept"
                                ]

                        let lf = Advanced.formatSnapshotFile entries

                        Advanced.writeFile snapPath (lf.Replace("\n", "\r\n"))

                        let failure =
                            try
                                assertThat "kept" (Snapshot.matches ("other", cfg))
                                None
                            with ex ->
                                Some ex.Message

                        let updated = Advanced.runSnapshot cfg "other" testFile true id "kept"

                        let fileAfter = Advanced.readFile snapPath

                        Advanced.writeFile snapPath lf

                        assertThat failure (isEqualTo (Some(Advanced.crlfMessage snapPath ".snap")))
                        assertThat updated (isEqualTo (true, None))
                        assertThat fileAfter (isEqualTo (Some lf))
                )

                test (
                    "values with CRLF line endings match LF snapshots",
                    fun _ ->
                        let cfg =
                            { SnapshotConfig.Default with
                                DirectoryName = "__crlf__"
                                AutoCreate = false
                            }

                        let testFile = __SOURCE_DIRECTORY__ + "/Main.fs"

                        assertThat
                            (Advanced.runSnapshot cfg "multi-line" testFile false id "line 1\r\nline 2")
                            (isEqualTo (true, None))
                )

                test (
                    "default serializer writes None and unit as null",
                    fun _ ->
                        assertThat (Advanced.defaultSerialize (None: int option)) (isEqualTo "null")
                        assertThat (Advanced.defaultSerialize ()) (isEqualTo "null")
                )

                test (
                    "snapshot values with === lines are read back unchanged",
                    fun _ ->
                        let entries =
                            Map
                                [
                                    "markers", "=== other ===\nkept\n=== end-snapshot ===\n\\=== escaped"
                                    "after", "still here"
                                ]

                        assertThat
                            (Advanced.parseSnapshotFile (Advanced.formatSnapshotFile entries))
                            (isEqualTo entries)
                )

                test (
                    "ctx.snapshot fails when called twice in a test",
                    fun _ ->
                        let cfg =
                            { SnapshotConfig.Default with
                                DirectoryName = "__duplicate__"
                                AutoCreate = false
                            }

                        let ctx: TestContext =
                            {
                                Name = "twice"
                                FilePath = __SOURCE_DIRECTORY__ + "/Main.fs"
                                Path = [ "duplicate"; "twice" ]
                                Store = TestStore()
                            }

                        try
                            ctx.snapshot (1, cfg)
                        with _ ->
                            ()

                        assertThat
                            (fun () -> ctx.snapshot (2, cfg))
                            (throwsWithMessage
                                "ctx.snapshot was already called for 'duplicate > twice'. Call it once per test, or use Snapshot.matches with a unique name for each value.")
                )

            ]
        )

    runTests tests
