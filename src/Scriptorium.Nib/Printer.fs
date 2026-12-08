namespace Scriptorium.Nib

open System
open System.Collections
open System.Globalization
open System.Reflection
open Fable.Core
open Microsoft.FSharp.Reflection

module internal Printer =

    // Must be inline, or Fable also compiles it for the other targets.
    /// Prints the whole value, where <c>%A</c> cuts collections, deep values and floats short.
    let inline private printFull (declaredType: Type) (value: obj) : string =
        let flags = BindingFlags.Public ||| BindingFlags.NonPublic
        let maxWidth = 80

        let block (separator: string) (opening: string) (closing: string) (items: string list) =
            let inlined = opening + String.Join(separator, items) + closing

            if inlined.Length <= maxWidth && not (inlined.Contains "\n") then
                inlined
            else
                [
                    opening.TrimEnd()
                    for item in items do
                        "  " + item.Replace("\n", "\n  ")
                    closing.TrimStart()
                ]
                |> String.concat "\n"

        let tryGetItemType (t: Type) : Type option =
            if t.IsArray then
                Some(t.GetElementType())
            else
                t.GetInterfaces()
                |> Array.tryFind (fun i ->
                    i.IsGenericType
                    && i.GetGenericTypeDefinition() = typedefof<Generic.IReadOnlyCollection<_>>
                )
                |> Option.map (fun i -> i.GetGenericArguments().[0])

        let printCase (name: string) (fields: string list) : string =
            match fields with
            | [] -> name
            | [ field ] when not (field.Contains " ") || "{[(\"".Contains(field.[0]) ->
                name + " " + field
            | fields -> name + " " + block ", " "(" ")" fields

        let brackets (t: Type) =
            if t.IsArray then
                "[|", "|]"
            elif t.IsGenericType && t.GetGenericTypeDefinition() = typedefof<list<_>> then
                "[", "]"
            elif t.IsGenericType && t.GetGenericTypeDefinition() = typedefof<Set<_>> then
                "set [", "]"
            elif t.IsGenericType && t.GetGenericTypeDefinition() = typedefof<Map<_, _>> then
                "map [", "]"
            else
                t.Name.Split('`').[0] + " [", "]"

        let rec full (declaredType: Type) (value: obj) : string =
            match value with
            | null ->
                if declaredType = typeof<unit> then
                    "()"
                elif
                    declaredType.IsGenericType
                    && declaredType.GetGenericTypeDefinition() = typedefof<option<_>>
                then
                    "None"
                else
                    "null"
            | :? string as s -> "\"" + s + "\""
            | :? float as f -> f.ToString("R", CultureInfo.InvariantCulture)
            | :? float32 as f -> f.ToString("R", CultureInfo.InvariantCulture)
            | :? DateTime as d -> d.ToString("O", CultureInfo.InvariantCulture)
            | :? DateTimeOffset as d -> d.ToString("O", CultureInfo.InvariantCulture)
            | _ ->
                let t = value.GetType()

                let itemType = tryGetItemType t

                if itemType.IsSome then
                    let opening, closing = brackets t

                    [ for item in (value :?> IEnumerable) -> full itemType.Value item ]
                    |> block "; " opening closing
                elif
                    t.IsGenericType
                    && t.GetGenericTypeDefinition() = typedefof<Generic.KeyValuePair<_, _>>
                then
                    let get (name: string) =
                        let property = t.GetProperty name
                        full property.PropertyType (property.GetValue value)

                    $"""({get "Key"}, {get "Value"})"""
                elif FSharpType.IsTuple t then
                    let types = FSharpType.GetTupleElements t
                    let items = FSharpValue.GetTupleFields value |> Array.map2 full types

                    "(" + String.Join(", ", items) + ")"
                elif FSharpType.IsRecord(t, flags) then
                    [
                        for field in FSharpType.GetRecordFields(t, flags) ->
                            $"{field.Name} = {full field.PropertyType (field.GetValue value)}"
                    ]
                    |> block "; " "{ " " }"
                elif FSharpType.IsUnion(t, flags) then
                    let case, fields = FSharpValue.GetUnionFields(value, t, flags)

                    Array.map2
                        (fun (field: PropertyInfo) value -> full field.PropertyType value)
                        (case.GetFields())
                        fields
                    |> List.ofArray
                    |> printCase case.Name
                else
                    sprintf "%A" value

        full declaredType value

    let print (expected: 'a) (actual: 'a) : string * string =
        let expectedStr = sprintf "%A" expected
        let actualStr = sprintf "%A" actual

        if
            Compiler.isDotnet
            && (expectedStr = actualStr
                || expectedStr.Contains "..."
                || actualStr.Contains "..."
                || expectedStr.Contains "\n"
                || actualStr.Contains "\n")
        then
            printFull typeof<'a> (box expected), printFull typeof<'a> (box actual)
        else
            expectedStr, actualStr
