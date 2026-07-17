using System.Text.Json;

namespace Pwr.LanguageServer;

public static class LanguageServerHost
{
    public static async Task<int> RunAsync(
        Stream input,
        Stream output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        await using var connection = new LspConnection(input, output);
        var documents = new Dictionary<string, DocumentState>(StringComparer.Ordinal);
        var shutdownRequested = false;

        while (!cancellationToken.IsCancellationRequested)
        {
            IncomingMessage? message;
            try
            {
                message = await connection.ReadAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return 0;
            }
            catch (JsonException exception)
            {
                await error.WriteLineAsync($"Ignored malformed JSON-RPC payload: {exception.Message}").ConfigureAwait(false);
                await WriteErrorAsync(
                    connection,
                    new JsonRpcId(JsonRpcIdKind.Null, 0, null),
                    -32700,
                    "Parse error",
                    cancellationToken).ConfigureAwait(false);
                continue;
            }
            catch (Exception exception) when (exception is InvalidDataException or EndOfStreamException or IOException)
            {
                await error.WriteLineAsync($"Ignored malformed LSP input: {exception.Message}").ConfigureAwait(false);
                return 0;
            }

            if (message is null)
            {
                return 0;
            }

            try
            {
                switch (message.Method)
                {
                    case "initialize":
                        if (message.Id is { } initializeId)
                        {
                            await WriteInitializeResponseAsync(connection, initializeId, cancellationToken).ConfigureAwait(false);
                        }
                        break;
                    case "initialized":
                    case "$/cancelRequest":
                    case "workspace/didChangeConfiguration":
                        break;
                    case "textDocument/didOpen":
                        await DidOpenAsync(connection, documents, message, error, cancellationToken).ConfigureAwait(false);
                        break;
                    case "textDocument/didChange":
                        await DidChangeAsync(connection, documents, message, error, cancellationToken).ConfigureAwait(false);
                        break;
                    case "textDocument/didSave":
                        await DidSaveAsync(connection, documents, message, error, cancellationToken).ConfigureAwait(false);
                        break;
                    case "textDocument/didClose":
                        await DidCloseAsync(connection, documents, message, cancellationToken).ConfigureAwait(false);
                        break;
                    case "textDocument/hover":
                        if (message.Id is { } hoverId)
                        {
                            await HoverAsync(connection, documents, message, hoverId, cancellationToken).ConfigureAwait(false);
                        }
                        break;
                    case "textDocument/definition":
                        if (message.Id is { } definitionId)
                        {
                            await DefinitionAsync(connection, documents, message, definitionId, cancellationToken).ConfigureAwait(false);
                        }
                        break;
                    case "textDocument/completion":
                        if (message.Id is { } completionId)
                        {
                            await CompletionAsync(connection, documents, message, completionId, cancellationToken).ConfigureAwait(false);
                        }
                        break;
                    case "textDocument/inlayHint":
                        if (message.Id is { } inlayHintId)
                        {
                            await InlayHintAsync(connection, documents, message, inlayHintId, cancellationToken).ConfigureAwait(false);
                        }
                        break;
                    case "shutdown":
                        shutdownRequested = true;
                        if (message.Id is { } shutdownId)
                        {
                            await WriteResultAsync(connection, shutdownId, static writer => writer.WriteNullValue(), cancellationToken).ConfigureAwait(false);
                        }
                        break;
                    case "exit":
                        return shutdownRequested ? 0 : 1;
                    default:
                        if (message.Id is { } unknownId)
                        {
                            await WriteErrorAsync(connection, unknownId, -32601, $"Method not found: {message.Method}", cancellationToken).ConfigureAwait(false);
                        }
                        break;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return 0;
            }
            catch (Exception exception)
            {
                await error.WriteLineAsync($"Contained LSP message failure: {exception}").ConfigureAwait(false);
                if (message.Id is { } id)
                {
                    await WriteErrorAsync(connection, id, -32602, "Invalid request", cancellationToken).ConfigureAwait(false);
                }
            }
        }

        return 0;
    }

    private static async Task DidOpenAsync(
        LspConnection connection,
        Dictionary<string, DocumentState> documents,
        IncomingMessage message,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        var uri = Require(message.Uri, "uri");
        var text = Require(message.Text, "text");
        var analysis = await AnalyzeSafelyAsync(uri, text, error).ConfigureAwait(false);
        documents[uri] = new DocumentState(text, message.Version, analysis);
        await PublishDiagnosticsAsync(connection, uri, analysis.Diagnostics, cancellationToken).ConfigureAwait(false);
    }

    private static async Task DidChangeAsync(
        LspConnection connection,
        Dictionary<string, DocumentState> documents,
        IncomingMessage message,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        var uri = Require(message.Uri, "uri");
        var text = Require(message.Text, "text");
        if (documents.TryGetValue(uri, out var current) && message.Version < current.Version)
        {
            return;
        }

        var analysis = await AnalyzeSafelyAsync(uri, text, error).ConfigureAwait(false);
        documents[uri] = new DocumentState(text, message.Version, analysis);
        await PublishDiagnosticsAsync(connection, uri, analysis.Diagnostics, cancellationToken).ConfigureAwait(false);
    }

    private static async Task DidSaveAsync(
        LspConnection connection,
        Dictionary<string, DocumentState> documents,
        IncomingMessage message,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        var uri = Require(message.Uri, "uri");
        if (message.Text is { } text)
        {
            var version = documents.TryGetValue(uri, out var current) ? current.Version : 0;
            var analysis = await AnalyzeSafelyAsync(uri, text, error).ConfigureAwait(false);
            documents[uri] = new DocumentState(text, version, analysis);
        }

        if (documents.TryGetValue(uri, out var state))
        {
            await PublishDiagnosticsAsync(connection, uri, state.Analysis.Diagnostics, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task DidCloseAsync(
        LspConnection connection,
        Dictionary<string, DocumentState> documents,
        IncomingMessage message,
        CancellationToken cancellationToken)
    {
        var uri = Require(message.Uri, "uri");
        documents.Remove(uri);
        await PublishDiagnosticsAsync(connection, uri, [], cancellationToken).ConfigureAwait(false);
    }

    private static async Task<DocumentAnalysis> AnalyzeSafelyAsync(
        string uri,
        string text,
        TextWriter error)
    {
        try
        {
            return DocumentAnalyzer.AnalyzeDocument(uri, text);
        }
        catch (Exception exception)
        {
            await error.WriteLineAsync($"Contained parser failure for {uri}: {exception}").ConfigureAwait(false);
            return DocumentAnalysis.Failed(
                new LspDiagnostic(
                    new LspRange(new LspPosition(0, 0), new LspPosition(0, 0)),
                    1,
                    "pwr",
                    "PWR9999",
                    "PWR could not analyze this document. The language server is still running."));
        }
    }

    private static ValueTask HoverAsync(
        LspConnection connection,
        IReadOnlyDictionary<string, DocumentState> documents,
        IncomingMessage message,
        JsonRpcId id,
        CancellationToken cancellationToken)
    {
        var uri = Require(message.Uri, "uri");
        var hover = message.Line >= 0 && message.Character >= 0 && documents.TryGetValue(uri, out var state)
            ? state.Analysis.GetHover(new LspPosition(message.Line, message.Character))
            : null;
        return WriteResultAsync(connection, id, writer => WriteHover(writer, hover), cancellationToken);
    }

    private static ValueTask InlayHintAsync(
        LspConnection connection,
        IReadOnlyDictionary<string, DocumentState> documents,
        IncomingMessage message,
        JsonRpcId id,
        CancellationToken cancellationToken)
    {
        var uri = Require(message.Uri, "uri");
        var hints = documents.TryGetValue(uri, out var state)
            ? state.Analysis.InlayHints
            : [];
        return WriteResultAsync(connection, id, writer =>
        {
            writer.WriteStartArray();
            foreach (var hint in hints)
            {
                if (IsInRequestedRange(hint.Position, message))
                {
                    WriteInlayHint(writer, hint);
                }
            }
            writer.WriteEndArray();
        }, cancellationToken);
    }

    private static ValueTask DefinitionAsync(
        LspConnection connection,
        IReadOnlyDictionary<string, DocumentState> documents,
        IncomingMessage message,
        JsonRpcId id,
        CancellationToken cancellationToken)
    {
        var uri = Require(message.Uri, "uri");
        var definition = message.Line >= 0 && message.Character >= 0 && documents.TryGetValue(uri, out var state)
            ? state.Analysis.GetDefinition(new LspPosition(message.Line, message.Character), uri)
            : null;
        return WriteResultAsync(connection, id, writer => WriteLocation(writer, definition), cancellationToken);
    }

    private static ValueTask CompletionAsync(
        LspConnection connection,
        IReadOnlyDictionary<string, DocumentState> documents,
        IncomingMessage message,
        JsonRpcId id,
        CancellationToken cancellationToken)
    {
        var uri = Require(message.Uri, "uri");
        var items = message.Line >= 0 && message.Character >= 0 && documents.TryGetValue(uri, out var state)
            ? CompletionProvider.GetCompletions(state.Text, state.Analysis, new LspPosition(message.Line, message.Character))
            : [];
        return WriteResultAsync(connection, id, writer =>
        {
            writer.WriteStartArray();
            foreach (var item in items)
            {
                writer.WriteStartObject();
                writer.WriteString("label", item.Label);
                writer.WriteNumber("kind", item.Kind);
                if (item.Detail is not null)
                {
                    writer.WriteString("detail", item.Detail);
                }

                if (item.Documentation is not null)
                {
                    writer.WritePropertyName("documentation");
                    writer.WriteStartObject();
                    writer.WriteString("kind", "markdown");
                    writer.WriteString("value", item.Documentation);
                    writer.WriteEndObject();
                }

                if (item.TextEditRange is not null && item.NewText is not null)
                {
                    writer.WritePropertyName("textEdit");
                    writer.WriteStartObject();
                    writer.WritePropertyName("range");
                    WriteRange(writer, item.TextEditRange);
                    writer.WriteString("newText", item.NewText);
                    writer.WriteEndObject();
                }

                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }, cancellationToken);
    }

    private static ValueTask PublishDiagnosticsAsync(
        LspConnection connection,
        string uri,
        IReadOnlyList<LspDiagnostic> diagnostics,
        CancellationToken cancellationToken) =>
        connection.WriteAsync(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("jsonrpc", "2.0");
            writer.WriteString("method", "textDocument/publishDiagnostics");
            writer.WritePropertyName("params");
            writer.WriteStartObject();
            writer.WriteString("uri", uri);
            writer.WritePropertyName("diagnostics");
            writer.WriteStartArray();
            foreach (var diagnostic in diagnostics)
            {
                WriteDiagnostic(writer, diagnostic);
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndObject();
        }, cancellationToken);

    private static ValueTask WriteInitializeResponseAsync(
        LspConnection connection,
        JsonRpcId id,
        CancellationToken cancellationToken) =>
        WriteResultAsync(connection, id, static writer =>
        {
            writer.WriteStartObject();
            writer.WritePropertyName("capabilities");
            writer.WriteStartObject();
            writer.WriteBoolean("hoverProvider", true);
            writer.WriteBoolean("definitionProvider", true);
            writer.WriteBoolean("inlayHintProvider", true);
            writer.WritePropertyName("completionProvider");
            writer.WriteStartObject();
            writer.WritePropertyName("triggerCharacters");
            writer.WriteStartArray();
            writer.WriteStringValue("$");
            writer.WriteStringValue("-");
            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WritePropertyName("textDocumentSync");
            writer.WriteStartObject();
            writer.WriteBoolean("openClose", true);
            writer.WriteNumber("change", 1);
            writer.WritePropertyName("save");
            writer.WriteStartObject();
            writer.WriteBoolean("includeText", true);
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WritePropertyName("serverInfo");
            writer.WriteStartObject();
            writer.WriteString("name", "PWR Language Server");
            writer.WriteString("version", "0.1.0");
            writer.WriteEndObject();
            writer.WriteEndObject();
        }, cancellationToken);

    private static ValueTask WriteResultAsync(
        LspConnection connection,
        JsonRpcId id,
        Action<Utf8JsonWriter> writeResult,
        CancellationToken cancellationToken) =>
        connection.WriteAsync(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("jsonrpc", "2.0");
            writer.WritePropertyName("id");
            id.Write(writer);
            writer.WritePropertyName("result");
            writeResult(writer);
            writer.WriteEndObject();
        }, cancellationToken);

    private static ValueTask WriteErrorAsync(
        LspConnection connection,
        JsonRpcId id,
        int code,
        string message,
        CancellationToken cancellationToken) =>
        connection.WriteAsync(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("jsonrpc", "2.0");
            writer.WritePropertyName("id");
            id.Write(writer);
            writer.WritePropertyName("error");
            writer.WriteStartObject();
            writer.WriteNumber("code", code);
            writer.WriteString("message", message);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }, cancellationToken);

    private static void WriteDiagnostic(Utf8JsonWriter writer, LspDiagnostic diagnostic)
    {
        writer.WriteStartObject();
        writer.WritePropertyName("range");
        writer.WriteStartObject();
        WritePosition(writer, "start", diagnostic.Range.Start);
        WritePosition(writer, "end", diagnostic.Range.End);
        writer.WriteEndObject();
        writer.WriteNumber("severity", diagnostic.Severity);
        writer.WriteString("source", diagnostic.Source);
        writer.WriteString("code", diagnostic.Code);
        writer.WriteString("message", diagnostic.Message);
        writer.WriteEndObject();
    }

    private static void WriteHover(Utf8JsonWriter writer, LspHover? hover)
    {
        if (hover is null)
        {
            writer.WriteNullValue();
            return;
        }

        writer.WriteStartObject();
        writer.WritePropertyName("contents");
        writer.WriteStartObject();
        writer.WriteString("kind", "markdown");
        writer.WriteString("value", hover.Value);
        writer.WriteEndObject();
        writer.WritePropertyName("range");
        WriteRange(writer, hover.Range);
        writer.WriteEndObject();
    }

    private static void WriteInlayHint(Utf8JsonWriter writer, LspInlayHint hint)
    {
        writer.WriteStartObject();
        WritePosition(writer, "position", hint.Position);
        writer.WriteString("label", hint.Label);
        writer.WriteNumber("kind", hint.Kind);
        writer.WriteBoolean("paddingLeft", true);
        writer.WriteEndObject();
    }

    private static void WriteLocation(Utf8JsonWriter writer, LspLocation? location)
    {
        if (location is null)
        {
            writer.WriteNullValue();
            return;
        }

        writer.WriteStartObject();
        writer.WriteString("uri", location.Uri);
        writer.WritePropertyName("range");
        WriteRange(writer, location.Range);
        writer.WriteEndObject();
    }

    private static void WriteRange(Utf8JsonWriter writer, LspRange range)
    {
        writer.WriteStartObject();
        WritePosition(writer, "start", range.Start);
        WritePosition(writer, "end", range.End);
        writer.WriteEndObject();
    }

    private static void WritePosition(Utf8JsonWriter writer, string name, LspPosition position)
    {
        writer.WritePropertyName(name);
        writer.WriteStartObject();
        writer.WriteNumber("line", position.Line);
        writer.WriteNumber("character", position.Character);
        writer.WriteEndObject();
    }

    private static string Require(string? value, string propertyName)
    {
        if (value is null)
        {
            throw new JsonException($"'{propertyName}' must be a string.");
        }

        return value;
    }

    private static bool IsInRequestedRange(LspPosition position, IncomingMessage message)
    {
        if (message.Line < 0 || message.Character < 0 || message.EndLine < 0 || message.EndCharacter < 0)
        {
            return true;
        }

        return Compare(position, new LspPosition(message.Line, message.Character)) >= 0 &&
            Compare(position, new LspPosition(message.EndLine, message.EndCharacter)) <= 0;
    }

    private static int Compare(LspPosition left, LspPosition right)
    {
        var line = left.Line.CompareTo(right.Line);
        return line != 0 ? line : left.Character.CompareTo(right.Character);
    }

    private sealed record DocumentState(string Text, int Version, DocumentAnalysis Analysis);
}
