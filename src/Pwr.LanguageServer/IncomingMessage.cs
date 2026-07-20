using System.Text.Json;

namespace Pwr.LanguageServer;

public enum JsonRpcIdKind : byte
{
    Null,
    Number,
    String,
}

public readonly record struct JsonRpcId(JsonRpcIdKind Kind, long Number, string? Text)
{
    public void Write(Utf8JsonWriter writer)
    {
        switch (Kind)
        {
            case JsonRpcIdKind.Null:
                writer.WriteNullValue();
                break;
            case JsonRpcIdKind.Number:
                writer.WriteNumberValue(Number);
                break;
            case JsonRpcIdKind.String:
                writer.WriteStringValue(Text);
                break;
            default:
                throw new InvalidOperationException($"Unknown JSON-RPC ID kind {Kind}.");
        }
    }
}

public sealed record IncomingMessage(
    string Method,
    JsonRpcId? Id,
    string? Uri,
    string? Text,
    int Version,
    int Line,
    int Character,
    int EndLine,
    int EndCharacter,
    string? NewName,
    string? Query,
    bool IncludeDeclaration,
    string? Data)
{
    public static IncomingMessage Parse(ReadOnlySpan<byte> utf8)
    {
        var reader = new Utf8JsonReader(utf8, new JsonReaderOptions
        {
            AllowTrailingCommas = false,
            CommentHandling = JsonCommentHandling.Disallow,
            MaxDepth = 128,
        });
        string? method = null;
        string? uri = null;
        string? text = null;
        JsonRpcId? id = null;
        var version = 0;
        var line = -1;
        var character = -1;
        var endLine = -1;
        var endCharacter = -1;
        var pendingLine = -1;
        var positionCount = 0;
        string? newName = null;
        string? query = null;
        var includeDeclaration = true;
        string? data = null;
        var sawRoot = false;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.StartObject && reader.CurrentDepth == 0)
            {
                sawRoot = true;
                continue;
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                continue;
            }

            var isRootProperty = reader.CurrentDepth == 1;
            if (isRootProperty && reader.ValueTextEquals("method"u8))
            {
                method = ReadString(ref reader, "method");
            }
            else if (isRootProperty && reader.ValueTextEquals("id"u8))
            {
                id = ReadId(ref reader);
            }
            else if (reader.ValueTextEquals("uri"u8))
            {
                uri = ReadString(ref reader, "uri");
            }
            else if (reader.ValueTextEquals("text"u8))
            {
                text = ReadString(ref reader, "text");
            }
            else if (reader.ValueTextEquals("newName"u8))
            {
                newName = ReadString(ref reader, "newName");
            }
            else if (reader.ValueTextEquals("query"u8))
            {
                query = ReadString(ref reader, "query");
            }
            else if (reader.ValueTextEquals("data"u8))
            {
                data = ReadString(ref reader, "data");
            }
            else if (reader.ValueTextEquals("includeDeclaration"u8))
            {
                if (!reader.Read() || reader.TokenType is not (JsonTokenType.True or JsonTokenType.False))
                {
                    throw new JsonException("'includeDeclaration' must be a Boolean.");
                }
                includeDeclaration = reader.GetBoolean();
            }
            else if (reader.ValueTextEquals("version"u8))
            {
                if (!reader.Read())
                {
                    throw new JsonException("'version' has no value.");
                }

                if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var documentVersion))
                {
                    version = documentVersion;
                }
            }
            else if (reader.ValueTextEquals("line"u8))
            {
                pendingLine = ReadInt32(ref reader, "line");
            }
            else if (reader.ValueTextEquals("character"u8))
            {
                var nextCharacter = ReadInt32(ref reader, "character");
                if (positionCount++ == 0)
                {
                    line = pendingLine;
                    character = nextCharacter;
                }
                else
                {
                    endLine = pendingLine;
                    endCharacter = nextCharacter;
                }
            }
        }

        if (!sawRoot || string.IsNullOrEmpty(method))
        {
            throw new JsonException("JSON-RPC message must be an object with a method.");
        }

        return new IncomingMessage(method, id, uri, text, version, line, character, endLine, endCharacter,
            newName, query, includeDeclaration, data);
    }

    private static string ReadString(ref Utf8JsonReader reader, string name)
    {
        if (!reader.Read() || reader.TokenType != JsonTokenType.String)
        {
            throw new JsonException($"'{name}' must be a string.");
        }

        return reader.GetString() ?? string.Empty;
    }

    private static int ReadInt32(ref Utf8JsonReader reader, string name)
    {
        if (!reader.Read() || reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out var value))
        {
            throw new JsonException($"'{name}' must be a 32-bit integer.");
        }

        return value;
    }

    private static JsonRpcId ReadId(ref Utf8JsonReader reader)
    {
        if (!reader.Read())
        {
            throw new JsonException("'id' has no value.");
        }

        return reader.TokenType switch
        {
            JsonTokenType.Null => new JsonRpcId(JsonRpcIdKind.Null, 0, null),
            JsonTokenType.Number when reader.TryGetInt64(out var number) =>
                new JsonRpcId(JsonRpcIdKind.Number, number, null),
            JsonTokenType.String => new JsonRpcId(JsonRpcIdKind.String, 0, reader.GetString()),
            _ => throw new JsonException("'id' must be an integer, string, or null."),
        };
    }
}
