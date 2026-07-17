using System.Collections.Frozen;
using Pwr.Language.Semantics;

namespace Pwr.LanguageServer;

internal sealed record AutomaticVariableDefinition(
    string Name,
    TypeSymbol InferenceType,
    string DisplayType,
    string Description);

internal static class AutomaticVariableCatalog
{
    private static readonly FrozenDictionary<string, AutomaticVariableDefinition> Variables =
        new AutomaticVariableDefinition[]
        {
            String("$PSScriptRoot", "The full path of the executing script's parent directory."),
            String("$PSCommandPath", "The full path and filename of the script being executed."),
            String("$HOME", "The current user's home directory."),
            String("$PSHOME", "The PowerShell installation directory."),
            String("$PROFILE", "The path of the current-user, current-host PowerShell profile."),
            String("$PSCulture", "The culture used by the operating system."),
            String("$PSUICulture", "The UI culture used by the operating system."),
            String("$PSEdition", "The PowerShell edition: typically Core or Desktop."),
            String("$ShellId", "The identifier of the current PowerShell shell."),
            String("$StackTrace", "The stack trace for the most recent error."),
            String("$ConsoleFileName", "The path of the console file most recently used in the session."),
            String("$$", "The last token in the last line received by the session."),
            String("$^", "The first token in the last line received by the session."),
            Int("$PID", "The process identifier of the process hosting the current PowerShell session."),
            Int("$LASTEXITCODE", "The exit code of the last native program or PowerShell script that ran."),
            Int("$NestedPromptLevel", "The current nested prompt level."),
            Bool("$?", "Whether the last command succeeded."),
            Bool("$IsCoreCLR", "Whether the session runs on .NET Core or a later unified .NET runtime."),
            Bool("$IsWindows", "Whether the current operating system is Windows."),
            Bool("$IsLinux", "Whether the current operating system is Linux."),
            Bool("$IsMacOS", "Whether the current operating system is macOS."),
            Bool("$true", "PowerShell's Boolean true value."),
            Bool("$false", "PowerShell's Boolean false value."),
            Any("$null", "null", "PowerShell's null value."),
            Any("$_", "object", "The current object in the pipeline. This is an alias of $PSItem."),
            Any("$PSItem", "object", "The current object in the pipeline. This is an alias of $_."),
            Any("$this", "object", "The current object in a script property or script method."),
            Any("$args", "object[]", "Undeclared arguments passed to a function, script, or script block."),
            Any("$input", "IEnumerator", "An enumerator over input passed through the pipeline."),
            Any("$Error", "ArrayList", "The collection of recent error objects for the current session."),
            Any("$Matches", "hashtable", "The values captured by the most recent successful regular-expression match."),
            Any("$PSVersionTable", "hashtable", "Read-only information about the PowerShell version and runtime."),
            Any("$PSBoundParameters", "IDictionary", "Parameters bound for the current script or function invocation."),
            Any("$PWD", "PathInfo", "The full path of the current directory for the active PowerShell runspace."),
            Any("$MyInvocation", "InvocationInfo", "Information about the current command, script, or function invocation."),
            Any("$ExecutionContext", "EngineIntrinsics", "The execution context available to PowerShell hosts."),
            Any("$Host", "PSHost", "The object representing the current PowerShell host application."),
            Any("$PSCmdlet", "PSScriptCmdlet", "The cmdlet or advanced function currently being executed."),
            Any("$PSDebugContext", "PSDebugContext", "Information about the current debugging environment."),
            Any("$PSSenderInfo", "PSSenderInfo", "Information about the user who started the current remote session."),
            Any("$Event", "PSEventArgs", "The event currently being processed."),
            Any("$EventArgs", "object", "The first event-argument object for the event currently being processed."),
            Any("$EventSubscriber", "PSEventSubscriber", "The subscriber for the event currently being processed."),
            Any("$Sender", "object", "The object that generated the event currently being processed."),
            Any("$foreach", "IEnumerator", "The enumerator of the currently executing foreach loop."),
            Any("$switch", "IEnumerator", "The enumerator of the currently executing switch statement."),
            Any("$EnabledExperimentalFeatures", "ReadOnlyCollection<string>", "The enabled PowerShell experimental features."),
        }.ToFrozenDictionary(variable => variable.Name, StringComparer.OrdinalIgnoreCase);

    public static bool TryGet(string name, out AutomaticVariableDefinition definition) =>
        Variables.TryGetValue(name, out definition!);

    public static IEnumerable<AutomaticVariableDefinition> Definitions => Variables.Values;

    private static AutomaticVariableDefinition String(string name, string description) =>
        new(name, TypeSymbol.String, TypeSymbol.String.Name, description);

    private static AutomaticVariableDefinition Int(string name, string description) =>
        new(name, TypeSymbol.Int, TypeSymbol.Int.Name, description);

    private static AutomaticVariableDefinition Bool(string name, string description) =>
        new(name, TypeSymbol.Bool, TypeSymbol.Bool.Name, description);

    private static AutomaticVariableDefinition Any(string name, string displayType, string description) =>
        new(name, TypeSymbol.Any, displayType, description);
}
