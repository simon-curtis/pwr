using Pwr.Language.Text;

namespace Pwr.LanguageServer.Tests;

public sealed class DocumentAnalyzerTests
{
    [Test]
    public async Task GetLspPosition_UsesZeroBasedUtf16Coordinates()
    {
        var source = SourceText.From("😀\n$x = )");
        var offset = source.AsUtf8Span().IndexOf(")"u8);

        var position = source.GetLspPosition(offset);

        await Assert.That(position).IsEqualTo(new LinePosition(1, 5));
    }

    [Test]
    [Arguments("a\r\n😀", 1, 2)]
    [Arguments("a\r😀", 1, 2)]
    [Arguments("a\n😀", 1, 2)]
    public async Task GetLspPosition_HandlesEveryLspLineEnding(string text, int expectedLine, int expectedCharacter)
    {
        var source = SourceText.From(text);

        var position = source.GetLspPosition(source.Length);

        await Assert.That(position).IsEqualTo(new LinePosition(expectedLine, expectedCharacter));
    }

    [Test]
    public async Task Analyze_ReportsParserDiagnosticAtLspPosition()
    {
        var diagnostics = DocumentAnalyzer.Analyze("file:///test.pwr", "let $x: int = )");

        await Assert.That(diagnostics).Count().IsGreaterThan(0);
        await Assert.That(diagnostics[0].Source).IsEqualTo("pwr");
        await Assert.That(diagnostics[0].Range.Start.Line).IsEqualTo(0);
    }

    [Test]
    public async Task AnalyzeDocument_ReassignmentChangesTypeFromThatOccurrenceForward()
    {
        const string text = """
            $number = 40 + 2
            $number = "hello"
            $number
            """;

        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///test.ps1", text);
        var firstAssignment = analysis.GetHover(new LspPosition(0, 2)) ??
            throw new InvalidOperationException("First assignment hover was not produced.");
        var secondAssignment = analysis.GetHover(new LspPosition(1, 2)) ??
            throw new InvalidOperationException("Second assignment hover was not produced.");
        var finalRead = analysis.GetHover(new LspPosition(2, 2)) ??
            throw new InvalidOperationException("Final read hover was not produced.");

        await Assert.That(firstAssignment.Value).Contains("$number: int");
        await Assert.That(secondAssignment.Value).Contains("$number: string");
        await Assert.That(finalRead.Value).Contains("$number: string");
        await Assert.That(analysis.InlayHints.Select(hint => hint.Label)).IsEquivalentTo([": int", ": string"]);
    }
}
