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

    [Test]
    public async Task AnalyzeDocument_AutomaticVariableHasTypeAndDocumentationInGenericCommand()
    {
        var analysis = DocumentAnalyzer.AnalyzeDocument(
            "file:///test.ps1",
            "Join-Path $PSScriptRoot 'assets'");

        var hover = analysis.GetHover(new LspPosition(0, 12)) ??
            throw new InvalidOperationException("Automatic-variable hover was not produced.");

        await Assert.That(hover.Value).Contains("$PSScriptRoot: string");
        await Assert.That(hover.Value).Contains("parent directory");
    }

    [Test]
    public async Task AnalyzeDocument_AutomaticVariableLookupIsCaseInsensitiveAndSupportsBracedForm()
    {
        var analysis = DocumentAnalyzer.AnalyzeDocument(
            "file:///test.ps1",
            "Write-Host \"${psscriptroot}\"");

        var hover = analysis.GetHover(new LspPosition(0, 15)) ??
            throw new InvalidOperationException("Braced automatic-variable hover was not produced.");

        await Assert.That(hover.Value).Contains("${psscriptroot}: string");
    }

    [Test]
    public async Task AnalyzeDocument_ReassignedAutomaticVariableUsesFlowSensitiveTypeInGenericCommand()
    {
        const string text = """
            $PSScriptRoot = 42
            Write-Host $PSScriptRoot
            """;

        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///test.ps1", text);
        var assignment = analysis.GetHover(new LspPosition(0, 2)) ??
            throw new InvalidOperationException("Assignment hover was not produced.");
        var commandUse = analysis.GetHover(new LspPosition(1, 13)) ??
            throw new InvalidOperationException("Command-use hover was not produced.");

        await Assert.That(assignment.Value).Contains("$PSScriptRoot: int");
        await Assert.That(commandUse.Value).Contains("$PSScriptRoot: int");
    }

    [Test]
    public async Task AnalyzeDocument_DoesNotTreatCommentsOrLiteralStringsAsVariableUses()
    {
        var analysis = DocumentAnalyzer.AnalyzeDocument(
            "file:///test.ps1",
            "# $PSScriptRoot\n'$PSScriptRoot'");

        await Assert.That(analysis.GetHover(new LspPosition(0, 4))).IsNull();
        await Assert.That(analysis.GetHover(new LspPosition(1, 4))).IsNull();
    }

    [Test]
    public async Task AnalyzeDocument_BuiltInCommandHoverIncludesSyntaxModuleAndOutputType()
    {
        var analysis = DocumentAnalyzer.AnalyzeDocument(
            "file:///test.ps1",
            "Join-Path $PSScriptRoot 'assets'");

        var hover = analysis.GetHover(new LspPosition(0, 3)) ??
            throw new InvalidOperationException("Built-in command hover was not produced.");

        await Assert.That(hover.Value).Contains("Join-Path [-Path] <string[]>");
        await Assert.That(hover.Value).Contains("**Cmdlet**");
        await Assert.That(hover.Value).Contains("Microsoft.PowerShell.Management");
        await Assert.That(hover.Value).Contains("Returns: `string`");
    }

    [Test]
    public async Task AnalyzeDocument_GeneratedCatalogCoversCommandsBeyondRichOverrides()
    {
        const string text = "Test-Path ./file\nGet-FileHash ./file";
        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///test.ps1", text);

        var testPath = analysis.GetHover(new LspPosition(0, 3)) ??
            throw new InvalidOperationException("Test-Path hover was not produced.");
        var getFileHash = analysis.GetHover(new LspPosition(1, 3)) ??
            throw new InvalidOperationException("Generated Get-FileHash hover was not produced.");

        await Assert.That(testPath.Value).Contains("Returns: `bool`");
        await Assert.That(getFileHash.Value).Contains("Microsoft.PowerShell.Utility");
        await Assert.That(getFileHash.Value).Contains("Returns: `FileHashInfo`");
    }

    [Test]
    public async Task AnalyzeDocument_FindsBuiltInCommandsAtPipelineAndExpressionPositions()
    {
        const string text = "Get-ChildItem | Where-Object Name -Match test\n$path = Join-Path a b";
        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///test.ps1", text);

        await Assert.That(analysis.GetHover(new LspPosition(0, 2))).IsNotNull();
        await Assert.That(analysis.GetHover(new LspPosition(0, 18))).IsNotNull();
        await Assert.That(analysis.GetHover(new LspPosition(1, 11))).IsNotNull();
    }

    [Test]
    public async Task AnalyzeDocument_CommandLookupIsCaseInsensitiveAndSupportsAliasesAndQualification()
    {
        const string text = "join-path a b\nls\nMicrosoft.PowerShell.Management\\Join-Path a b";
        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///test.ps1", text);

        var lowerCase = analysis.GetHover(new LspPosition(0, 2)) ??
            throw new InvalidOperationException("Case-insensitive command hover was not produced.");
        var alias = analysis.GetHover(new LspPosition(1, 1)) ??
            throw new InvalidOperationException("Alias hover was not produced.");
        var qualified = analysis.GetHover(new LspPosition(2, 10)) ??
            throw new InvalidOperationException("Qualified command hover was not produced.");

        await Assert.That(lowerCase.Value).Contains("**Cmdlet**");
        await Assert.That(alias.Value).Contains("**Alias**");
        await Assert.That(alias.Value).Contains("ls -> Get-ChildItem");
        await Assert.That(qualified.Value).Contains("Join-Path [-Path]");
    }

    [Test]
    public async Task AnalyzeDocument_SupportsPunctuationAliases()
    {
        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///test.ps1", "Get-ChildItem | ? Name | % Name");

        var whereAlias = analysis.GetHover(new LspPosition(0, 16)) ??
            throw new InvalidOperationException("Where-Object alias hover was not produced.");
        var forEachAlias = analysis.GetHover(new LspPosition(0, 25)) ??
            throw new InvalidOperationException("ForEach-Object alias hover was not produced.");

        await Assert.That(whereAlias.Value).Contains("? -> Where-Object");
        await Assert.That(forEachAlias.Value).Contains("% -> ForEach-Object");
    }

    [Test]
    public async Task AnalyzeDocument_DoesNotTreatArgumentsCommentsOrStringsAsCommands()
    {
        const string text = "Write-Host Join-Path\n# Join-Path a b\n'Join-Path'";
        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///test.ps1", text);

        await Assert.That(analysis.GetHover(new LspPosition(0, 13))).IsNull();
        await Assert.That(analysis.GetHover(new LspPosition(1, 3))).IsNull();
        await Assert.That(analysis.GetHover(new LspPosition(2, 3))).IsNull();
    }

    [Test]
    public async Task AnalyzeDocument_NestedPathCommandsAndPathMember_InferStringAssignment()
    {
        const string text = """
            $ArmDir = 'C:\arm\scripts'
            $Installer = (Resolve-Path (Join-Path $ArmDir '..\..\..\DatabaseInstaller\Installer')).Path
            $Installer
            """;

        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///test.ps1", text);
        var assignment = analysis.GetHover(new LspPosition(1, 2)) ??
            throw new InvalidOperationException("Installer assignment hover was not produced.");
        var finalRead = analysis.GetHover(new LspPosition(2, 2)) ??
            throw new InvalidOperationException("Installer read hover was not produced.");
        var armDirectory = analysis.GetHover(new LspPosition(1, 40)) ??
            throw new InvalidOperationException("ArmDir argument hover was not produced.");

        await Assert.That(assignment.Value).Contains("$Installer: string");
        await Assert.That(finalRead.Value).Contains("$Installer: string");
        await Assert.That(armDirectory.Value).Contains("$ArmDir: string");
        await Assert.That(analysis.InlayHints.Select(hint => hint.Label)).Contains(": string");
    }

    [Test]
    public async Task AnalyzeDocument_PathInfoPathMember_HasPropertyHoverContext()
    {
        const string text = "$Installer = (Resolve-Path './Installer').Path";
        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///test.ps1", text);

        var hover = analysis.GetHover(new LspPosition(0, text.IndexOf(".Path", StringComparison.Ordinal) + 2)) ??
            throw new InvalidOperationException("Path property hover was not produced.");

        await Assert.That(hover.Value).Contains("PathInfo.Path { get; }");
        await Assert.That(hover.Value).Contains("**Property**");
        await Assert.That(hover.Value).Contains("Returns: `string`");
        await Assert.That(hover.Value).Contains("PowerShell path represented by this PathInfo object");
    }
}
