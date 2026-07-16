using System.Text.Json;
using Pwr.Language.Semantics;

namespace Pwr.LanguageServer;

internal static class BuiltInCommandCatalogLoader
{
    public static IReadOnlyList<BuiltInCommandDefinition> Load()
    {
        try
        {
            using var stream = typeof(BuiltInCommandCatalogLoader).Assembly
                .GetManifestResourceStream("Pwr.LanguageServer.BuiltInCommands.json");
            if (stream is null || stream.Length > int.MaxValue)
            {
                return [];
            }

            var utf8 = new byte[(int)stream.Length];
            stream.ReadExactly(utf8);
            return Parse(utf8);
        }
        catch (Exception exception) when (exception is IOException or JsonException)
        {
            // Rich overrides still provide a safe minimum if an embedded catalog is damaged.
            return [];
        }
    }

    private static List<BuiltInCommandDefinition> Parse(ReadOnlySpan<byte> utf8)
    {
        var definitions = new List<BuiltInCommandDefinition>(512);
        var reader = new Utf8JsonReader(utf8, new JsonReaderOptions
        {
            AllowTrailingCommas = false,
            CommentHandling = JsonCommentHandling.Disallow,
            MaxDepth = 8,
        });
        string? property = null;
        string? name = null;
        string? kind = null;
        string? module = null;
        string? outputType = null;
        string? synopsis = null;
        string? syntax = null;

        while (reader.Read())
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.StartObject:
                    name = null;
                    kind = null;
                    module = null;
                    outputType = null;
                    synopsis = null;
                    syntax = null;
                    break;
                case JsonTokenType.PropertyName:
                    property = reader.GetString();
                    break;
                case JsonTokenType.String:
                    var value = reader.GetString() ?? string.Empty;
                    switch (property)
                    {
                        case "name": name = value; break;
                        case "kind": kind = value; break;
                        case "module": module = value; break;
                        case "outputType": outputType = NormalizeOutputType(value); break;
                        case "synopsis": synopsis = value; break;
                        case "syntax": syntax = value; break;
                    }
                    break;
                case JsonTokenType.EndObject when name is not null:
                    var displayType = outputType ?? "object";
                    definitions.Add(new BuiltInCommandDefinition(
                        name,
                        kind ?? "Cmdlet",
                        module ?? "PowerShell",
                        GetInferenceType(displayType),
                        displayType,
                        synopsis ?? "Built-in PowerShell command.",
                        syntax ?? name));
                    break;
            }
        }

        return definitions;
    }

    private static TypeSymbol GetInferenceType(string outputType) => outputType switch
    {
        "string" => TypeSymbol.String,
        "bool" => TypeSymbol.Bool,
        "int" or "long" => TypeSymbol.Int,
        "void" => TypeSymbol.Null,
        _ => TypeSymbol.Any,
    };

    private static string NormalizeOutputType(string outputType) => outputType switch
    {
        "String" => "string",
        "Boolean" => "bool",
        "Int16" or "Int32" => "int",
        "Int64" => "long",
        "Object" => "object",
        _ => outputType,
    };
}
