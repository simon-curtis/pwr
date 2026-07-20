using Pwr.Language.Text;

namespace Pwr.LanguageServer.Tests;

public sealed class DocumentAnalyzerTests
{
    [Test]
    public async Task AnalyzeDocument_PublishesLintWarningsWithStableCodes()
    {
        const string text = "function Test($unused) { return 1; $value = 2 }";

        var diagnostics = DocumentAnalyzer.Analyze("file:///lint.ps1", text);

        await Assert.That(diagnostics.Any(diagnostic =>
            diagnostic.Code == "PWR2002" && diagnostic.Severity == 2)).IsTrue();
        await Assert.That(diagnostics.Any(diagnostic =>
            diagnostic.Code == "PWR2003" && diagnostic.Severity == 2)).IsTrue();
    }

    [Test]
    public async Task MissingExpression_DoesNotPreventFollowingAssignmentHover()
    {
        const string text = "$result =\n$output = 40 + 2\n$output";

        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///recovery.ps1", text);
        var hover = analysis.GetHover(new LspPosition(2, 2)) ??
            throw new InvalidOperationException("Recovered output hover was not produced.");

        await Assert.That(analysis.Diagnostics.Any(diagnostic =>
            diagnostic.Message.Contains("Expected an expression", StringComparison.Ordinal))).IsTrue();
        await Assert.That(hover.Value).Contains("$output: int");
    }

    [Test]
    public async Task VariableReadBeforeAssignment_IsUndeclaredAndHasNoFutureType()
    {
        const string text = "$cfg.sddfs\n$cfg = Get-Content -Raw -LiteralPath $cfgPath | ConvertFrom-Json";

        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///flow.ps1", text);

        await Assert.That(analysis.GetHover(new LspPosition(0, 2))).IsNull();
        await Assert.That(analysis.Diagnostics.Any(diagnostic =>
            diagnostic.Code == "PWR1003" &&
            diagnostic.Range.Start == new LspPosition(0, 0) &&
            diagnostic.Message.Contains("$cfg", StringComparison.Ordinal))).IsTrue();
        var assignedHover = analysis.GetHover(new LspPosition(1, 2)) ??
            throw new InvalidOperationException("Assigned variable hover was not produced.");
        await Assert.That(assignedHover.Value).Contains("$cfg:");
    }

    [Test]
    public async Task UserFunctionCall_ReportsMismatchedNamedArgumentType()
    {
        const string text = "function Set-Retry { param([int]$Count, [string[]]$Names) }\n" +
            "Set-Retry -Count 'three' -Names @('one', 'two')";

        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///arguments.ps1", text);

        var diagnostic = analysis.Diagnostics.Single(item => item.Code == "PWR1004");
        await Assert.That(diagnostic.Message).Contains("parameter '-Count'");
        await Assert.That(diagnostic.Message).Contains("'string', but 'int' is required");
        await Assert.That(diagnostic.Range.Start).IsEqualTo(new LspPosition(1, 17));
        await Assert.That(diagnostic.Range.End).IsEqualTo(new LspPosition(1, 24));
    }

    [Test]
    public async Task UserFunctionCall_AcceptsCompatibleNamedArgumentTypes()
    {
        const string text = "function Set-Retry { param([int]$Count, [string]$Name) }\n" +
            "$attempts = 3\nSet-Retry -Count $attempts -Name 'PWR'";

        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///arguments.ps1", text);

        await Assert.That(analysis.Diagnostics.Any(item => item.Code == "PWR1004")).IsFalse();
    }

    [Test]
    public async Task UserFunctionCall_ReportsMismatchedPositionalArgumentType()
    {
        const string text = "function Set-Retry { param([int]$Count, [string]$Name) }\n" +
            "Set-Retry 3 42";

        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///arguments.ps1", text);

        var diagnostic = analysis.Diagnostics.Single(item => item.Code == "PWR1004");
        await Assert.That(diagnostic.Message).Contains("parameter '-Name'");
        await Assert.That(diagnostic.Message).Contains("'int', but 'string' is required");
        await Assert.That(diagnostic.Range.Start).IsEqualTo(new LspPosition(1, 12));
        await Assert.That(diagnostic.Range.End).IsEqualTo(new LspPosition(1, 14));
    }

    [Test]
    public async Task AnonymousHandlerParameters_AreDeclaredWithinScriptBlock()
    {
        const string text = "$conn.add_InfoMessage([System.Data.SqlClient.SqlInfoMessageEventHandler] " +
            "{ param($s, $e) Write-Host \"      $($e.Message)\" -ForegroundColor DarkGray })\n$s = 42\n$e = 43";

        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///handler.ps1", text);

        await Assert.That(analysis.Diagnostics.Any(diagnostic =>
            diagnostic.Code == "PWR1003" &&
            (diagnostic.Message.Contains("$s", StringComparison.OrdinalIgnoreCase) ||
             diagnostic.Message.Contains("$e", StringComparison.OrdinalIgnoreCase)))).IsFalse();
    }

    [Test]
    public async Task AnalyzeDocument_TypedFunction_InfersParametersMembersLoopAndReturnType()
    {
        const string text = """
            function Expand-Vars {
                param([string]$Text, [hashtable]$Vars)
                foreach ($k in $Vars.Keys) { $Text = $Text.Replace('$(' + $k + ')', [string]$Vars[$k]) }
                return $Text
            }

            Expand-Vars -Text '$(Name)' -Vars @{ Name = 'PWR' }
            """;

        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///expand.ps1", text);
        var function = analysis.GetHover(new LspPosition(0, 12)) ??
            throw new InvalidOperationException("Function hover was not produced.");
        var textParameter = analysis.GetHover(new LspPosition(1, 20)) ??
            throw new InvalidOperationException("Text parameter hover was not produced.");
        var varsParameter = analysis.GetHover(new LspPosition(1, 39)) ??
            throw new InvalidOperationException("Vars parameter hover was not produced.");
        var keys = analysis.GetHover(new LspPosition(2, 26)) ??
            throw new InvalidOperationException("Keys property hover was not produced.");
        var loopVariable = analysis.GetHover(new LspPosition(2, 14)) ??
            throw new InvalidOperationException("Loop variable hover was not produced.");
        var replace = analysis.GetHover(new LspPosition(2, 51)) ??
            throw new InvalidOperationException("Replace method hover was not produced.");
        var returnedText = analysis.GetHover(new LspPosition(3, 12)) ??
            throw new InvalidOperationException("Return variable hover was not produced.");
        var call = analysis.GetHover(new LspPosition(6, 4)) ??
            throw new InvalidOperationException("Function call hover was not produced.");

        await Assert.That(analysis.Diagnostics.Any(diagnostic => diagnostic.Severity == 1)).IsFalse();
        await Assert.That(function.Value).Contains("function Expand-Vars($Text: string, $Vars: hashtable): string");
        await Assert.That(textParameter.Value).Contains("$Text: string");
        await Assert.That(varsParameter.Value).Contains("$Vars: hashtable");
        await Assert.That(keys.Value).Contains("Keys: ICollection");
        await Assert.That(loopVariable.Value).Contains("$k: any");
        await Assert.That(replace.Value).Contains("string Replace(string oldValue, string newValue)");
        await Assert.That(returnedText.Value).Contains("$Text: string");
        await Assert.That(call.Value).Contains("Returns: `string`");
        var returnTypeHint = await Assert.That(analysis.InlayHints).HasSingleItem();
        await Assert.That(returnTypeHint.Label).IsEqualTo(": string");
        await Assert.That(returnTypeHint.Position).IsEqualTo(new LspPosition(0, 20));
    }

    [Test]
    public async Task AnalyzeDocument_FunctionWithoutSuccessOutput_InfersVoidReturnType()
    {
        const string text = """
            function Read-SqlcmdBatches {
                param([string[]]$Lines, [hashtable]$Vars, [System.Text.StringBuilder]$Sb, [System.Collections.Generic.List[string]]$Batches)
                $inBlock = $false
                foreach ($raw in $Lines) {
                    $line = Expand-Vars -Text $raw -Vars $Vars
                    if (-not $inBlock) {
                        if (Test-Path -LiteralPath $line) {
                            Read-SqlcmdBatches -Lines (Get-Content -LiteralPath $line) -Vars $Vars -Sb $Sb -Batches $Batches
                        }
                        else { Write-Warning "include not found: $line" }
                        [void]$Batches.Add($Sb.ToString()); [void]$Sb.Clear()
                    }
                    [void]$Sb.AppendLine($line)
                    $inBlock = Update-BlockState -Line $line -InBlock $inBlock
                }
            }
            """;

        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///sqlcmd.ps1", text);
        var function = analysis.GetHover(new LspPosition(0, 12)) ??
            throw new InvalidOperationException("Function hover was not produced.");
        var rawValue = analysis.GetHover(new LspPosition(3, 15)) ??
            throw new InvalidOperationException("Foreach value hover was not produced.");
        var returnTypeHint = analysis.InlayHints.Single(hint => hint.Label == ": void");
        var loopTypeHint = analysis.InlayHints.Single(hint => hint.Position == new LspPosition(3, 17));

        await Assert.That(analysis.Diagnostics.Any(diagnostic => diagnostic.Severity == 1)).IsFalse();
        await Assert.That(function.Value).Contains("function Read-SqlcmdBatches(");
        await Assert.That(function.Value).Contains("): void");
        await Assert.That(returnTypeHint.Label).IsEqualTo(": void");
        await Assert.That(returnTypeHint.Position).IsEqualTo(new LspPosition(0, 27));
        await Assert.That(loopTypeHint.Label).IsEqualTo(": string");
        await Assert.That(rawValue.Value).Contains("$raw: string");
    }

    [Test]
    public async Task AnalyzeDocument_FunctionWithUnknownSuccessOutput_KeepsAnyReturnType()
    {
        const string text = "function Invoke-Work { Get-CustomResult }";

        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///work.ps1", text);
        var function = analysis.GetHover(new LspPosition(0, 12)) ??
            throw new InvalidOperationException("Function hover was not produced.");

        await Assert.That(function.Value).Contains("function Invoke-Work(): any");
        await Assert.That(analysis.InlayHints).IsEmpty();
    }

    [Test]
    public async Task AnalyzeDocument_FunctionNamedArgument_ShowsParameterTypeAndHelp()
    {
        const string text = """
            <#
            .PARAMETER Lines
            SQL source lines to split into batches.
            #>
            function Read-SqlcmdBatches {
                param([string[]]$Lines)
            }
            Read-SqlcmdBatches -Lines (Get-Content -LiteralPath $inc)
            """;

        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///sqlcmd.ps1", text);
        var parameter = analysis.GetHover(new LspPosition(7, 21)) ??
            throw new InvalidOperationException("Named function parameter hover was not produced.");
        var literalPath = analysis.GetHover(new LspPosition(7, 42)) ??
            throw new InvalidOperationException("Nested built-in parameter hover was not produced.");

        await Assert.That(analysis.Diagnostics.Any(diagnostic => diagnostic.Severity == 1)).IsFalse();
        await Assert.That(parameter.Value).Contains("-Lines <string[]>");
        await Assert.That(parameter.Value).Contains("**Parameter**");
        await Assert.That(parameter.Value).Contains("Type: `string[]`");
        await Assert.That(parameter.Value).Contains("SQL source lines to split into batches.");
        await Assert.That(parameter.Range).IsEqualTo(
            new LspRange(new LspPosition(7, 19), new LspPosition(7, 25)));
        await Assert.That(literalPath.Value).Contains("-LiteralPath <string[]>");
        await Assert.That(literalPath.Value).Contains("**Parameter**");
        await Assert.That(literalPath.Value).Contains("Type: `string[]`");
        await Assert.That(literalPath.Value).Contains("Wildcard characters are not interpreted.");
        await Assert.That(literalPath.Range).IsEqualTo(
            new LspRange(new LspPosition(7, 39), new LspPosition(7, 51)));
    }

    [Test]
    public async Task AnalyzeDocument_UserSymbols_NavigateToDefinitions()
    {
        const string uri = "file:///navigation.ps1";
        const string text = """
            function Process-Lines {
                param([string[]]$Lines)
                foreach ($raw in $Lines) {
                    $value = $raw
                    $value
                }
            }
            Process-Lines -Lines @()
            """;

        var analysis = DocumentAnalyzer.AnalyzeDocument(uri, text);
        var function = analysis.GetDefinition(new LspPosition(7, 2), uri) ??
            throw new InvalidOperationException("Function definition was not produced.");
        var parameter = analysis.GetDefinition(new LspPosition(7, 16), uri) ??
            throw new InvalidOperationException("Parameter definition was not produced.");
        var loopVariable = analysis.GetDefinition(new LspPosition(3, 19), uri) ??
            throw new InvalidOperationException("Foreach definition was not produced.");
        var local = analysis.GetDefinition(new LspPosition(4, 10), uri) ??
            throw new InvalidOperationException("Local definition was not produced.");

        await Assert.That(function).IsEqualTo(new LspLocation(
            uri,
            new LspRange(new LspPosition(0, 9), new LspPosition(0, 22))));
        await Assert.That(parameter).IsEqualTo(new LspLocation(
            uri,
            new LspRange(new LspPosition(1, 20), new LspPosition(1, 26))));
        await Assert.That(loopVariable).IsEqualTo(new LspLocation(
            uri,
            new LspRange(new LspPosition(2, 13), new LspPosition(2, 17))));
        await Assert.That(local).IsEqualTo(new LspLocation(
            uri,
            new LspRange(new LspPosition(3, 8), new LspPosition(3, 14))));
    }

    [Test]
    public async Task AnalyzeDocument_GetChildItemFileArray_InfersFileInfoArray()
    {
        const string text = """
            $files = @(Get-ChildItem -LiteralPath $FtpRoot -File -Recurse -Force -ErrorAction SilentlyContinue)
            $files
            """;

        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///files.ps1", text);
        var assignment = analysis.GetHover(new LspPosition(0, 2)) ??
            throw new InvalidOperationException("File array assignment hover was not produced.");
        var read = analysis.GetHover(new LspPosition(1, 2)) ??
            throw new InvalidOperationException("File array read hover was not produced.");

        await Assert.That(analysis.Diagnostics.Any(diagnostic => diagnostic.Severity == 1)).IsFalse();
        await Assert.That(assignment.Value).Contains("$files: FileInfo[]");
        await Assert.That(read.Value).Contains("$files: FileInfo[]");
        await Assert.That(analysis.InlayHints).Contains(hint => hint.Label == ": FileInfo[]");
    }

    [Test]
    public async Task AnalyzeDocument_FunctionFileArray_ForeachInfersFileInfo()
    {
        const string text = """
            function Read-Files {
                param([string]$FtpRoot)
                $files = @(Get-ChildItem -LiteralPath $FtpRoot -File -Recurse -Force)
                foreach ($file in $files) {
                    $file.Name
                }
            }
            """;

        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///read-files.ps1", text);
        var loopVariable = analysis.GetHover(new LspPosition(3, 15)) ??
            throw new InvalidOperationException("File loop variable hover was not produced.");
        var nameProperty = analysis.GetHover(new LspPosition(4, 16)) ??
            throw new InvalidOperationException("File name property hover was not produced.");
        var loopHint = analysis.InlayHints.Single(hint => hint.Position == new LspPosition(3, 18));

        await Assert.That(analysis.Diagnostics.Any(diagnostic => diagnostic.Severity == 1)).IsFalse();
        await Assert.That(loopVariable.Value).Contains("$file: FileInfo");
        await Assert.That(loopHint.Label).IsEqualTo(": FileInfo");
        await Assert.That(nameProperty.Value).Contains("FileInfo.Name { get; }");
        await Assert.That(nameProperty.Value).Contains("Returns: `string`");
    }

    [Test]
    public async Task AnalyzeDocument_ForEachObjectMethodProjection_InfersStringArray()
    {
        const string text = """
            function Get-ColumnNames {
                param([System.Data.Common.DbDataReader]$reader)
                $cols = 0..($reader.FieldCount - 1) | ForEach-Object { $reader.GetName($_) }
                return $cols
            }
            """;

        var source = SourceText.From(text);
        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///columns.ps1", text);
        var assignment = analysis.GetHover(ToLspPosition(
            source,
            text.IndexOf("$cols", StringComparison.Ordinal) + 2)) ??
            throw new InvalidOperationException("Column assignment hover was not produced.");
        var returnedValue = analysis.GetHover(ToLspPosition(
            source,
            text.LastIndexOf("$cols", StringComparison.Ordinal) + 2)) ??
            throw new InvalidOperationException("Returned column hover was not produced.");

        await Assert.That(analysis.Diagnostics.Any(diagnostic => diagnostic.Severity == 1)).IsFalse();
        await Assert.That(assignment.Value).Contains("$cols: string[]");
        await Assert.That(returnedValue.Value).Contains("$cols: string[]");
        await Assert.That(analysis.InlayHints).Contains(hint => hint.Label == ": string[]");
    }

    [Test]
    public async Task AnalyzeDocument_FunctionHashtableLiterals_InferCollectionTypes()
    {
        const string text = """
            function New-Maps {
                $plain = @{}
                $ordered = [ordered]@{}
                $plain
                $ordered
            }
            """;

        var source = SourceText.From(text);
        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///maps.ps1", text);
        var plain = analysis.GetHover(ToLspPosition(
            source,
            text.IndexOf("$plain", StringComparison.Ordinal) + 2)) ??
            throw new InvalidOperationException("Hashtable hover was not produced.");
        var ordered = analysis.GetHover(ToLspPosition(
            source,
            text.IndexOf("$ordered", StringComparison.Ordinal) + 2)) ??
            throw new InvalidOperationException("Ordered dictionary hover was not produced.");

        await Assert.That(analysis.Diagnostics.Any(diagnostic => diagnostic.Severity == 1)).IsFalse();
        await Assert.That(plain.Value).Contains("$plain: hashtable");
        await Assert.That(ordered.Value).Contains("$ordered: OrderedDictionary");
        await Assert.That(analysis.InlayHints).Contains(hint => hint.Label == ": hashtable");
        await Assert.That(analysis.InlayHints).Contains(hint => hint.Label == ": OrderedDictionary");
    }

    [Test]
    public async Task AnalyzeDocument_IndexedHashtableAssignments_GrowOptionalStringShape()
    {
        const string text = """
            $vars = @{}
            if ($Audit) {
                if ($Audit.DataComparisonDateTime) { $vars['DataComparisonDateTime'] = [string]$Audit.DataComparisonDateTime }
                if ($Audit.FinancialYear)          { $vars['FinancialYear']          = [string]$Audit.FinancialYear }
            }
            $vars
            """;
        var source = SourceText.From(text);
        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///vars.ps1", text);
        var initial = analysis.GetHover(ToLspPosition(source, text.IndexOf("$vars", StringComparison.Ordinal) + 2)) ??
            throw new InvalidOperationException("Initial hashtable hover was not produced.");
        var financialMutation = analysis.GetHover(ToLspPosition(
            source,
            text.IndexOf("$vars['FinancialYear']", StringComparison.Ordinal) + 2)) ??
            throw new InvalidOperationException("Mutated hashtable hover was not produced.");
        var property = analysis.GetHover(ToLspPosition(
            source,
            text.IndexOf("FinancialYear']", StringComparison.Ordinal) + 2)) ??
            throw new InvalidOperationException("Hashtable property hover was not produced.");
        var finalRead = analysis.GetHover(ToLspPosition(source, text.LastIndexOf("$vars", StringComparison.Ordinal) + 2)) ??
            throw new InvalidOperationException("Final hashtable hover was not produced.");

        await Assert.That(analysis.Diagnostics.Any(diagnostic => diagnostic.Severity == 1)).IsFalse();
        await Assert.That(initial.Value).Contains("$vars: hashtable");
        await Assert.That(financialMutation.Value).Contains("DataComparisonDateTime?: string");
        await Assert.That(financialMutation.Value).Contains("FinancialYear?: string");
        await Assert.That(property.Value).Contains("FinancialYear?: string");
        await Assert.That(finalRead.Value).IsEqualTo(financialMutation.Value);
        await Assert.That(analysis.InlayHints).Contains(hint => hint.Label == ": hashtable");
    }

    [Test]
    public async Task AnalyzeDocument_HashtableAnalysis_IgnoresCommentsAndLiteralStrings()
    {
        const string text = """
            $vars = @{}
            # $vars['Comment'] = 'not a property'
            '$vars[''Literal''] = ''not a property'''
            $vars['Real'] = 'value'
            $vars
            """;

        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///vars.ps1", text);
        var finalRead = analysis.GetHover(new LspPosition(4, 2)) ??
            throw new InvalidOperationException("Final hashtable hover was not produced.");

        await Assert.That(finalRead.Value).Contains("Real?: string");
        await Assert.That(finalRead.Value).DoesNotContain("Comment");
        await Assert.That(finalRead.Value).DoesNotContain("Literal");
        await Assert.That(analysis.GetHover(new LspPosition(1, 11))).IsNull();
        await Assert.That(analysis.GetHover(new LspPosition(2, 11))).IsNull();
    }

    private static LspPosition ToLspPosition(SourceText source, int byteOffset)
    {
        var position = source.GetLspPosition(byteOffset);
        return new LspPosition(position.Line, position.Column);
    }

    [Test]
    public async Task AnalyzeDocument_IndexedMatchesAfterMatch_IsCapturedString()
    {
        const string text = """
            $trim = 'value'
            if ($trim -match '^(value)$') {
                $matches[1]
            }
            """;

        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///matches.ps1", text);
        var capture = analysis.GetHover(new LspPosition(2, 10)) ??
            throw new InvalidOperationException("Regex capture hover was not produced.");

        await Assert.That(analysis.Diagnostics.Any(diagnostic => diagnostic.Severity == 1)).IsFalse();
        await Assert.That(capture.Value).Contains("$matches[1]: string");
        await Assert.That(capture.Value).Contains("Text captured by the most recent successful regular-expression match.");
        await Assert.That(capture.Range).IsEqualTo(
            new LspRange(new LspPosition(2, 4), new LspPosition(2, 15)));
    }

    [Test]
    public async Task AnalyzeDocument_MatchesTrimChain_IsStringMethodAndFunctionReturn()
    {
        const string text = """
            function Get-Capture {
                param([string]$Text)
                if ($Text -match '^(key)=(.+)$') {
                    return $matches[2].Trim().Trim('"')
                }
            }
            """;

        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///capture.ps1", text);
        var function = analysis.GetHover(new LspPosition(0, 12)) ??
            throw new InvalidOperationException("Function hover was not produced.");
        var firstTrim = analysis.GetHover(new LspPosition(3, 28)) ??
            throw new InvalidOperationException("First Trim method hover was not produced.");
        var secondTrim = analysis.GetHover(new LspPosition(3, 35)) ??
            throw new InvalidOperationException("Chained Trim method hover was not produced.");

        await Assert.That(analysis.Diagnostics.Any(diagnostic => diagnostic.Severity == 1)).IsFalse();
        await Assert.That(function.Value).Contains("function Get-Capture($Text: string): string");
        await Assert.That(firstTrim.Value).Contains("string Trim()");
        await Assert.That(secondTrim.Value).Contains("string Trim(params char[] trimChars)");
        await Assert.That(firstTrim.Value).Contains("Returns: `string`");
    }

    [Test]
    public async Task AnalyzeDocument_MatchesTrimAssignment_InfersLocalString()
    {
        const string text = """
            function Get-IncludePath {
                param([string]$Line)
                if ($Line -match '^:r\s+(.+)$') {
                    $inc = $matches[1].Trim().Trim('"')
                    return $inc
                }
            }
            """;

        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///include.ps1", text);
        var assignment = analysis.GetHover(new LspPosition(3, 9)) ??
            throw new InvalidOperationException("Local assignment hover was not produced.");
        var returnedValue = analysis.GetHover(new LspPosition(4, 16)) ??
            throw new InvalidOperationException("Local return hover was not produced.");
        var function = analysis.GetHover(new LspPosition(0, 12)) ??
            throw new InvalidOperationException("Function hover was not produced.");

        await Assert.That(analysis.Diagnostics.Any(diagnostic => diagnostic.Severity == 1)).IsFalse();
        await Assert.That(assignment.Value).Contains("$inc: string");
        await Assert.That(returnedValue.Value).Contains("$inc: string");
        await Assert.That(function.Value).Contains("function Get-IncludePath($Line: string): string");
    }

    [Test]
    public async Task AnalyzeDocument_ApostropheInCommentBeforeTypeTest_DoesNotDisableSemanticAnalysis()
    {
        const string text = """
            function Invoke-SqlFile {
                param([string]$Server, [string]$Path, [hashtable]$Audit)

                if (-not ('System.Data.SqlClient.SqlConnection' -as [type])) {
                    throw 'System.Data.SqlClient is not available in this PowerShell. Run in Windows PowerShell 5.1 or pwsh 7.x.'
                }

                # Seed sqlcmd vars from the current audit so the SQL steps don't hardcode the audit datetime.
                $vars = @{}
                if ($Audit) {
                    if ($Audit.DataComparisonDateTime) { $vars['DataComparisonDateTime'] = [string]$Audit.DataComparisonDateTime }
                    if ($Audit.FinancialYear)          { $vars['FinancialYear']          = [string]$Audit.FinancialYear }
                }
                $sb = [System.Text.StringBuilder]::new()
                $batches = [System.Collections.Generic.List[string]]::new()
                Read-SqlcmdBatches -Lines (Get-Content -LiteralPath $Path) -Vars $vars -Sb $sb -Batches $batches
                if ($sb.Length -gt 0) { [void]$batches.Add($sb.ToString()) }

                $cs = "Server=$Server;Database=master"
                $conn = New-Object System.Data.SqlClient.SqlConnection $cs
                $conn.Open()
                try {
                    foreach ($batch in $batches) {
                        if ([string]::IsNullOrWhiteSpace($batch)) { continue }
                        $cmd = $conn.CreateCommand()
                        $reader = $cmd.ExecuteReader()
                        try {
                            do {
                                if ($reader.FieldCount -gt 0) {
                                    $cols = 0..($reader.FieldCount - 1) | ForEach-Object { $reader.GetName($_) }
                                    $rows = [System.Collections.Generic.List[object]]::new()
                                    while ($reader.Read()) {
                                        $o = [ordered]@{}
                                        for ($i = 0; $i -lt $reader.FieldCount; $i++) {
                                            $o[[string]$cols[$i]] = $reader.GetValue($i)
                                        }
                                        $rows.Add([pscustomobject]$o)
                                    }
                                }
                            } while ($reader.NextResult())
                        }
                        finally { $reader.Close() }
                    }
                }
                finally { $conn.Close() }
            }
            """;

        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///invoke-sql-file.ps1", text);
        var function = analysis.GetHover(new LspPosition(0, 12)) ??
            throw new InvalidOperationException("Function hover was not produced.");
        var variable = analysis.GetHover(new LspPosition(8, 6)) ??
            throw new InvalidOperationException("Variable hover was not produced.");

        await Assert.That(analysis.Diagnostics.Any(diagnostic => diagnostic.Severity == 1)).IsFalse();
        await Assert.That(function.Value).Contains("function Invoke-SqlFile");
        await Assert.That(variable.Value).Contains("$vars:");
    }

    [Test]
    public async Task AnalyzeDocument_GenericListConstructor_InfersListAndElementTypes()
    {
        const string text = """
            function New-Batches {
                $batches = [System.Collections.Generic.List[string]]::new()
                $batches.Add('first')
                foreach ($batch in $batches) {
                    $batch.Trim()
                }
                return $batches
            }
            """;
        var source = SourceText.From(text);
        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///batches.ps1", text);
        var assignment = analysis.GetHover(ToLspPosition(
            source,
            text.IndexOf("$batches", StringComparison.Ordinal) + 2)) ??
            throw new InvalidOperationException("List assignment hover was not produced.");
        var loopVariable = analysis.GetHover(ToLspPosition(
            source,
            text.IndexOf("$batch in", StringComparison.Ordinal) + 2)) ??
            throw new InvalidOperationException("List element hover was not produced.");
        var addMethod = analysis.GetHover(ToLspPosition(
            source,
            text.IndexOf(".Add", StringComparison.Ordinal) + 2)) ??
            throw new InvalidOperationException("Imported List.Add hover was not produced.");
        var returnedValue = analysis.GetHover(ToLspPosition(
            source,
            text.LastIndexOf("$batches", StringComparison.Ordinal) + 2)) ??
            throw new InvalidOperationException("Returned list hover was not produced.");

        await Assert.That(analysis.Diagnostics.Any(diagnostic => diagnostic.Severity == 1)).IsFalse();
        await Assert.That(assignment.Value).Contains("$batches: List[string]");
        await Assert.That(loopVariable.Value).Contains("$batch: string");
        await Assert.That(addMethod.Value).Contains("void Add(string item)");
        await Assert.That(addMethod.Value).Contains("Imported .NET method");
        await Assert.That(returnedValue.Value).Contains("$batches: List[string]");
        await Assert.That(analysis.InlayHints).Contains(hint => hint.Label == ": List[string]");
        await Assert.That(analysis.InlayHints).Contains(hint => hint.Label == ": string");
    }

    [Test]
    public async Task AnalyzeDocument_NewObject_ImportsDotNetTypeAndMethodReturnTypes()
    {
        const string text = """
            function Open-Database {
                param([string]$ConnectionString)
                $conn = New-Object System.Data.SqlClient.SqlConnection $ConnectionString
                $cmd = $conn.CreateCommand()
                $conn.Open()
                $conn.Close()
            }
            """;
        var source = SourceText.From(text);
        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///database.ps1", text);
        var connection = analysis.GetHover(ToLspPosition(
            source,
            text.IndexOf("$conn =", StringComparison.Ordinal) + 2)) ??
            throw new InvalidOperationException("SqlConnection hover was not produced.");
        var createCommand = analysis.GetHover(ToLspPosition(
            source,
            text.IndexOf(".CreateCommand", StringComparison.Ordinal) + 2)) ??
            throw new InvalidOperationException("CreateCommand hover was not produced.");
        var command = analysis.GetHover(ToLspPosition(
            source,
            text.IndexOf("$cmd =", StringComparison.Ordinal) + 2)) ??
            throw new InvalidOperationException("SqlCommand hover was not produced.");
        var openMethod = analysis.GetHover(ToLspPosition(
            source,
            text.IndexOf(".Open", StringComparison.Ordinal) + 2)) ??
            throw new InvalidOperationException("SqlConnection.Open hover was not produced.");

        await Assert.That(analysis.Diagnostics.Any(diagnostic => diagnostic.Severity == 1)).IsFalse();
        await Assert.That(connection.Value).Contains("$conn: SqlConnection");
        await Assert.That(createCommand.Value).Contains("SqlCommand CreateCommand()");
        await Assert.That(command.Value).Contains("$cmd: SqlCommand");
        await Assert.That(
            openMethod.Value.Contains(
                "Opens a database connection with the property settings specified by the ConnectionString.",
                StringComparison.Ordinal) ||
            openMethod.Value.Contains(
                "Imported .NET method on `System.Data.SqlClient.SqlConnection`.",
                StringComparison.Ordinal)).IsTrue();
        await Assert.That(analysis.InlayHints).Contains(hint => hint.Label == ": SqlConnection");
        await Assert.That(analysis.InlayHints).Contains(hint => hint.Label == ": SqlCommand");
    }

    [Test]
    public async Task AnalyzeDocument_StaticDotNetMethod_InfersReturnTypeAndMember()
    {
        const string text = """
            function Get-StepDirectory {
                param([hashtable]$Step)
                $dir = [System.IO.Path]::GetDirectoryName($Step.Path)
                return $dir
            }
            """;
        var source = SourceText.From(text);
        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///step.ps1", text);
        var assignment = analysis.GetHover(ToLspPosition(
            source,
            text.IndexOf("$dir", StringComparison.Ordinal) + 2)) ??
            throw new InvalidOperationException("Directory assignment hover was not produced.");
        var method = analysis.GetHover(ToLspPosition(
            source,
            text.IndexOf("GetDirectoryName", StringComparison.Ordinal) + 2)) ??
            throw new InvalidOperationException("Static method hover was not produced.");
        var returnedValue = analysis.GetHover(ToLspPosition(
            source,
            text.LastIndexOf("$dir", StringComparison.Ordinal) + 2)) ??
            throw new InvalidOperationException("Returned directory hover was not produced.");

        await Assert.That(analysis.Diagnostics.Any(diagnostic => diagnostic.Severity == 1)).IsFalse();
        await Assert.That(assignment.Value).Contains("$dir: string");
        await Assert.That(method.Value).Contains("string GetDirectoryName(");
        await Assert.That(method.Value).Contains("Imported .NET method");
        await Assert.That(returnedValue.Value).Contains("$dir: string");
        await Assert.That(analysis.InlayHints).Contains(hint => hint.Label == ": string");
    }

    [Test]
    public async Task AnalyzeDocument_NestedDotNetProperties_ResolveEveryReceiver()
    {
        const string text = """
            function Measure-Work {
                $sw = [System.Diagnostics.Stopwatch]::StartNew()
                $sw.Stop()
                $seconds = $sw.Elapsed.TotalSeconds
                return $seconds
            }
            """;
        var source = SourceText.From(text);
        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///measure.ps1", text);
        var elapsed = analysis.GetHover(ToLspPosition(
            source,
            text.IndexOf(".Elapsed", StringComparison.Ordinal) + 2)) ??
            throw new InvalidOperationException("Elapsed property hover was not produced.");
        var totalSeconds = analysis.GetHover(ToLspPosition(
            source,
            text.IndexOf(".TotalSeconds", StringComparison.Ordinal) + 2)) ??
            throw new InvalidOperationException("TotalSeconds property hover was not produced.");
        var seconds = analysis.GetHover(ToLspPosition(
            source,
            text.IndexOf("$seconds =", StringComparison.Ordinal) + 2)) ??
            throw new InvalidOperationException("Seconds variable hover was not produced.");
        var function = analysis.GetHover(ToLspPosition(
            source,
            text.IndexOf("Measure-Work", StringComparison.Ordinal) + 2)) ??
            throw new InvalidOperationException("Function hover was not produced.");

        await Assert.That(analysis.Diagnostics.Any(diagnostic => diagnostic.Severity == 1)).IsFalse();
        await Assert.That(elapsed.Value).Contains("Elapsed: TimeSpan");
        await Assert.That(totalSeconds.Value).Contains("TotalSeconds: double");
        await Assert.That(seconds.Value).Contains("$seconds: double");
        await Assert.That(function.Value).Contains("function Measure-Work(): double");
    }

    [Test]
    public async Task AnalyzeDocument_HashtableParameter_InfersPossiblePropertiesThroughCallChain()
    {
        const string text = """
            $AuditSteps = @(
                @{ Type = 'Sql'; Path = 'Run.sql' }
                @{ Type = 'Cmd'; Path = 'Run.cmd'; SetAuditEnv = $true }
            )

            function Invoke-Step {
                param([hashtable]$Step)
                if ($Step.SetAuditEnv) { $env:ARM_DC_AUDIT_DATETIME = 'today' }
                $Step.Path
            }

            function Invoke-StepBatch {
                param([hashtable]$Candidate)
                Invoke-Step -Step $Candidate
            }

            $AuditSteps | ForEach-Object { Invoke-StepBatch -Candidate $_ }
            """;
        var source = SourceText.From(text);
        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///steps.ps1", text);
        var setAuditEnv = analysis.GetHover(ToLspPosition(
            source,
            text.IndexOf(".SetAuditEnv", StringComparison.Ordinal) + 2)) ??
            throw new InvalidOperationException("SetAuditEnv property hover was not produced.");
        var path = analysis.GetHover(ToLspPosition(
            source,
            text.IndexOf("$Step.Path", StringComparison.Ordinal) + 7)) ??
            throw new InvalidOperationException("Path property hover was not produced.");

        await Assert.That(analysis.Diagnostics.Any(diagnostic => diagnostic.Severity == 1)).IsFalse();
        await Assert.That(setAuditEnv.Value).Contains("SetAuditEnv?: bool");
        await Assert.That(setAuditEnv.Value).Contains("Possible duck-typed property (optional)");
        await Assert.That(path.Value).Contains("Path: string");
        await Assert.That(path.Value).Contains("inferred from calls to this function");
    }

    [Test]
    public async Task AnalyzeDocument_HashtableParameter_UsesIndexedShapePassedAtCallSite()
    {
        const string text = """
            function Read-SqlcmdBatches {
                param([string[]]$Lines, [hashtable]$Vars)
                $Vars
                Read-SqlcmdBatches -Lines $Lines -Vars $Vars
            }

            $vars = @{}
            $vars['DataComparisonDateTime'] = '2026-07-16'
            $vars['FinancialYear'] = '2026'
            Read-SqlcmdBatches -Lines @('select 1') -Vars $vars
            """;
        var source = SourceText.From(text);
        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///batches.ps1", text);
        var parameterDeclaration = text.IndexOf("$Vars", StringComparison.Ordinal);
        var parameterReadOffset = text.IndexOf("$Vars", parameterDeclaration + 1, StringComparison.Ordinal);
        var forwardedReadOffset = text.IndexOf("$Vars", parameterReadOffset + 1, StringComparison.Ordinal);
        var parameterRead = analysis.GetHover(ToLspPosition(
            source,
            parameterReadOffset + 2)) ??
            throw new InvalidOperationException("Hashtable parameter hover was not produced.");
        var forwardedRead = analysis.GetHover(ToLspPosition(
            source,
            forwardedReadOffset + 2)) ??
            throw new InvalidOperationException("Forwarded hashtable hover was not produced.");
        var callSiteValue = analysis.GetHover(ToLspPosition(
            source,
            text.LastIndexOf("$vars", StringComparison.Ordinal) + 2)) ??
            throw new InvalidOperationException("Call-site hashtable hover was not produced.");

        await Assert.That(analysis.Diagnostics.Any(diagnostic => diagnostic.Severity == 1)).IsFalse();
        foreach (var hover in new[] { parameterRead, forwardedRead, callSiteValue })
        {
            await Assert.That(hover.Value).Contains("DataComparisonDateTime?: string");
            await Assert.That(hover.Value).Contains("FinancialYear?: string");
        }
    }

    [Test]
    public async Task AnalyzeDocument_HashtableParameter_ClimbsMutatedObjectPlan()
    {
        const string text = """
            $AuditSteps = @(
                @{ Type = 'Sql'; Path = 'Run.sql' }
                @{ Type = 'Cmd'; Path = 'Run.cmd'; SetAuditEnv = $true }
            )

            function Invoke-Step {
                param([hashtable]$Step)
                if ($Step.SetAuditEnv) { 'set environment' }
            }

            $plan = [System.Collections.Generic.List[object]]::new()
            foreach ($s in $AuditSteps) {
                $plan.Add([pscustomobject]@{ Step = $s; Audit = $null; Label = $s.Type })
            }

            foreach ($item in $plan) {
                Invoke-Step -Step $item.Step
            }
            """;
        var source = SourceText.From(text);
        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///plan.ps1", text);
        var plan = analysis.GetHover(ToLspPosition(
            source,
            text.IndexOf("$plan =", StringComparison.Ordinal) + 2)) ??
            throw new InvalidOperationException("Plan variable hover was not produced.");
        var item = analysis.GetHover(ToLspPosition(
            source,
            text.IndexOf("$item in", StringComparison.Ordinal) + 2)) ??
            throw new InvalidOperationException("Plan element hover was not produced.");
        var step = analysis.GetHover(ToLspPosition(
            source,
            text.LastIndexOf("$item.Step", StringComparison.Ordinal) + 7)) ??
            throw new InvalidOperationException("Nested Step property hover was not produced.");
        var hover = analysis.GetHover(ToLspPosition(
            source,
            text.IndexOf(".SetAuditEnv", StringComparison.Ordinal) + 2)) ??
            throw new InvalidOperationException("SetAuditEnv property hover was not produced.");

        await Assert.That(analysis.Diagnostics.Any(diagnostic => diagnostic.Severity == 1)).IsFalse();
        await Assert.That(plan.Value).Contains("$plan: List[object]");
        await Assert.That(item.Value).Contains("$item: @{ Step:");
        await Assert.That(item.Value).Contains("SetAuditEnv?: bool");
        await Assert.That(step.Value).Contains("Step: @{ Type: string; Path: string; SetAuditEnv?: bool }");
        await Assert.That(analysis.InlayHints).Contains(hint => hint.Label == ": List[object]");
        await Assert.That(analysis.InlayHints).Contains(hint => hint.Label.Contains("Step: @{"));
        await Assert.That(hover.Value).Contains("SetAuditEnv?: bool");
        await Assert.That(hover.Value).Contains("Possible duck-typed property (optional)");
    }

    [Test]
    public async Task AnalyzeDocument_AssignmentInsideSingleLineBlock_StopsAtClosingBrace()
    {
        const string text = """
            param([string]$Server)
            $cfg = Get-Content -Raw appsettings.json | ConvertFrom-Json
            $cfg.Audits
            $cfg.DataComparisonDateTime
            $cfg.FinancialYear
            $cfg.SubmissionDate
            $cfg.RestoreScript
            if (-not $Server) { $Server = $cfg.Server }

            function Invoke-SqlFile {
                param([string]$Server, [string]$Path, [hashtable]$Audit)
            }

            function Invoke-Step {
                param([hashtable]$Step, [string]$Server, [hashtable]$Audit)
                Invoke-SqlFile -Server $Server -Path $Step.Path -Audit $Audit
            }

            $plan = [System.Collections.Generic.List[object]]::new()
            $plan.Add([pscustomobject]@{ Step = @{}; Audit = @{} })
            foreach ($item in $plan) {
                Invoke-Step -Step $item.Step -Server $Server -Audit $item.Audit
            }
            """;
        var source = SourceText.From(text);
        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///rebuild-and-load.ps1", text);
        var server = analysis.GetHover(ToLspPosition(
            source,
            text.LastIndexOf("$Server", StringComparison.Ordinal) + 2)) ??
            throw new InvalidOperationException("Server argument hover was not produced.");

        await Assert.That(string.Join("\n", analysis.Diagnostics
            .Where(diagnostic => diagnostic.Severity == 1)
            .Select(diagnostic => diagnostic.Message))).IsEmpty();
        await Assert.That(server.Value).Contains("$Server: string");
    }

    [Test]
    public async Task AnalyzeDocument_ScriptControlFlow_UsesSharedScopeInference()
    {
        const string text = """
            $values = [System.Collections.Generic.List[string]]::new()
            if ($true) {
                $builder = [System.Text.StringBuilder]::new()
                $values.Add('first')
            }
            while ($false) {
                $builder.Append('never')
                break
            }
            foreach ($value in $values) {
                $value.Trim()
            }
            """;
        var source = SourceText.From(text);
        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///control-flow.ps1", text);
        var builder = analysis.GetHover(ToLspPosition(
            source,
            text.IndexOf("$builder =", StringComparison.Ordinal) + 2)) ??
            throw new InvalidOperationException("Builder hover was not produced.");
        var append = analysis.GetHover(ToLspPosition(
            source,
            text.IndexOf(".Append", StringComparison.Ordinal) + 2)) ??
            throw new InvalidOperationException("Append method hover was not produced.");
        var value = analysis.GetHover(ToLspPosition(
            source,
            text.IndexOf("$value in", StringComparison.Ordinal) + 2)) ??
            throw new InvalidOperationException("Foreach value hover was not produced.");
        var trim = analysis.GetHover(ToLspPosition(
            source,
            text.IndexOf(".Trim", StringComparison.Ordinal) + 2)) ??
            throw new InvalidOperationException("Trim method hover was not produced.");

        await Assert.That(analysis.Diagnostics.Any(diagnostic => diagnostic.Severity == 1)).IsFalse();
        await Assert.That(builder.Value).Contains("$builder: StringBuilder");
        await Assert.That(append.Value).Contains("StringBuilder Append(");
        await Assert.That(value.Value).Contains("$value: string");
        await Assert.That(trim.Value).Contains("string Trim(");
    }

    [Test]
    public async Task AnalyzeDocument_CmdletBindingScriptParameters_SeedScriptScope()
    {
        const string text = """
            [CmdletBinding()]
            param(
                [string]$Server,              # defaults to configuration (primary)
                [switch]$SkipRestore,
                [switch]$AuditOnly,           # only audit steps (4-10): no restore
                [switch]$ContinueOnError,
                [switch]$ListOnly
            )

            if ($ListOnly) { $Server.Trim() }
            """;
        var source = SourceText.From(text);
        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///bound-script.ps1", text);
        var server = analysis.GetHover(ToLspPosition(
            source,
            text.IndexOf("$Server", StringComparison.Ordinal) + 2)) ??
            throw new InvalidOperationException("Server parameter hover was not produced.");
        var auditOnly = analysis.GetHover(ToLspPosition(
            source,
            text.IndexOf("$AuditOnly", StringComparison.Ordinal) + 2)) ??
            throw new InvalidOperationException("AuditOnly parameter hover was not produced.");
        var listOnlyReadOffset = text.LastIndexOf("$ListOnly", StringComparison.Ordinal);
        var listOnly = analysis.GetHover(ToLspPosition(source, listOnlyReadOffset + 2)) ??
            throw new InvalidOperationException("ListOnly read hover was not produced.");
        var definition = analysis.GetDefinition(
            ToLspPosition(source, listOnlyReadOffset + 2),
            "file:///bound-script.ps1") ??
            throw new InvalidOperationException("ListOnly definition was not produced.");

        await Assert.That(analysis.Diagnostics.Any(diagnostic => diagnostic.Severity == 1)).IsFalse();
        await Assert.That(server.Value).Contains("$Server: string");
        await Assert.That(auditOnly.Value).Contains("$AuditOnly: switch");
        await Assert.That(listOnly.Value).Contains("$ListOnly: switch");
        await Assert.That(definition.Range.Start).IsEqualTo(new LspPosition(6, 12));
    }

    [Test]
    public async Task AnalyzeDocument_ArrayOfHashtables_InfersMergedDuckType()
    {
        const string text = """
            $AuditSteps = @(
                @{ Name = 'Clear FTP published files'; Type = 'ClearFtp' }
                @{ Name = 'Generate DC audit + ref data'; Type = 'Sql'; Path = Join-Path $ArmDir '01.sql' }
                @{ Name = 'Stage submissions to FTP'; Type = 'Ps1'; Path = Join-Path $ArmDir 'Stage.ps1'; PassAudit = $true }
                @{ Name = 'Load sample data'; Type = 'Cmd'; Path = Join-Path $ArmDir 'Run.cmd'; SetAuditEnv = $true }
            )
            $AuditSteps
            """;

        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///audit.ps1", text);
        var assignment = analysis.GetHover(new LspPosition(0, 2)) ??
            throw new InvalidOperationException("Assignment hover was not produced.");
        var read = analysis.GetHover(new LspPosition(6, 2)) ??
            throw new InvalidOperationException("Read hover was not produced.");

        await Assert.That(analysis.Diagnostics.Any(diagnostic => diagnostic.Severity == 1)).IsFalse();
        await Assert.That(assignment.Value).Contains("Name: string");
        await Assert.That(assignment.Value).Contains("Type: string");
        await Assert.That(assignment.Value).Contains("Path?: string");
        await Assert.That(assignment.Value).Contains("PassAudit?: bool");
        await Assert.That(assignment.Value).Contains("SetAuditEnv?: bool");
        await Assert.That(read.Value).IsEqualTo(assignment.Value);
        await Assert.That(analysis.InlayHints.Single().Label).Contains("Path?: string");
    }

    [Test]
    public async Task AnalyzeDocument_ConditionalArrayAppend_RemainsTypedAtFollowingIf()
    {
        const string text = """
            $Audits = @()
            if ($cfg.Audits) {
                foreach ($a in $cfg.Audits) {
                    $Audits += @{ FinancialYear = [string]$a.FinancialYear }
                }
            }
            elseif ($cfg.DataComparisonDateTime) {
                $Audits += @{ FinancialYear = [string]$cfg.FinancialYear }
            }
            if ($Audits.Count -eq 0) {
                throw 'No audits configured.'
            }
            """;
        var source = SourceText.From(text);
        var readOffset = text.LastIndexOf("$Audits.Count", StringComparison.Ordinal);

        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///audits.ps1", text);
        var hover = analysis.GetHover(ToLspPosition(source, readOffset + 2)) ??
            throw new InvalidOperationException("Audits hover was not produced.");

        await Assert.That(analysis.Diagnostics.Any(diagnostic => diagnostic.Severity == 1)).IsFalse();
        await Assert.That(hover.Value).Contains("$Audits: @{ FinancialYear: string }[]");
    }

    [Test]
    public async Task AnalyzeDocument_ElseIfVariableHover_AccumulatesObservedProperties()
    {
        const string text = """
            $cfg = Get-Content -Raw -LiteralPath $cfgPath | ConvertFrom-Json
            if ($cfg.Audits) {
                foreach ($a in $cfg.Audits) { $a }
            }
            elseif ($cfg.DataComparisonDateTime) {
                $cfg
            }
            """;
        var source = SourceText.From(text);
        var offset = text.IndexOf("$cfg.DataComparisonDateTime", StringComparison.Ordinal);

        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///audits.ps1", text);
        var hover = analysis.GetHover(ToLspPosition(source, offset + 2)) ??
            throw new InvalidOperationException("Configuration hover was not produced.");

        await Assert.That(analysis.Diagnostics.Any(diagnostic => diagnostic.Severity == 1)).IsFalse();
        await Assert.That(hover.Value).Contains("$cfg: @{ Audits: any; DataComparisonDateTime: any }");
    }

    [Test]
    public async Task AnalyzeDocument_DuckTypedVariableMember_HasPropertyContext()
    {
        const string text = "$step = @{ Name = 'Run'; Path = Join-Path $PSScriptRoot 'Run.ps1' }\n$step.Path";

        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///step.ps1", text);
        var hover = analysis.GetHover(new LspPosition(1, 7)) ??
            throw new InvalidOperationException("Property hover was not produced.");

        await Assert.That(analysis.Diagnostics.Any(diagnostic => diagnostic.Severity == 1)).IsFalse();
        await Assert.That(hover.Value).Contains("Path: string");
        await Assert.That(hover.Value).Contains("Duck-typed property");
    }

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
    public async Task AnalyzeDocument_BuiltInCommandHoverSelectsMatchingParameterSet()
    {
        const string text = "Get-Content -LiteralPath ./file\nGet-Content -Path ./file";
        var analysis = DocumentAnalyzer.AnalyzeDocument("file:///test.ps1", text);

        var literalPathHover = analysis.GetHover(new LspPosition(0, 3)) ??
            throw new InvalidOperationException("LiteralPath command hover was not produced.");
        var pathHover = analysis.GetHover(new LspPosition(1, 3)) ??
            throw new InvalidOperationException("Path command hover was not produced.");

        await Assert.That(literalPathHover.Value).Contains("Get-Content -LiteralPath <string[]>");
        await Assert.That(literalPathHover.Value).DoesNotContain("Get-Content [-Path] <string[]>");
        await Assert.That(pathHover.Value).Contains("Get-Content [-Path] <string[]>");
        await Assert.That(pathHover.Value).DoesNotContain("Get-Content -LiteralPath <string[]>");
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
