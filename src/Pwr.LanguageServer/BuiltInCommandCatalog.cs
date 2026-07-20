using System.Collections.Frozen;
using Pwr.Language.Semantics;

namespace Pwr.LanguageServer;

internal sealed record BuiltInCommandDefinition(
    string Name,
    string Kind,
    string Module,
    TypeSymbol InferenceType,
    string OutputType,
    string Synopsis,
    string Syntax);

internal static class BuiltInCommandCatalog
{
    private const string Core = "Microsoft.PowerShell.Core";
    private const string Management = "Microsoft.PowerShell.Management";
    private const string Utility = "Microsoft.PowerShell.Utility";
    private const string Security = "Microsoft.PowerShell.Security";

    private static readonly BuiltInCommandDefinition[] Overrides =
        new BuiltInCommandDefinition[]
        {
            Command("Join-Path", Management, TypeSymbol.String, "string", "Combines a path and child path into a single path.",
                "Join-Path [-Path] <string[]> [-ChildPath] <string> [[-AdditionalChildPath] <string[]>] [-Resolve]"),
            Command("Split-Path", Management, TypeSymbol.String, "string", "Returns a specified part of a path."),
            Command("Convert-Path", Management, TypeSymbol.String, "string", "Converts a PowerShell path to a provider path."),
            Command("Resolve-Path", Management, TypeSymbol.Any, "PathInfo", "Resolves wildcard characters in a path and displays matching path contents."),
            Command("Test-Path", Management, TypeSymbol.Bool, "bool", "Determines whether all elements of a path exist."),
            Command("Get-Location", Management, TypeSymbol.Any, "PathInfo", "Gets the current working location."),
            Command("Set-Location", Management, TypeSymbol.Null, "void", "Sets the current working location."),
            Command("Push-Location", Management, TypeSymbol.Null, "void", "Pushes the current location onto a stack and optionally changes location."),
            Command("Pop-Location", Management, TypeSymbol.Null, "void", "Changes to the location most recently pushed onto the stack."),
            Command("Get-ChildItem", Management, TypeSymbol.Any, "object", "Gets child items in one or more specified locations."),
            Command("Get-Item", Management, TypeSymbol.Any, "object", "Gets the item at a specified location."),
            Command("New-Item", Management, TypeSymbol.Any, "object", "Creates a new item."),
            Command("Copy-Item", Management, TypeSymbol.Any, "object", "Copies an item from one location to another."),
            Command("Move-Item", Management, TypeSymbol.Any, "object", "Moves an item from one location to another."),
            Command("Rename-Item", Management, TypeSymbol.Any, "object", "Renames an item."),
            Command("Remove-Item", Management, TypeSymbol.Null, "void", "Deletes specified items."),
            Command("Clear-Item", Management, TypeSymbol.Null, "void", "Clears an item's contents without deleting the item."),
            Command("Get-Content", Management, TypeSymbol.Any, "object", "Gets the content of an item at a specified location."),
            Command("Set-Content", Management, TypeSymbol.Null, "void", "Writes new content or replaces existing content in an item."),
            Command("Add-Content", Management, TypeSymbol.Null, "void", "Appends content to specified items."),
            Command("Clear-Content", Management, TypeSymbol.Null, "void", "Clears an item's content without deleting the item."),
            Command("Get-ItemProperty", Management, TypeSymbol.Any, "PSObject", "Gets properties of a specified item."),
            Command("Set-ItemProperty", Management, TypeSymbol.Null, "void", "Creates or changes the value of an item's property."),
            Command("New-ItemProperty", Management, TypeSymbol.Any, "PSObject", "Creates a new property for an item."),
            Command("Remove-ItemProperty", Management, TypeSymbol.Null, "void", "Deletes a property and its value from an item."),
            Command("Get-Process", Management, TypeSymbol.Any, "Process", "Gets processes running on the local computer."),
            Command("Start-Process", Management, TypeSymbol.Any, "Process", "Starts one or more processes on the local computer."),
            Command("Stop-Process", Management, TypeSymbol.Null, "void", "Stops one or more running processes."),
            Command("Wait-Process", Management, TypeSymbol.Any, "Process", "Waits for processes to stop before accepting more input."),
            Command("Get-Command", Core, TypeSymbol.Any, "CommandInfo", "Gets commands available in the current session."),
            Command("Get-Help", Core, TypeSymbol.Any, "PSObject", "Displays information about PowerShell commands and concepts."),
            Command("Get-Module", Core, TypeSymbol.Any, "PSModuleInfo", "Gets modules imported or available to the current session."),
            Command("Import-Module", Core, TypeSymbol.Any, "PSModuleInfo", "Adds one or more modules to the current session."),
            Command("Remove-Module", Core, TypeSymbol.Null, "void", "Removes modules from the current session."),
            Command("Invoke-Command", Core, TypeSymbol.Any, "object", "Runs commands on local or remote computers."),
            Command("Invoke-Expression", Utility, TypeSymbol.Any, "object", "Evaluates a string as a PowerShell command."),
            Command("ForEach-Object", Core, TypeSymbol.Any, "object", "Performs an operation against each input object."),
            Command("Where-Object", Core, TypeSymbol.Any, "object", "Selects objects from a collection based on property values or a script block."),
            Command("Write-Output", Utility, TypeSymbol.Any, "object", "Writes objects to the success output stream."),
            Command("Write-Host", Utility, TypeSymbol.Null, "void", "Writes customized output to a host."),
            Command("Write-Error", Utility, TypeSymbol.Null, "void", "Writes an object to the error stream."),
            Command("Write-Warning", Utility, TypeSymbol.Null, "void", "Writes a warning message."),
            Command("Write-Verbose", Utility, TypeSymbol.Null, "void", "Writes text to the verbose message stream."),
            Command("Write-Debug", Utility, TypeSymbol.Null, "void", "Writes a debug message."),
            Command("Write-Information", Utility, TypeSymbol.Null, "void", "Writes to the information stream."),
            Command("Select-Object", Utility, TypeSymbol.Any, "PSObject", "Selects specified properties of an object or a set of objects."),
            Command("Sort-Object", Utility, TypeSymbol.Any, "object", "Sorts objects by property values."),
            Command("Group-Object", Utility, TypeSymbol.Any, "GroupInfo", "Groups objects that contain the same value for specified properties."),
            Command("Measure-Object", Utility, TypeSymbol.Any, "GenericMeasureInfo", "Calculates numeric properties of objects and text-file characteristics."),
            Command("Compare-Object", Utility, TypeSymbol.Any, "PSObject", "Compares two sets of objects."),
            Command("Tee-Object", Utility, TypeSymbol.Any, "object", "Stores command output in a file or variable and also sends it down the pipeline."),
            Command("Get-Date", Utility, TypeSymbol.Any, "DateTime", "Gets the current date and time."),
            Command("Get-Random", Utility, TypeSymbol.Any, "object", "Gets a random number or randomly selects objects."),
            Command("Get-Unique", Utility, TypeSymbol.Any, "object", "Returns unique items from a sorted list."),
            Command("New-Guid", Utility, TypeSymbol.Any, "Guid", "Creates a globally unique identifier."),
            Command("New-TemporaryFile", Utility, TypeSymbol.Any, "FileInfo", "Creates a temporary file."),
            Command("ConvertFrom-Json", Utility, TypeSymbol.Any, "PSObject", "Converts JSON text into PowerShell objects."),
            Command("ConvertTo-Json", Utility, TypeSymbol.String, "string", "Converts objects into JSON text."),
            Command("ConvertFrom-Csv", Utility, TypeSymbol.Any, "PSObject", "Converts CSV text into objects."),
            Command("ConvertTo-Csv", Utility, TypeSymbol.String, "string", "Converts objects into CSV text."),
            Command("Out-String", Utility, TypeSymbol.String, "string", "Sends input objects to a string."),
            Command("Out-File", Utility, TypeSymbol.Null, "void", "Sends output to a file."),
            Command("Out-Null", Utility, TypeSymbol.Null, "void", "Hides output instead of sending it down the pipeline."),
            Command("Format-Table", Utility, TypeSymbol.Any, "FormatEntryData", "Formats output as a table."),
            Command("Format-List", Utility, TypeSymbol.Any, "FormatEntryData", "Formats output as a list of properties."),
            Command("Invoke-RestMethod", Utility, TypeSymbol.Any, "object", "Sends an HTTP or HTTPS request to a RESTful web service."),
            Command("Invoke-WebRequest", Utility, TypeSymbol.Any, "BasicHtmlWebResponseObject", "Gets content from a web page on the internet."),
            Command("Get-Variable", Utility, TypeSymbol.Any, "PSVariable", "Gets variables in the current console."),
            Command("Set-Variable", Utility, TypeSymbol.Null, "void", "Sets a variable's value."),
            Command("New-Variable", Utility, TypeSymbol.Any, "PSVariable", "Creates a new variable."),
            Command("Remove-Variable", Utility, TypeSymbol.Null, "void", "Deletes a variable and its value."),
            Command("Clear-Variable", Utility, TypeSymbol.Null, "void", "Deletes a variable's value."),
            Command("Start-Sleep", Utility, TypeSymbol.Null, "void", "Suspends activity for a specified period of time."),
            Command("Get-Credential", Security, TypeSymbol.Any, "PSCredential", "Gets a credential object based on a user name and password."),
            Command("ConvertTo-SecureString", Security, TypeSymbol.Any, "SecureString", "Converts encrypted standard strings into secure strings."),
            Command("ConvertFrom-SecureString", Security, TypeSymbol.String, "string", "Converts a secure string into an encrypted standard string."),
        };

    private static readonly FrozenDictionary<string, BuiltInCommandDefinition> Commands = CreateCommands();

    public static bool TryGet(string name, out BuiltInCommandDefinition definition) =>
        Commands.TryGetValue(name, out definition!);

    public static int Count => Commands.Count;

    public static IEnumerable<BuiltInCommandDefinition> Definitions => Commands.Values;

    public static string SelectSyntax(BuiltInCommandDefinition command, IReadOnlyList<string> arguments)
    {
        var parameterSets = SplitParameterSets(command.Name, command.Syntax);
        if (parameterSets.Count == 1)
        {
            return command.Syntax;
        }

        foreach (var argument in arguments)
        {
            if (argument.Length < 2 || argument[0] != '-')
            {
                continue;
            }

            var matchingSets = parameterSets
                .Where(parameterSet => ContainsParameter(parameterSet, argument))
                .ToList();
            if (matchingSets.Count == 1)
            {
                return matchingSets[0];
            }

            if (matchingSets.Count > 1)
            {
                parameterSets = matchingSets;
            }
        }

        return parameterSets[0];
    }

    private static FrozenDictionary<string, BuiltInCommandDefinition> CreateCommands()
    {
        var commands = new Dictionary<string, BuiltInCommandDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (var command in BuiltInCommandCatalogLoader.Load())
        {
            commands[command.Name] = command;
        }

        foreach (var command in Overrides)
        {
            commands[command.Name] = commands.TryGetValue(command.Name, out var baseline) &&
                command.Syntax.Equals(command.Name, StringComparison.OrdinalIgnoreCase)
                    ? command with { Syntax = baseline.Synopsis }
                    : command;
        }

        foreach (var alias in CreateAliases())
        {
            commands[alias.Name] = alias;
        }

        return commands.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    private static List<string> SplitParameterSets(string commandName, string syntax)
    {
        var separator = $" {commandName} ";
        var parameterSets = new List<string>();
        var start = 0;
        while (true)
        {
            var separatorIndex = syntax.IndexOf(separator, start, StringComparison.OrdinalIgnoreCase);
            if (separatorIndex < 0)
            {
                parameterSets.Add(syntax[start..]);
                return parameterSets;
            }

            parameterSets.Add(syntax[start..separatorIndex]);
            start = separatorIndex + 1;
        }
    }

    private static bool ContainsParameter(string syntax, string argument)
    {
        var parameterName = argument.AsSpan(1);
        var searchStart = 0;
        while ((searchStart = syntax.IndexOf('-', searchStart)) >= 0)
        {
            var nameStart = searchStart + 1;
            var nameEnd = nameStart;
            while (nameEnd < syntax.Length && (char.IsLetterOrDigit(syntax[nameEnd]) || syntax[nameEnd] == '_'))
            {
                nameEnd++;
            }

            if (syntax.AsSpan(nameStart, nameEnd - nameStart).Equals(parameterName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            searchStart = nameEnd;
        }

        return false;
    }

    private static BuiltInCommandDefinition Command(
        string name,
        string module,
        TypeSymbol inferenceType,
        string outputType,
        string synopsis,
        string? syntax = null) =>
        new(name, "Cmdlet", module, inferenceType, outputType, synopsis, syntax ?? name);

    private static IEnumerable<BuiltInCommandDefinition> CreateAliases()
    {
        yield return Alias("cd", "Set-Location");
        yield return Alias("chdir", "Set-Location");
        yield return Alias("sl", "Set-Location");
        yield return Alias("pwd", "Get-Location");
        yield return Alias("ls", "Get-ChildItem");
        yield return Alias("dir", "Get-ChildItem");
        yield return Alias("gci", "Get-ChildItem");
        yield return Alias("cat", "Get-Content");
        yield return Alias("type", "Get-Content");
        yield return Alias("gc", "Get-Content");
        yield return Alias("cp", "Copy-Item");
        yield return Alias("copy", "Copy-Item");
        yield return Alias("mv", "Move-Item");
        yield return Alias("move", "Move-Item");
        yield return Alias("rm", "Remove-Item");
        yield return Alias("del", "Remove-Item");
        yield return Alias("erase", "Remove-Item");
        yield return Alias("echo", "Write-Output");
        yield return Alias("write", "Write-Output");
        yield return Alias("sleep", "Start-Sleep");
    }

    private static BuiltInCommandDefinition Alias(string name, string target)
    {
        var targetCommand = CommandsUnderConstruction(target);
        return new BuiltInCommandDefinition(
            name,
            "Alias",
            targetCommand.Module,
            targetCommand.InferenceType,
            targetCommand.OutputType,
            $"Alias for {target}.",
            $"{name} -> {target}");
    }

    private static BuiltInCommandDefinition CommandsUnderConstruction(string target) => target switch
    {
        "Set-Location" => Command(target, Management, TypeSymbol.Null, "void", string.Empty),
        "Get-Location" => Command(target, Management, TypeSymbol.Any, "PathInfo", string.Empty),
        "Get-ChildItem" => Command(target, Management, TypeSymbol.Any, "object", string.Empty),
        "Get-Content" => Command(target, Management, TypeSymbol.Any, "object", string.Empty),
        "Copy-Item" => Command(target, Management, TypeSymbol.Any, "object", string.Empty),
        "Move-Item" => Command(target, Management, TypeSymbol.Any, "object", string.Empty),
        "Remove-Item" => Command(target, Management, TypeSymbol.Null, "void", string.Empty),
        "Write-Output" => Command(target, Utility, TypeSymbol.Any, "object", string.Empty),
        "Start-Sleep" => Command(target, Utility, TypeSymbol.Null, "void", string.Empty),
        _ => throw new InvalidOperationException($"Unknown alias target '{target}'."),
    };
}
