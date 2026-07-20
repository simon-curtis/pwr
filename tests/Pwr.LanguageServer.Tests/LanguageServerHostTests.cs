using System.Text;
using System.Text.Json;

namespace Pwr.LanguageServer.Tests;

public sealed class LanguageServerHostTests
{
    [Test]
    public async Task Run_InitializesPublishesDiagnosticsAndShutsDown()
    {
        var input = new MemoryStream();
        WriteMessage(input, """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"clientInfo":{"name":"Visual Studio Code","version":"1.125.0"}}}""");
        WriteMessage(input, """{"jsonrpc":"2.0","method":"initialized","params":{}}""");
        WriteMessage(input, """{"jsonrpc":"2.0","method":"textDocument/didOpen","params":{"textDocument":{"uri":"file:///test.pwr","version":1,"text":"let $x: int = )"}}}""");
        WriteMessage(input, """{"jsonrpc":"2.0","id":2,"method":"shutdown"}""");
        WriteMessage(input, """{"jsonrpc":"2.0","method":"exit"}""");
        input.Position = 0;
        var output = new MemoryStream();
        var error = new StringWriter();

        var exitCode = await LanguageServerHost.RunAsync(input, output, error, CancellationToken.None);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(error.ToString()).IsEmpty();
        var messages = ReadMessages(output);
        await Assert.That(messages).Count().IsEqualTo(3);
        await Assert.That(messages[0].RootElement.GetProperty("id").GetInt32()).IsEqualTo(1);
        await Assert.That(messages[1].RootElement.GetProperty("method").GetString()).IsEqualTo("textDocument/publishDiagnostics");
        await Assert.That(messages[1].RootElement.GetProperty("params").GetProperty("diagnostics").GetArrayLength()).IsGreaterThan(0);
        foreach (var message in messages)
        {
            message.Dispose();
        }
    }

    [Test]
    public async Task Run_ContainsInvalidNotificationAndContinues()
    {
        var input = new MemoryStream();
        WriteMessage(input, """{"jsonrpc":"2.0","method":"textDocument/didOpen","params":{}}""");
        WriteMessage(input, """{"jsonrpc":"2.0","id":7,"method":"initialize","params":{}}""");
        WriteMessage(input, """{"jsonrpc":"2.0","id":8,"method":"shutdown"}""");
        WriteMessage(input, """{"jsonrpc":"2.0","method":"exit"}""");
        input.Position = 0;
        var output = new MemoryStream();

        var exitCode = await LanguageServerHost.RunAsync(input, output, TextWriter.Null, CancellationToken.None);

        await Assert.That(exitCode).IsEqualTo(0);
        var messages = ReadMessages(output);
        await Assert.That(messages).Count().IsEqualTo(2);
        await Assert.That(messages[0].RootElement.GetProperty("id").GetInt32()).IsEqualTo(7);
        foreach (var message in messages)
        {
            message.Dispose();
        }
    }

    [Test]
    public async Task Run_ReportsMalformedJsonAndProcessesNextFrame()
    {
        var input = new MemoryStream();
        WriteMessage(input, "{not json}");
        WriteMessage(input, """{"jsonrpc":"2.0","id":7,"method":"initialize","params":{}}""");
        WriteMessage(input, """{"jsonrpc":"2.0","id":8,"method":"shutdown"}""");
        WriteMessage(input, """{"jsonrpc":"2.0","method":"exit"}""");
        input.Position = 0;
        var output = new MemoryStream();

        var exitCode = await LanguageServerHost.RunAsync(input, output, TextWriter.Null, CancellationToken.None);

        await Assert.That(exitCode).IsEqualTo(0);
        var messages = ReadMessages(output);
        await Assert.That(messages).Count().IsEqualTo(3);
        await Assert.That(messages[0].RootElement.GetProperty("error").GetProperty("code").GetInt32()).IsEqualTo(-32700);
        await Assert.That(messages[1].RootElement.GetProperty("id").GetInt32()).IsEqualTo(7);
        foreach (var message in messages)
        {
            message.Dispose();
        }
    }

    [Test]
    public async Task Run_ReturnsHoverAndInlayHintsFromCachedDocumentAnalysis()
    {
        var input = new MemoryStream();
        WriteMessage(input, """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}""");
        WriteMessage(input, """{"jsonrpc":"2.0","method":"textDocument/didOpen","params":{"textDocument":{"uri":"file:///test.ps1","version":1,"text":"$number = 40 + 2"}}}""");
        WriteMessage(input, """{"jsonrpc":"2.0","id":2,"method":"textDocument/hover","params":{"textDocument":{"uri":"file:///test.ps1"},"position":{"line":0,"character":2}}}""");
        WriteMessage(input, """{"jsonrpc":"2.0","id":3,"method":"textDocument/inlayHint","params":{"textDocument":{"uri":"file:///test.ps1"},"range":{"start":{"line":0,"character":0},"end":{"line":0,"character":18}}}}""");
        WriteMessage(input, """{"jsonrpc":"2.0","id":4,"method":"shutdown"}""");
        WriteMessage(input, """{"jsonrpc":"2.0","method":"exit"}""");
        input.Position = 0;
        var output = new MemoryStream();

        var exitCode = await LanguageServerHost.RunAsync(input, output, TextWriter.Null, CancellationToken.None);

        await Assert.That(exitCode).IsEqualTo(0);
        var messages = ReadMessages(output);
        await Assert.That(messages).Count().IsEqualTo(5);
        var capabilities = messages[0].RootElement.GetProperty("result").GetProperty("capabilities");
        await Assert.That(capabilities.GetProperty("hoverProvider").GetBoolean()).IsTrue();
        await Assert.That(capabilities.GetProperty("definitionProvider").GetBoolean()).IsTrue();
        await Assert.That(capabilities.GetProperty("inlayHintProvider").GetBoolean()).IsTrue();
        var hoverValue = messages[2].RootElement.GetProperty("result").GetProperty("contents").GetProperty("value").GetString();
        await Assert.That(hoverValue).Contains("$number: int");
        var hints = messages[3].RootElement.GetProperty("result");
        await Assert.That(hints.GetArrayLength()).IsEqualTo(1);
        await Assert.That(hints[0].GetProperty("label").GetString()).IsEqualTo(": int");
        foreach (var message in messages)
        {
            message.Dispose();
        }
    }

    [Test]
    public async Task Run_ReturnsFunctionDefinitionLocation()
    {
        var input = new MemoryStream();
        WriteMessage(input, """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}""");
        WriteMessage(input, """{"jsonrpc":"2.0","method":"textDocument/didOpen","params":{"textDocument":{"uri":"file:///navigation.ps1","version":1,"text":"function Work { }\nWork"}}}""");
        WriteMessage(input, """{"jsonrpc":"2.0","id":2,"method":"textDocument/definition","params":{"textDocument":{"uri":"file:///navigation.ps1"},"position":{"line":1,"character":1}}}""");
        WriteMessage(input, """{"jsonrpc":"2.0","id":3,"method":"shutdown"}""");
        WriteMessage(input, """{"jsonrpc":"2.0","method":"exit"}""");
        input.Position = 0;
        var output = new MemoryStream();

        var exitCode = await LanguageServerHost.RunAsync(input, output, TextWriter.Null, CancellationToken.None);

        await Assert.That(exitCode).IsEqualTo(0);
        var messages = ReadMessages(output);
        await Assert.That(messages).Count().IsEqualTo(4);
        var location = messages[2].RootElement.GetProperty("result");
        await Assert.That(location.GetProperty("uri").GetString()).IsEqualTo("file:///navigation.ps1");
        var range = location.GetProperty("range");
        await Assert.That(range.GetProperty("start").GetProperty("line").GetInt32()).IsEqualTo(0);
        await Assert.That(range.GetProperty("start").GetProperty("character").GetInt32()).IsEqualTo(9);
        await Assert.That(range.GetProperty("end").GetProperty("character").GetInt32()).IsEqualTo(13);
        foreach (var message in messages)
        {
            message.Dispose();
        }
    }

    [Test]
    public async Task Run_AdvertisesAndReturnsContextAwareCompletions()
    {
        var input = new MemoryStream();
        WriteMessage(input, """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}""");
        WriteMessage(input, """{"jsonrpc":"2.0","method":"textDocument/didOpen","params":{"textDocument":{"uri":"file:///completion.ps1","version":1,"text":"$projectName = 'PWR'\n$pro"}}}""");
        WriteMessage(input, """{"jsonrpc":"2.0","id":2,"method":"textDocument/completion","params":{"textDocument":{"uri":"file:///completion.ps1"},"position":{"line":1,"character":4}}}""");
        WriteMessage(input, """{"jsonrpc":"2.0","id":3,"method":"shutdown"}""");
        WriteMessage(input, """{"jsonrpc":"2.0","method":"exit"}""");
        input.Position = 0;
        var output = new MemoryStream();

        var exitCode = await LanguageServerHost.RunAsync(input, output, TextWriter.Null, CancellationToken.None);

        await Assert.That(exitCode).IsEqualTo(0);
        var messages = ReadMessages(output);
        var capabilities = messages[0].RootElement.GetProperty("result").GetProperty("capabilities");
        await Assert.That(capabilities.TryGetProperty("completionProvider", out _)).IsTrue();
        var completions = messages[2].RootElement.GetProperty("result");
        await Assert.That(completions.GetArrayLength()).IsEqualTo(2);
        await Assert.That(completions[0].GetProperty("label").GetString()).IsEqualTo("$PROFILE");
        await Assert.That(completions[1].GetProperty("label").GetString()).IsEqualTo("$projectName");
        await Assert.That(completions[1].GetProperty("kind").GetInt32()).IsEqualTo(6);
        foreach (var message in messages)
        {
            message.Dispose();
        }
    }

    [Test]
    public async Task Run_DoesNotCompleteVariableDeclaredAfterCursor()
    {
        var input = new MemoryStream();
        WriteMessage(input, """{"jsonrpc":"2.0","method":"textDocument/didOpen","params":{"textDocument":{"uri":"file:///future.ps1","version":1,"text":"$c\n$cfg = 42"}}}""");
        WriteMessage(input, """{"jsonrpc":"2.0","id":1,"method":"textDocument/completion","params":{"textDocument":{"uri":"file:///future.ps1"},"position":{"line":0,"character":2}}}""");
        WriteMessage(input, """{"jsonrpc":"2.0","id":2,"method":"shutdown"}""");
        WriteMessage(input, """{"jsonrpc":"2.0","method":"exit"}""");
        input.Position = 0;
        var output = new MemoryStream();

        var exitCode = await LanguageServerHost.RunAsync(input, output, TextWriter.Null, CancellationToken.None);

        await Assert.That(exitCode).IsEqualTo(0);
        var messages = ReadMessages(output);
        var completions = messages[1].RootElement.GetProperty("result");
        await Assert.That(completions.EnumerateArray().Any(item =>
            item.GetProperty("label").GetString() == "$cfg")).IsFalse();
        foreach (var message in messages)
        {
            message.Dispose();
        }
    }

    [Test]
    public async Task Run_CompletesUserDefinedFunctionParameters()
    {
        const string text = "function Read-SqlcmdBatches { param([string[]]$Lines, [hashtable]$Vars, " +
            "[StringBuilder]$Sb, [List[string]]$Batches) }\nRead-SqlcmdBatches ";
        var input = new MemoryStream();
        WriteMessage(input, JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            method = "textDocument/didOpen",
            @params = new
            {
                textDocument = new { uri = "file:///parameters.ps1", version = 1, text },
            },
        }));
        WriteMessage(input, """{"jsonrpc":"2.0","id":1,"method":"textDocument/completion","params":{"textDocument":{"uri":"file:///parameters.ps1"},"position":{"line":1,"character":19}}}""");
        WriteMessage(input, """{"jsonrpc":"2.0","id":2,"method":"shutdown"}""");
        WriteMessage(input, """{"jsonrpc":"2.0","method":"exit"}""");
        input.Position = 0;
        var output = new MemoryStream();

        var exitCode = await LanguageServerHost.RunAsync(input, output, TextWriter.Null, CancellationToken.None);

        await Assert.That(exitCode).IsEqualTo(0);
        var messages = ReadMessages(output);
        var completions = messages[1].RootElement.GetProperty("result");
        var labels = completions.EnumerateArray()
            .Select(item => item.GetProperty("label").GetString()!)
            .ToArray();
        await Assert.That(labels).IsEquivalentTo(["-Batches", "-Lines", "-Sb", "-Vars"]);
        var vars = completions.EnumerateArray().Single(item =>
            item.GetProperty("label").GetString() == "-Vars");
        await Assert.That(vars.GetProperty("detail").GetString()).IsEqualTo("$Vars: hashtable");
        foreach (var message in messages)
        {
            message.Dispose();
        }
    }

    [Test]
    public async Task Run_FunctionParameterCompletionReplacesTypedDash()
    {
        const string text = "function Read-SqlcmdBatches { param([string[]]$Lines) }\nRead-SqlcmdBatches -";
        var input = new MemoryStream();
        WriteMessage(input, JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            method = "textDocument/didOpen",
            @params = new
            {
                textDocument = new { uri = "file:///dash.ps1", version = 1, text },
            },
        }));
        WriteMessage(input, """{"jsonrpc":"2.0","id":1,"method":"textDocument/completion","params":{"textDocument":{"uri":"file:///dash.ps1"},"position":{"line":1,"character":20}}}""");
        WriteMessage(input, """{"jsonrpc":"2.0","id":2,"method":"shutdown"}""");
        WriteMessage(input, """{"jsonrpc":"2.0","method":"exit"}""");
        input.Position = 0;
        var output = new MemoryStream();

        var exitCode = await LanguageServerHost.RunAsync(input, output, TextWriter.Null, CancellationToken.None);

        await Assert.That(exitCode).IsEqualTo(0);
        var messages = ReadMessages(output);
        var item = messages[1].RootElement.GetProperty("result")[0];
        await Assert.That(item.GetProperty("label").GetString()).IsEqualTo("-Lines");
        var edit = item.GetProperty("textEdit");
        await Assert.That(edit.GetProperty("newText").GetString()).IsEqualTo("-Lines");
        await Assert.That(edit.GetProperty("range").GetProperty("start").GetProperty("character").GetInt32())
            .IsEqualTo(19);
        await Assert.That(edit.GetProperty("range").GetProperty("end").GetProperty("character").GetInt32())
            .IsEqualTo(20);
        foreach (var message in messages)
        {
            message.Dispose();
        }
    }

    [Test]
    public async Task Run_SupportsCommonEditorFeatures()
    {
        const string uri = "file:///editor.ps1";
        const string text = "function Get-Value { param([string]$Name)\n  $Name  \n}\n$value = Get-Value -Name 'PWR'\n$value\nfunction Invoke-Value { Get-Value -Name 'test' }";
        var input = new MemoryStream();
        WriteMessage(input, """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}""");
        WriteMessage(input, JsonSerializer.Serialize(new { jsonrpc = "2.0", method = "textDocument/didOpen", @params = new { textDocument = new { uri, version = 1, text } } }));
        WriteMessage(input, """{"jsonrpc":"2.0","id":2,"method":"textDocument/references","params":{"textDocument":{"uri":"file:///editor.ps1"},"position":{"line":4,"character":2},"context":{"includeDeclaration":true}}}""");
        WriteMessage(input, """{"jsonrpc":"2.0","id":3,"method":"textDocument/rename","params":{"textDocument":{"uri":"file:///editor.ps1"},"position":{"line":4,"character":2},"newName":"result"}}""");
        WriteMessage(input, """{"jsonrpc":"2.0","id":4,"method":"textDocument/documentSymbol","params":{"textDocument":{"uri":"file:///editor.ps1"}}}""");
        WriteMessage(input, """{"jsonrpc":"2.0","id":5,"method":"workspace/symbol","params":{"query":"Value"}}""");
        WriteMessage(input, """{"jsonrpc":"2.0","id":6,"method":"textDocument/signatureHelp","params":{"textDocument":{"uri":"file:///editor.ps1"},"position":{"line":3,"character":28}}}""");
        WriteMessage(input, """{"jsonrpc":"2.0","id":7,"method":"textDocument/semanticTokens/full","params":{"textDocument":{"uri":"file:///editor.ps1"}}}""");
        WriteMessage(input, """{"jsonrpc":"2.0","id":8,"method":"textDocument/formatting","params":{"textDocument":{"uri":"file:///editor.ps1"},"options":{"tabSize":4,"insertSpaces":true}}}""");
        WriteMessage(input, """{"jsonrpc":"2.0","id":9,"method":"textDocument/codeAction","params":{"textDocument":{"uri":"file:///editor.ps1"},"range":{"start":{"line":1,"character":0},"end":{"line":1,"character":8}},"context":{"diagnostics":[]}}}""");
        WriteMessage(input, """{"jsonrpc":"2.0","id":10,"method":"textDocument/foldingRange","params":{"textDocument":{"uri":"file:///editor.ps1"}}}""");
        WriteMessage(input, """{"jsonrpc":"2.0","id":11,"method":"textDocument/prepareCallHierarchy","params":{"textDocument":{"uri":"file:///editor.ps1"},"position":{"line":0,"character":11}}}""");
        WriteMessage(input, """{"jsonrpc":"2.0","id":12,"method":"callHierarchy/incomingCalls","params":{"item":{"name":"Get-Value","kind":12,"uri":"file:///editor.ps1","range":{"start":{"line":0,"character":9},"end":{"line":0,"character":18}},"selectionRange":{"start":{"line":0,"character":9},"end":{"line":0,"character":18}},"data":"Get-Value"}}}""");
        WriteMessage(input, """{"jsonrpc":"2.0","id":13,"method":"callHierarchy/outgoingCalls","params":{"item":{"name":"Get-Value","kind":12,"uri":"file:///editor.ps1","range":{"start":{"line":0,"character":9},"end":{"line":0,"character":18}},"selectionRange":{"start":{"line":0,"character":9},"end":{"line":0,"character":18}},"data":"Get-Value"}}}""");
        WriteMessage(input, """{"jsonrpc":"2.0","id":14,"method":"shutdown"}""");
        WriteMessage(input, """{"jsonrpc":"2.0","method":"exit"}""");
        input.Position = 0;
        var output = new MemoryStream();

        var exitCode = await LanguageServerHost.RunAsync(input, output, TextWriter.Null, CancellationToken.None);

        await Assert.That(exitCode).IsEqualTo(0);
        var messages = ReadMessages(output);
        var responses = messages.Where(message => message.RootElement.TryGetProperty("id", out _))
            .ToDictionary(message => message.RootElement.GetProperty("id").GetInt32());
        var capabilities = responses[1].RootElement.GetProperty("result").GetProperty("capabilities");
        foreach (var capability in new[] { "referencesProvider", "renameProvider", "documentSymbolProvider", "workspaceSymbolProvider", "semanticTokensProvider", "documentFormattingProvider", "codeActionProvider", "foldingRangeProvider", "callHierarchyProvider" })
            await Assert.That(capabilities.TryGetProperty(capability, out _)).IsTrue();
        await Assert.That(responses[2].RootElement.GetProperty("result").GetArrayLength()).IsGreaterThanOrEqualTo(2);
        await Assert.That(responses[3].RootElement.GetProperty("result").GetProperty("changes").GetProperty(uri).GetArrayLength()).IsGreaterThanOrEqualTo(2);
        await Assert.That(responses[4].RootElement.GetProperty("result").GetArrayLength()).IsGreaterThan(0);
        await Assert.That(responses[5].RootElement.GetProperty("result").GetArrayLength()).IsGreaterThan(0);
        await Assert.That(responses[6].RootElement.GetProperty("result").ValueKind).IsEqualTo(JsonValueKind.Object);
        await Assert.That(responses[7].RootElement.GetProperty("result").GetProperty("data").GetArrayLength()).IsGreaterThan(0);
        await Assert.That(responses[8].RootElement.GetProperty("result").GetArrayLength()).IsEqualTo(1);
        await Assert.That(responses[9].RootElement.GetProperty("result").GetArrayLength()).IsEqualTo(1);
        await Assert.That(responses[10].RootElement.GetProperty("result").GetArrayLength()).IsEqualTo(1);
        await Assert.That(responses[11].RootElement.GetProperty("result").GetArrayLength()).IsEqualTo(1);
        await Assert.That(responses[12].RootElement.GetProperty("result").GetArrayLength()).IsGreaterThan(0);
        await Assert.That(responses[13].RootElement.GetProperty("result").ValueKind).IsEqualTo(JsonValueKind.Array);
        foreach (var message in messages) message.Dispose();
    }

    [Test]
    public async Task Run_PrepareRenameUsesCompleteDashedFunctionName()
    {
        const string uri = "file:///rename.ps1";
        const string text = "function Update-BlockState-Line { }\nUpdate-BlockState-Line $line";
        var input = new MemoryStream();
        WriteMessage(input, """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}""");
        WriteMessage(input, JsonSerializer.Serialize(new { jsonrpc = "2.0", method = "textDocument/didOpen", @params = new { textDocument = new { uri, version = 1, text } } }));
        WriteMessage(input, """{"jsonrpc":"2.0","id":2,"method":"textDocument/prepareRename","params":{"textDocument":{"uri":"file:///rename.ps1"},"position":{"line":1,"character":3}}}""");
        WriteMessage(input, """{"jsonrpc":"2.0","id":3,"method":"textDocument/rename","params":{"textDocument":{"uri":"file:///rename.ps1"},"position":{"line":1,"character":3},"newName":"Set-BlockState-Line"}}""");
        WriteMessage(input, """{"jsonrpc":"2.0","id":4,"method":"shutdown"}""");
        WriteMessage(input, """{"jsonrpc":"2.0","method":"exit"}""");
        input.Position = 0;
        var output = new MemoryStream();

        var exitCode = await LanguageServerHost.RunAsync(input, output, TextWriter.Null, CancellationToken.None);

        await Assert.That(exitCode).IsEqualTo(0);
        var messages = ReadMessages(output);
        var responses = messages.Where(message => message.RootElement.TryGetProperty("id", out _))
            .ToDictionary(message => message.RootElement.GetProperty("id").GetInt32());
        var capabilities = responses[1].RootElement.GetProperty("result").GetProperty("capabilities");
        await Assert.That(capabilities.GetProperty("renameProvider").GetProperty("prepareProvider").GetBoolean()).IsTrue();
        var prepared = responses[2].RootElement.GetProperty("result");
        await Assert.That(prepared.GetProperty("placeholder").GetString()).IsEqualTo("Update-BlockState-Line");
        var preparedRange = prepared.GetProperty("range");
        await Assert.That(preparedRange.GetProperty("start").GetProperty("character").GetInt32()).IsEqualTo(0);
        await Assert.That(preparedRange.GetProperty("end").GetProperty("character").GetInt32()).IsEqualTo(22);
        var edits = responses[3].RootElement.GetProperty("result").GetProperty("changes").GetProperty(uri);
        await Assert.That(edits.GetArrayLength()).IsEqualTo(2);
        await Assert.That(edits[0].GetProperty("newText").GetString()).IsEqualTo("Set-BlockState-Line");
        foreach (var message in messages) message.Dispose();
    }

    private static void WriteMessage(Stream stream, string json)
    {
        var body = Encoding.UTF8.GetBytes(json);
        var header = Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n");
        stream.Write(header);
        stream.Write(body);
    }

    private static List<JsonDocument> ReadMessages(MemoryStream stream)
    {
        stream.Position = 0;
        var messages = new List<JsonDocument>();
        using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        while (reader.ReadLine() is { } header)
        {
            if (header.Length == 0)
            {
                continue;
            }

            var length = int.Parse(header.AsSpan("Content-Length: ".Length), System.Globalization.CultureInfo.InvariantCulture);
            _ = reader.ReadLine();
            var body = new char[length];
            var read = reader.ReadBlock(body, 0, length);
            messages.Add(JsonDocument.Parse(body.AsMemory(0, read)));
        }

        return messages;
    }
}
