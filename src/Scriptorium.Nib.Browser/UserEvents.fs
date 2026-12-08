namespace Scriptorium.Nib.Browser

open Fable.Core.JS
open Glutinum.PlaywrightCore

type UserEvents =

    /// Clicks the element matched by the locator.
    static member click(locator: Locator, ?options: Locator.Click.Options) : Promise<unit> =
        locator.click (?options = options)

    /// Right-clicks the element matched by the locator.
    static member rightClick(locator: Locator) : Promise<unit> =
        locator.click (Locator.Click.Options.Create(button = Locator.Click.Options.Button.right))

    /// Double-clicks the element matched by the locator.
    static member doubleClick(locator: Locator, ?options: Locator.Dblclick.Options) : Promise<unit> =
        locator.dblclick (?options = options)

    /// Focuses the element matched by the locator.
    static member focus(locator: Locator, ?options) = locator.focus (?options = options)

    /// Hover over the matching element.
    static member hover(locator: Locator, ?options) = locator.hover (?options = options)

    /// Removes focus from the element matched by the locator.
    static member blur(locator: Locator) : Promise<unit> = locator.blur ()

    /// Ensure that checkbox or radio element is checked.
    static member check(locator: Locator, ?options) = locator.check (?options = options)

    /// Ensure that checkbox or radio element is unchecked.
    static member uncheck(locator: Locator, ?options) = locator.uncheck (?options = options)

    /// Selects an option in <c><select></c>, matched by value or label.
    static member selectOption
        (locator: Locator, value: string, ?options: Locator.SelectOption.Options)
        : Promise<unit>
        =
        UserEvents.selectOption (locator, [ value ], ?options = options)

    /// Selects several options in <c><select multiple></c>, matched by value or label.
    static member selectOption
        (locator: Locator, values: string seq, ?options: Locator.SelectOption.Options)
        : Promise<unit>
        =
        promise {
            let! _ = locator.selectOption (Some(ResizeArray values), ?options = options)
            ()
        }

    /// Focuses the matching element and presses a combination of the keys.
    static member press(locator: Locator, key: string, ?options) =
        locator.press (key, ?options = options)

    /// <summary>
    /// Highlight the corresponding element(s) on the screen. Useful for debugging, don't commit the code that uses
    /// [locator.highlight()](https://playwright.dev/docs/api/class-locator#locator-highlight).
    /// </summary>
    static member highlight(locator: Locator) : Promise<unit> =
        promise { let! _ = locator.highlight () in () }

    /// Set a value to the input field.
    static member fill(locator: Locator, value: string, ?options) =
        locator.fill (value, ?options = options)
