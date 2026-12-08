namespace Scriptorium.Quill

open Fable.Core

module internal Host =

    let current: IHost =
        if Compiler.isJavaScript || Compiler.isTypeScript then
            JavaScriptHost.create ()
        elif Compiler.isPython then
            PythonHost.create ()
        elif Compiler.isBeam then
            BeamHost.create ()
        else
            DotNetHost.create ()
