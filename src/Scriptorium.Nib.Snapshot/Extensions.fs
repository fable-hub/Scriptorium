namespace Scriptorium.Nib.Snapshot

open Scriptorium.Quill
open Scriptorium.Nib
open Scriptorium.Nib.Assertion

[<AutoOpen>]
module SnapshotContextExtensions =

    let private usedSnapshots = TestStoreKey<Set<string>>()

    let private claimName (ctx: TestContext) (config: SnapshotConfig option) : string =
        let name = ctx.Path |> String.concat " > "
        let cfg = defaultArg config SnapshotConfig.Default
        let key = Advanced.snapshotFilePath cfg ctx.FilePath + "\n" + name
        let used = ctx.Store.TryGet usedSnapshots |> Option.defaultValue Set.empty

        if used.Contains key then
            failwith
                $"ctx.snapshot was already called for '{name}'. Call it once per test, or use Snapshot.matches with a unique name for each value."

        ctx.Store.Set(usedSnapshots, used.Add key)

        name

    type TestContext with

        /// <summary>
        /// Asserts that <c>value</c> matches a stored snapshot named after the current test,
        /// using the default serializer.
        /// </summary>
        /// <param name="config">Optional snapshot configuration. Uses <c>SnapshotConfig.Default</c> when omitted.</param>
        member ctx.snapshot(value: 'a, ?config: SnapshotConfig) =
            let name = claimName ctx config

            assertThat
                value
                (Snapshot.matchesWith (
                    Advanced.defaultSerialize,
                    name,
                    ?config = config,
                    ?testFilePath = Some ctx.FilePath
                ))

        /// <summary>
        /// Asserts that <c>value</c> matches a stored snapshot named after the current test,
        /// using a custom serializer.
        /// </summary>
        /// <param name="config">Optional snapshot configuration. Uses <c>SnapshotConfig.Default</c> when omitted.</param>
        member ctx.snapshotWith(serialize: 'a -> string, value: 'a, ?config: SnapshotConfig) =
            let name = claimName ctx config

            assertThat
                value
                (Snapshot.matchesWith (
                    serialize,
                    name,
                    ?config = config,
                    ?testFilePath = Some ctx.FilePath
                ))
