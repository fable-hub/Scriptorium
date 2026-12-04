module Scriptorium.Nib.Snapshot.Test.Main

open Scriptorium.Nib
open Scriptorium.Nib.Assertion
open Scriptorium.Nib.Snapshot

open type Scriptorium.Quill.Test
open type Scriptorium.Quill.Runner

open Scriptorium.Quill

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

            ]
        )

    runTests tests
