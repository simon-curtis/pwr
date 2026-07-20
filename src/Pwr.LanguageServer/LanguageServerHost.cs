using System.Text.Json;

namespace Pwr.LanguageServer;

internal sealed record DocumentState(string Text, int Version, DocumentAnalysis Analysis);

public static class LanguageServerHost
{
    private static readonly string[] SemanticTokenTypes =
        ["keyword", "variable", "function", "property", "string", "comment", "number"];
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
                    case "textDocument/references":
                        await HandleEditorRequestAsync(connection, documents, message, EditorRequest.References, cancellationToken).ConfigureAwait(false);
                        break;
                    case "textDocument/rename":
                        await HandleEditorRequestAsync(connection, documents, message, EditorRequest.Rename, cancellationToken).ConfigureAwait(false);
                        break;
                    case "textDocument/prepareRename":
                        await HandleEditorRequestAsync(connection, documents, message, EditorRequest.PrepareRename, cancellationToken).ConfigureAwait(false);
                        break;
                    case "textDocument/documentSymbol":
                        await HandleEditorRequestAsync(connection, documents, message, EditorRequest.DocumentSymbols, cancellationToken).ConfigureAwait(false);
                        break;
                    case "workspace/symbol":
                        await HandleEditorRequestAsync(connection, documents, message, EditorRequest.WorkspaceSymbols, cancellationToken).ConfigureAwait(false);
                        break;
                    case "textDocument/signatureHelp":
                        await HandleEditorRequestAsync(connection, documents, message, EditorRequest.SignatureHelp, cancellationToken).ConfigureAwait(false);
                        break;
                    case "textDocument/semanticTokens/full":
                        await HandleEditorRequestAsync(connection, documents, message, EditorRequest.SemanticTokens, cancellationToken).ConfigureAwait(false);
                        break;
                    case "textDocument/formatting":
                        await HandleEditorRequestAsync(connection, documents, message, EditorRequest.Formatting, cancellationToken).ConfigureAwait(false);
                        break;
                    case "textDocument/codeAction":
                        await HandleEditorRequestAsync(connection, documents, message, EditorRequest.CodeActions, cancellationToken).ConfigureAwait(false);
                        break;
                    case "textDocument/foldingRange":
                        await HandleEditorRequestAsync(connection, documents, message, EditorRequest.FoldingRanges, cancellationToken).ConfigureAwait(false);
                        break;
                    case "textDocument/prepareCallHierarchy":
                        await HandleEditorRequestAsync(connection, documents, message, EditorRequest.PrepareCallHierarchy, cancellationToken).ConfigureAwait(false);
                        break;
                    case "callHierarchy/incomingCalls":
                        await HandleEditorRequestAsync(connection, documents, message, EditorRequest.IncomingCalls, cancellationToken).ConfigureAwait(false);
                        break;
                    case "callHierarchy/outgoingCalls":
                        await HandleEditorRequestAsync(connection, documents, message, EditorRequest.OutgoingCalls, cancellationToken).ConfigureAwait(false);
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
        Dictionary<string, DocumentState> documents,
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
        Dictionary<string, DocumentState> documents,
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
        Dictionary<string, DocumentState> documents,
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
        Dictionary<string, DocumentState> documents,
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

    private static ValueTask HandleEditorRequestAsync(
        LspConnection connection,
        Dictionary<string, DocumentState> documents,
        IncomingMessage message,
        EditorRequest request,
        CancellationToken cancellationToken)
    {
        if (message.Id is not { } id) return ValueTask.CompletedTask;
        var uri = message.Uri ?? string.Empty;
        documents.TryGetValue(uri, out var state);
        var position = new LspPosition(message.Line, message.Character);
        return WriteResultAsync(connection, id, writer =>
        {
            switch (request)
            {
                case EditorRequest.References:
                    WriteLocations(writer, state is null ? [] : EditorFeatureProvider.FindReferences(state.Analysis, position, message.IncludeDeclaration), uri);
                    break;
                case EditorRequest.Rename:
                    WriteWorkspaceEdit(writer, uri, state is null ? [] : EditorFeatureProvider.Rename(state.Analysis, position, message.NewName ?? string.Empty));
                    break;
                case EditorRequest.PrepareRename:
                    WritePrepareRename(writer, state is null ? null : EditorFeatureProvider.FindRenameTarget(state.Analysis, position));
                    break;
                case EditorRequest.DocumentSymbols:
                    WriteDocumentSymbols(writer, state is null ? [] : EditorFeatureProvider.GetDocumentSymbols(state.Analysis));
                    break;
                case EditorRequest.WorkspaceSymbols:
                    WriteWorkspaceSymbols(writer, documents, message.Query ?? string.Empty);
                    break;
                case EditorRequest.SignatureHelp:
                    WriteSignatureHelp(writer, state is null ? null : EditorFeatureProvider.GetSignature(state.Analysis, position));
                    break;
                case EditorRequest.SemanticTokens:
                    WriteSemanticTokens(writer, state is null ? [] : EditorFeatureProvider.GetSemanticTokens(state.Text, state.Analysis));
                    break;
                case EditorRequest.Formatting:
                    WriteTextEdits(writer, state is null ? [] : EditorFeatureProvider.Format(state.Text));
                    break;
                case EditorRequest.CodeActions:
                    WriteCodeActions(writer, uri, state);
                    break;
                case EditorRequest.FoldingRanges:
                    WriteFoldingRanges(writer, state is null ? [] : EditorFeatureProvider.GetFoldingRanges(state.Text));
                    break;
                case EditorRequest.PrepareCallHierarchy:
                    WriteCallItems(writer, state is null ? [] : EditorFeatureProvider.PrepareCallHierarchy(state.Analysis, uri, position));
                    break;
                case EditorRequest.IncomingCalls:
                    WriteCalls(writer, EditorFeatureProvider.GetIncomingCalls(documents, message.Data ?? string.Empty), incoming: true);
                    break;
                case EditorRequest.OutgoingCalls:
                    WriteCalls(writer, state is null ? [] : EditorFeatureProvider.GetOutgoingCalls(state.Analysis, state.Text, uri, position), incoming: false);
                    break;
            }
        }, cancellationToken);
    }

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
            writer.WriteBoolean("referencesProvider", true);
            writer.WritePropertyName("renameProvider");
            writer.WriteStartObject();
            writer.WriteBoolean("prepareProvider", true);
            writer.WriteEndObject();
            writer.WriteBoolean("documentSymbolProvider", true);
            writer.WriteBoolean("workspaceSymbolProvider", true);
            writer.WritePropertyName("signatureHelpProvider");
            writer.WriteStartObject(); writer.WritePropertyName("triggerCharacters"); writer.WriteStartArray();
            writer.WriteStringValue(" "); writer.WriteStringValue("-"); writer.WriteStringValue(","); writer.WriteEndArray(); writer.WriteEndObject();
            writer.WritePropertyName("semanticTokensProvider"); writer.WriteStartObject();
            writer.WritePropertyName("legend"); writer.WriteStartObject(); writer.WritePropertyName("tokenTypes"); writer.WriteStartArray();
            foreach (var tokenType in SemanticTokenTypes) writer.WriteStringValue(tokenType);
            writer.WriteEndArray(); writer.WritePropertyName("tokenModifiers"); writer.WriteStartArray(); writer.WriteEndArray(); writer.WriteEndObject();
            writer.WriteBoolean("full", true); writer.WriteEndObject();
            writer.WriteBoolean("documentFormattingProvider", true);
            writer.WriteBoolean("codeActionProvider", true);
            writer.WriteBoolean("foldingRangeProvider", true);
            writer.WriteBoolean("callHierarchyProvider", true);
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

    private static void WriteLocations(Utf8JsonWriter writer, IReadOnlyList<SymbolOccurrence> occurrences, string uri)
    { writer.WriteStartArray(); foreach (var occurrence in occurrences) WriteLocation(writer, new(uri, occurrence.Range)); writer.WriteEndArray(); }

    private static void WriteTextEdits(Utf8JsonWriter writer, IReadOnlyList<LspTextEdit> edits)
    { writer.WriteStartArray(); foreach (var edit in edits) { writer.WriteStartObject(); writer.WritePropertyName("range"); WriteRange(writer, edit.Range); writer.WriteString("newText", edit.NewText); writer.WriteEndObject(); } writer.WriteEndArray(); }

    private static void WriteWorkspaceEdit(Utf8JsonWriter writer, string uri, IReadOnlyList<LspTextEdit> edits)
    { writer.WriteStartObject(); writer.WritePropertyName("changes"); writer.WriteStartObject(); writer.WritePropertyName(uri); WriteTextEdits(writer, edits); writer.WriteEndObject(); writer.WriteEndObject(); }

    private static void WritePrepareRename(Utf8JsonWriter writer, SymbolOccurrence? occurrence)
    { if (occurrence is null) { writer.WriteNullValue(); return; } writer.WriteStartObject(); writer.WritePropertyName("range"); WriteRange(writer, occurrence.Range); writer.WriteString("placeholder", occurrence.Name); writer.WriteEndObject(); }

    private static void WriteDocumentSymbols(Utf8JsonWriter writer, IReadOnlyList<LspDocumentSymbol> symbols)
    { writer.WriteStartArray(); foreach (var symbol in symbols) { writer.WriteStartObject(); writer.WriteString("name", symbol.Name); writer.WriteString("detail", symbol.Detail); writer.WriteNumber("kind", symbol.Kind); writer.WritePropertyName("range"); WriteRange(writer, symbol.Range); writer.WritePropertyName("selectionRange"); WriteRange(writer, symbol.SelectionRange); writer.WriteEndObject(); } writer.WriteEndArray(); }

    private static void WriteWorkspaceSymbols(Utf8JsonWriter writer, Dictionary<string, DocumentState> documents, string query)
    { writer.WriteStartArray(); foreach (var (uri, state) in documents) foreach (var symbol in EditorFeatureProvider.GetDocumentSymbols(state.Analysis).Where(item => item.Name.Contains(query, StringComparison.OrdinalIgnoreCase))) { writer.WriteStartObject(); writer.WriteString("name", symbol.Name); writer.WriteString("containerName", symbol.Detail); writer.WriteNumber("kind", symbol.Kind); writer.WritePropertyName("location"); WriteLocation(writer, new(uri, symbol.SelectionRange)); writer.WriteEndObject(); } writer.WriteEndArray(); }

    private static void WriteSignatureHelp(Utf8JsonWriter writer, LspSignature? signature)
    { if (signature is null) { writer.WriteNullValue(); return; } writer.WriteStartObject(); writer.WriteNumber("activeSignature", 0); writer.WriteNumber("activeParameter", signature.ActiveParameter); writer.WritePropertyName("signatures"); writer.WriteStartArray(); writer.WriteStartObject(); writer.WriteString("label", signature.Label); writer.WritePropertyName("parameters"); writer.WriteStartArray(); foreach (var parameter in signature.Parameters) { writer.WriteStartObject(); writer.WriteString("label", parameter); writer.WriteEndObject(); } writer.WriteEndArray(); writer.WriteEndObject(); writer.WriteEndArray(); writer.WriteEndObject(); }

    private static void WriteSemanticTokens(Utf8JsonWriter writer, IReadOnlyList<LspSemanticToken> tokens)
    { writer.WriteStartObject(); writer.WritePropertyName("data"); writer.WriteStartArray(); var line = 0; var character = 0; foreach (var token in tokens) { var deltaLine = token.Line - line; var deltaCharacter = deltaLine == 0 ? token.Character - character : token.Character; writer.WriteNumberValue(deltaLine); writer.WriteNumberValue(deltaCharacter); writer.WriteNumberValue(token.Length); writer.WriteNumberValue(token.TokenType); writer.WriteNumberValue(token.Modifiers); line = token.Line; character = token.Character; } writer.WriteEndArray(); writer.WriteEndObject(); }

    private static void WriteCodeActions(Utf8JsonWriter writer, string uri, DocumentState? state)
    { writer.WriteStartArray(); if (state is not null) { var edits = EditorFeatureProvider.Format(state.Text); if (edits.Count > 0) { writer.WriteStartObject(); writer.WriteString("title", "Format document"); writer.WriteString("kind", "source.fixAll.pwr"); writer.WritePropertyName("edit"); WriteWorkspaceEdit(writer, uri, edits); writer.WriteEndObject(); } } writer.WriteEndArray(); }

    private static void WriteFoldingRanges(Utf8JsonWriter writer, IReadOnlyList<LspFoldingRange> ranges)
    { writer.WriteStartArray(); foreach (var range in ranges) { writer.WriteStartObject(); writer.WriteNumber("startLine", range.StartLine); writer.WriteNumber("startCharacter", range.StartCharacter); writer.WriteNumber("endLine", range.EndLine); writer.WriteNumber("endCharacter", range.EndCharacter); if (range.Kind is not null) writer.WriteString("kind", range.Kind); writer.WriteEndObject(); } writer.WriteEndArray(); }

    private static void WriteCallItems(Utf8JsonWriter writer, IReadOnlyList<LspCallHierarchyItem> items)
    { writer.WriteStartArray(); foreach (var item in items) WriteCallItem(writer, item); writer.WriteEndArray(); }
    private static void WriteCallItem(Utf8JsonWriter writer, LspCallHierarchyItem item)
    { writer.WriteStartObject(); writer.WriteString("name", item.Name); writer.WriteString("detail", item.Detail); writer.WriteNumber("kind", item.Kind); writer.WriteString("uri", item.Uri); writer.WritePropertyName("range"); WriteRange(writer, item.Range); writer.WritePropertyName("selectionRange"); WriteRange(writer, item.SelectionRange); writer.WriteString("data", item.Name); writer.WriteEndObject(); }
    private static void WriteCalls(Utf8JsonWriter writer, IReadOnlyList<LspCallHierarchyCall> calls, bool incoming)
    { writer.WriteStartArray(); foreach (var call in calls) { writer.WriteStartObject(); writer.WritePropertyName(incoming ? "from" : "to"); WriteCallItem(writer, call.Item); writer.WritePropertyName("fromRanges"); writer.WriteStartArray(); foreach (var range in call.FromRanges) WriteRange(writer, range); writer.WriteEndArray(); writer.WriteEndObject(); } writer.WriteEndArray(); }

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

    private enum EditorRequest { References, Rename, PrepareRename, DocumentSymbols, WorkspaceSymbols, SignatureHelp, SemanticTokens, Formatting, CodeActions, FoldingRanges, PrepareCallHierarchy, IncomingCalls, OutgoingCalls }
}
