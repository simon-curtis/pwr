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
