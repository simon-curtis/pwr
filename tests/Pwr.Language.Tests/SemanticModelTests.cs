using Pwr.Language.Semantics;
using Pwr.Language.Semantics.Flow;
using Pwr.Language.Syntax.Expressions;
using Pwr.Language.Syntax.Statements;

namespace Pwr.Language.Tests;

public sealed class SemanticModelTests
{
    [Test]
    public async Task ParameterValidationAttributesProduceSemanticMetadata()
    {
        using var compilation = Compilation.CreateScript(
            "param([ValidateRange(1, 5)][ValidateSet(1, 3, 5)][int]$Count)");

        var model = compilation.GetSemanticModel();
        var parameter = model.Occurrences.Single(occurrence =>
            occurrence.Symbol.Kind == SemanticSymbolKind.Parameter).Symbol;

        await Assert.That(compilation.GetDiagnostics(model)).IsEmpty();
        await Assert.That(parameter.Validations.Select(validation => validation.Kind))
            .IsEquivalentTo([ParameterValidationKind.Range, ParameterValidationKind.Set]);
    }

    [Test]
    public async Task MalformedParameterValidationAttributesReportExactDiagnostics()
    {
        using var compilation = Compilation.CreateScript(
            "param([ValidateCount(4, 2)][ValidateRange(9, 1)][ValidatePattern('[')][string]$Value)");

        var diagnostics = compilation.GetDiagnostics();

        await Assert.That(diagnostics.Any(diagnostic => diagnostic.Message ==
            "ValidateCount bounds must be non-negative integers with minimum not greater than maximum."))
            .IsTrue();
        await Assert.That(diagnostics.Any(diagnostic => diagnostic.Message ==
            "ValidatePattern requires a valid regular expression.")).IsTrue();
        await Assert.That(diagnostics.Any(diagnostic => diagnostic.Message ==
            "ValidateRange bounds must have minimum not greater than maximum.")).IsTrue();
    }

    [Test]
    public async Task ParameterDefaultValue_ReportsStaticTypeMismatch()
    {
        using var compilation = Compilation.CreateScript("param([int]$Count = 'many')");

        var diagnostics = compilation.GetDiagnostics();

        await Assert.That(diagnostics.Any(diagnostic => diagnostic.Message.Contains(
            "Default value of type 'string'", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task MalformedEmptyArrayElementType_ReportsDiagnosticWithoutThrowing()
    {
        using var compilation = Compilation.CreateScript("param([[]]$Value)");

        var diagnostics = compilation.GetDiagnostics();

        await Assert.That(diagnostics).IsNotEmpty();
    }

    [Test]
    public async Task CoreClrAndGenericTypesResolveWithoutAHost()
    {
        const string source =
            "param([System.Text.StringBuilder]$Builder, [System.Collections.Generic.List[string]]$Items)";
        using var compilation = Compilation.CreateScript(source);

        var model = compilation.GetSemanticModel();

        await Assert.That(compilation.GetDiagnostics(model)).IsEmpty();
        await Assert.That(model.Occurrences.Any(occurrence =>
            occurrence.Symbol.Name == "$Builder" &&
            occurrence.Type.ClrType == typeof(System.Text.StringBuilder))).IsTrue();
        await Assert.That(model.Occurrences.Any(occurrence =>
            occurrence.Symbol.Name == "$Items" &&
            occurrence.Type.ClrType == typeof(List<string>))).IsTrue();
    }

    [Test]
    public async Task MissingExpression_RecoversAtNextStatementAndRetainsSemantics()
    {
        const string source = "$result =\n$output = 40 + 2\n$output";
        using var compilation = Compilation.CreateScript(source);

        var model = compilation.GetSemanticModel();
        var statements = compilation.SyntaxTree.Root.Statements;

        await Assert.That(statements).Count().IsEqualTo(3);
        var failedAssignment = (AssignmentStatementSyntax)statements[0];
        await Assert.That(failedAssignment.Expression).IsTypeOf<MissingExpressionSyntax>();
        await Assert.That(compilation.GetDiagnostics(model).Any(diagnostic =>
            diagnostic.Message.Contains("Expected an expression", StringComparison.Ordinal))).IsTrue();

        var validAssignment = (AssignmentStatementSyntax)statements[1];
        await Assert.That(model.GetTypeInfo(validAssignment.Expression).Type).IsEqualTo(TypeSymbol.Int);
        await Assert.That(model.Variables["$output"]).IsEqualTo(TypeSymbol.Int);

        var outputSymbol = model.GetDeclaredSymbol(validAssignment);
        await Assert.That(outputSymbol).IsNotNull();
        await Assert.That(model.FindReferences(outputSymbol!)).Count().IsEqualTo(2);
    }

    [Test]
    public async Task FlowSensitiveAssignment_PreservesOneSymbolAndOccurrenceTypes()
    {
        const string source = "$value = 1\n$value = 'text'\n$value";
        using var compilation = Compilation.CreateScript(source);

        var model = compilation.GetSemanticModel();
        var occurrences = model.Occurrences
            .Where(occurrence => occurrence.Symbol.Name.Equals("$value", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        await Assert.That(occurrences).Count().IsEqualTo(3);
        await Assert.That(occurrences[0].Type).IsEqualTo(TypeSymbol.Int);
        await Assert.That(occurrences[1].Type).IsEqualTo(TypeSymbol.String);
        await Assert.That(occurrences[2].Type).IsEqualTo(TypeSymbol.String);
        await Assert.That(occurrences.All(occurrence =>
            ReferenceEquals(occurrence.Symbol, occurrences[0].Symbol))).IsTrue();
    }

    [Test]
    public async Task StructuralArray_MergesOptionalProperties()
    {
        const string source = "$items = @(@{ Name = 'one'; Enabled = $true }, @{ Name = 'two' })";
        using var compilation = Compilation.CreateScript(source);

        var model = compilation.GetSemanticModel();
        var type = model.Variables["$items"];

        await Assert.That(type.ElementType).IsNotNull();
        var properties = type.ElementType!.Properties!;
        await Assert.That(properties.Single(property => property.Name == "Name").IsOptional).IsFalse();
        await Assert.That(properties.Single(property => property.Name == "Enabled").IsOptional).IsTrue();
    }

    [Test]
    public async Task FunctionRecovery_BindsFollowingBodyStatementInLocalScope()
    {
        const string source = """
            function Get-Thing($name {
                $result =
                $output = 40 + 2
                $output
            }
            """;
        using var compilation = Compilation.CreateScript(source);

        var function = (FunctionDeclarationSyntax)compilation.SyntaxTree.Root.Statements.Single();
        var model = compilation.GetSemanticModel();
        var diagnostics = compilation.GetDiagnostics(model);

        await Assert.That(function.CloseParenthesis).IsNotNull();
        await Assert.That(function.CloseParenthesis!.Span.Length).IsEqualTo(0);
        await Assert.That(function.Body.Statements).Count().IsEqualTo(3);
        await Assert.That(((AssignmentStatementSyntax)function.Body.Statements[0]).Expression)
            .IsTypeOf<MissingExpressionSyntax>();
        await Assert.That(diagnostics.Any(diagnostic =>
            diagnostic.Message.Contains("Expected CloseParenthesisToken", StringComparison.Ordinal))).IsTrue();
        await Assert.That(diagnostics.Any(diagnostic =>
            diagnostic.Message.Contains("Expected an expression", StringComparison.Ordinal))).IsTrue();

        var outputOccurrences = model.Occurrences
            .Where(occurrence => occurrence.Symbol.Name == "$output")
            .ToArray();
        await Assert.That(outputOccurrences).Count().IsEqualTo(2);
        await Assert.That(outputOccurrences.All(occurrence => occurrence.Type == TypeSymbol.Int)).IsTrue();
        await Assert.That(outputOccurrences.All(occurrence => occurrence.ScopeDepth == 1)).IsTrue();
        await Assert.That(model.Variables.ContainsKey("$output")).IsFalse();
    }

    [Test]
    public async Task DeclarationPass_BindsForwardFunctionCallToDefinition()
    {
        const string source = """
            Get-Thing 'value'
            function Get-Thing($name) {
                $name
            }
            """;
        using var compilation = Compilation.CreateScript(source);

        var model = compilation.GetSemanticModel();
        var call = (ExpressionStatementSyntax)compilation.SyntaxTree.Root.Statements[0];
        var command = (CommandExpressionSyntax)call.Expression;
        var function = (FunctionDeclarationSyntax)compilation.SyntaxTree.Root.Statements[1];
        var declared = model.GetDeclaredSymbol(function);
        var called = model.GetSymbolInfo(command).Symbol;

        await Assert.That(declared).IsNotNull();
        await Assert.That(called).IsSameReferenceAs(declared);
        await Assert.That(model.FindReferences(declared!)).Count().IsEqualTo(2);
    }

    [Test]
    public async Task ScriptParamBlock_SeedsTypedTopLevelScope()
    {
        const string source = """
            param([string]$Name, [switch]$Force)
            $copy = $Name
            $copy
            """;
        using var compilation = Compilation.CreateScript(source);

        var paramBlock = (ParamBlockSyntax)compilation.SyntaxTree.Root.Statements[0];
        var model = compilation.GetSemanticModel();

        await Assert.That(compilation.GetDiagnostics(model)).IsEmpty();
        await Assert.That(paramBlock.Parameters).Count().IsEqualTo(2);
        await Assert.That(model.Variables["$Name"]).IsEqualTo(TypeSymbol.String);
        await Assert.That(model.Variables["$Force"]).IsEqualTo(TypeSymbol.Switch);
        await Assert.That(model.Variables["$copy"]).IsEqualTo(TypeSymbol.String);
        await Assert.That(model.GetDeclaredSymbol(paramBlock.Parameters[0])).IsNotNull();
    }

    [Test]
    public async Task FunctionParamBlock_ResolvesDotNetTypeAndLocalRead()
    {
        const string source = """
            function Read-Builder {
                param([System.Text.StringBuilder]$Builder)
                $Builder
            }
            """;
        using var compilation = Compilation.CreateScript(source);

        var model = compilation.GetSemanticModel(new TestSemanticResolver());
        var builderOccurrences = model.Occurrences
            .Where(occurrence => occurrence.Symbol.Name == "$Builder")
            .ToArray();

        await Assert.That(compilation.GetDiagnostics(model)).IsEmpty();
        await Assert.That(builderOccurrences).Count().IsEqualTo(2);
        await Assert.That(builderOccurrences.All(occurrence =>
            occurrence.Type.ClrType == typeof(System.Text.StringBuilder))).IsTrue();
        await Assert.That(builderOccurrences.All(occurrence => occurrence.ScopeDepth == 1)).IsTrue();
    }

    [Test]
    public async Task MissingTypeConstraintClose_RecoversAtParameterVariable()
    {
        const string source = "param([string $Name, [int]$Count)\n$Name";
        using var compilation = Compilation.CreateScript(source);

        var paramBlock = (ParamBlockSyntax)compilation.SyntaxTree.Root.Statements[0];
        var model = compilation.GetSemanticModel();

        await Assert.That(paramBlock.Parameters).Count().IsEqualTo(2);
        await Assert.That(paramBlock.Parameters[0].TypeConstraint!.CloseBracket.Span.Length).IsEqualTo(0);
        await Assert.That(model.Variables["$Name"]).IsEqualTo(TypeSymbol.String);
        await Assert.That(model.Variables["$Count"]).IsEqualTo(TypeSymbol.Int);
        await Assert.That(compilation.GetDiagnostics(model).Any(diagnostic =>
            diagnostic.Message.Contains("Expected CloseBracketToken", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task FunctionCall_BindsNamedArgumentsToParameterDefinitions()
    {
        const string source = """
            function Invoke-Thing {
                param([string]$Name, [switch]$Force, [int]$Count)
            }
            Invoke-Thing -Na 'demo' -Force -Count 3
            """;
        using var compilation = Compilation.CreateScript(source);

        var model = compilation.GetSemanticModel();
        var function = model.Occurrences.Single(occurrence =>
            occurrence.Symbol.Kind == SemanticSymbolKind.Function &&
            occurrence.Role == SemanticOccurrenceRole.Declaration).Symbol;

        await Assert.That(compilation.GetDiagnostics(model)).IsEmpty();
        await Assert.That(function.Parameters).Count().IsEqualTo(3);
        foreach (var parameter in function.Parameters)
        {
            var references = model.FindReferences(parameter);
            await Assert.That(references).Count().IsEqualTo(2);
            await Assert.That(references.Any(reference =>
                reference.Role == SemanticOccurrenceRole.Argument)).IsTrue();
        }
    }

    [Test]
    public async Task FunctionCall_BindsPositionalArgumentsInDeclarationOrder()
    {
        const string source = """
            function Set-Thing {
                param([string]$Name, [int]$Count)
            }
            Set-Thing 'demo' 3
            """;
        using var compilation = Compilation.CreateScript(source);

        var model = compilation.GetSemanticModel();
        var arguments = model.Occurrences
            .Where(occurrence => occurrence.Role == SemanticOccurrenceRole.Argument)
            .ToArray();

        await Assert.That(compilation.GetDiagnostics(model)).IsEmpty();
        await Assert.That(arguments).Count().IsEqualTo(2);
        await Assert.That(arguments[0].Symbol.Name).IsEqualTo("$Name");
        await Assert.That(arguments[1].Symbol.Name).IsEqualTo("$Count");
    }

    [Test]
    public async Task FunctionCall_StructuralErrorsDoNotPreventFollowingBinding()
    {
        const string source = """
            function Invoke-Thing {
                param([string]$Name, [string]$Namespace, [switch]$Force)
            }
            Invoke-Thing -Missing value
            Invoke-Thing -Na value
            Invoke-Thing -Name
            Invoke-Thing -Force -Force
            Invoke-Thing one two three four
            $output = 40 + 2
            """;
        using var compilation = Compilation.CreateScript(source);

        var model = compilation.GetSemanticModel();
        var messages = compilation.GetDiagnostics(model)
            .Select(diagnostic => diagnostic.Message)
            .ToArray();

        await Assert.That(messages.Any(message => message.Contains("no parameter", StringComparison.Ordinal))).IsTrue();
        await Assert.That(messages.Any(message => message.Contains("ambiguous", StringComparison.Ordinal))).IsTrue();
        await Assert.That(messages.Any(message => message.Contains("requires an argument", StringComparison.Ordinal))).IsTrue();
        await Assert.That(messages.Any(message => message.Contains("more than once", StringComparison.Ordinal))).IsTrue();
        await Assert.That(messages.Any(message => message.Contains("too many positional", StringComparison.Ordinal))).IsTrue();
        await Assert.That(model.Variables["$output"]).IsEqualTo(TypeSymbol.Int);
    }

    [Test]
    public async Task FunctionOutput_ExplicitReturnTypesForwardTopLevelCall()
    {
        const string source = """
            $result = Get-Answer
            function Get-Answer {
                return 40 + 2
            }
            """;
        using var compilation = Compilation.CreateScript(source);

        var model = compilation.GetSemanticModel();
        var function = model.Occurrences.Single(occurrence =>
            occurrence.Symbol.Kind == SemanticSymbolKind.Function &&
            occurrence.Role == SemanticOccurrenceRole.Declaration).Symbol;

        await Assert.That(compilation.GetDiagnostics(model)).IsEmpty();
        await Assert.That(function.Type).IsEqualTo(TypeSymbol.Int);
        await Assert.That(function.Signature).IsEqualTo("Get-Answer(): int");
        await Assert.That(model.Variables["$result"]).IsEqualTo(TypeSymbol.Int);
    }

    [Test]
    public async Task FunctionSignature_UsesNameFirstParameterTypes()
    {
        const string source = """
            function Invoke-SqlFile {
                param([string]$Server, [string]$Path, [hashtable]$Audit)
            }
            """;
        using var compilation = Compilation.CreateScript(source);

        var model = compilation.GetSemanticModel();
        var function = model.Occurrences.Single(occurrence =>
            occurrence.Symbol.Kind == SemanticSymbolKind.Function &&
            occurrence.Role == SemanticOccurrenceRole.Declaration).Symbol;

        await Assert.That(compilation.GetDiagnostics(model)).IsEmpty();
        await Assert.That(function.Signature).IsEqualTo(
            "Invoke-SqlFile($Server: string, $Path: string, $Audit: hashtable): void");
    }

    [Test]
    public async Task FunctionOutput_ImplicitSuccessOutputAndMixedTypesAreInferred()
    {
        const string source = """
            function Get-Name {
                'PWR'
            }
            function Get-Mixed {
                1
                'two'
            }
            """;
        using var compilation = Compilation.CreateScript(source);

        var model = compilation.GetSemanticModel();
        var functions = model.Occurrences
            .Where(occurrence => occurrence.Symbol.Kind == SemanticSymbolKind.Function)
            .ToDictionary(occurrence => occurrence.Symbol.Name, occurrence => occurrence.Symbol.Type);

        await Assert.That(compilation.GetDiagnostics(model)).IsEmpty();
        await Assert.That(functions["Get-Name"]).IsEqualTo(TypeSymbol.String);
        await Assert.That(functions["Get-Mixed"]).IsEqualTo(TypeSymbol.Any);
    }

    [Test]
    public async Task ReturnWithoutExpression_DoesNotConsumeFollowingStatement()
    {
        const string source = """
            function Stop-Work {
                return
                $output = 40 + 2
            }
            """;
        using var compilation = Compilation.CreateScript(source);

        var functionSyntax = (FunctionDeclarationSyntax)compilation.SyntaxTree.Root.Statements.Single();
        var model = compilation.GetSemanticModel();
        var function = model.GetDeclaredSymbol(functionSyntax)!;

        await Assert.That(compilation.GetDiagnostics(model)).IsEmpty();
        await Assert.That(functionSyntax.Body.Statements).Count().IsEqualTo(2);
        await Assert.That(functionSyntax.Body.Statements[0]).IsTypeOf<ReturnStatementSyntax>();
        await Assert.That(function.Type).IsEqualTo(TypeSymbol.Void);
        await Assert.That(model.Occurrences.Single(occurrence =>
            occurrence.Symbol.Name == "$output").Type).IsEqualTo(TypeSymbol.Int);
    }

    [Test]
    public async Task IfElse_MergesExhaustiveBranchTypes()
    {
        const string source = """
            $value = 0
            if ($value -gt -1) {
                $value = 'yes'
            }
            else {
                $value = 'also yes'
            }
            $value
            """;
        using var compilation = Compilation.CreateScript(source);

        var model = compilation.GetSemanticModel();
        var ifStatement = (IfStatementSyntax)compilation.SyntaxTree.Root.Statements[1];

        await Assert.That(compilation.GetDiagnostics(model)).IsEmpty();
        await Assert.That(ifStatement.Clauses).Count().IsEqualTo(1);
        await Assert.That(ifStatement.ElseClause).IsNotNull();
        await Assert.That(model.GetTypeInfo(ifStatement.Clauses[0].Condition).Type).IsEqualTo(TypeSymbol.Bool);
        await Assert.That(model.Variables["$value"]).IsEqualTo(TypeSymbol.String);
    }

    [Test]
    public async Task IfWithoutElse_ConservativelyMergesChangedTypeToAny()
    {
        const string source = """
            $value = 1
            if ($true) {
                $value = 'changed'
            }
            $value
            """;
        using var compilation = Compilation.CreateScript(source);

        var model = compilation.GetSemanticModel();

        await Assert.That(compilation.GetDiagnostics(model)).IsEmpty();
        await Assert.That(model.Variables["$value"]).IsEqualTo(TypeSymbol.Any);
        await Assert.That(model.Occurrences.Last(occurrence =>
            occurrence.Symbol.Name == "$value").Type).IsEqualTo(TypeSymbol.Any);
    }

    [Test]
    public async Task ConditionalArrayAppend_PreservesStructuralElementType()
    {
        const string source = """
            $Audits = @()
            if ($cfg.Audits) {
                foreach ($a in $cfg.Audits) {
                    $Audits += @{
                        DataComparisonDateTime = [string]$a.DataComparisonDateTime
                        FinancialYear = [string]$a.FinancialYear
                        SubmissionDate = [string]$a.SubmissionDate
                    }
                }
            }
            elseif ($cfg.DataComparisonDateTime) {
                $Audits += @{
                    DataComparisonDateTime = [string]$cfg.DataComparisonDateTime
                    FinancialYear = [string]$cfg.FinancialYear
                    SubmissionDate = [string]$cfg.SubmissionDate
                }
            }
            if ($Audits.Count -eq 0) {
                throw 'No audits configured.'
            }
            """;
        using var compilation = Compilation.CreateScript(source);

        var model = compilation.GetSemanticModel();
        var audits = model.Variables["$Audits"];
        var properties = audits.ElementType?.Properties ??
            throw new InvalidOperationException("Audits did not retain a structural array element type.");

        await Assert.That(compilation.GetDiagnostics(model)).IsEmpty();
        await Assert.That(audits.ElementType).IsNotNull();
        await Assert.That(properties.Select(property => property.Name))
            .IsEquivalentTo(["DataComparisonDateTime", "FinancialYear", "SubmissionDate"]);
        await Assert.That(properties.All(property => property.Type == TypeSymbol.String))
            .IsTrue();
    }

    [Test]
    public async Task MissingIfCloseParenthesis_PreservesBodyAndFollowingStatement()
    {
        const string source = """
            if ($true {
                $inside = 1
            }
            $outside = 40 + 2
            """;
        using var compilation = Compilation.CreateScript(source);

        var ifStatement = (IfStatementSyntax)compilation.SyntaxTree.Root.Statements[0];
        var model = compilation.GetSemanticModel();

        await Assert.That(ifStatement.Clauses[0].CloseParenthesis.Span.Length).IsEqualTo(0);
        await Assert.That(ifStatement.Clauses[0].Body.Statements).Count().IsEqualTo(1);
        await Assert.That(compilation.SyntaxTree.Root.Statements).Count().IsEqualTo(2);
        await Assert.That(model.Variables["$outside"]).IsEqualTo(TypeSymbol.Int);
        await Assert.That(compilation.GetDiagnostics(model).Any(diagnostic =>
            diagnostic.Message.Contains("Expected CloseParenthesisToken", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task FunctionControlFlowGraph_ModelsConditionalReturns()
    {
        const string source = """
            function Get-Value($flag) {
                if ($flag) {
                    return 1
                }
                else {
                    return 2
                }
            }
            """;
        using var compilation = Compilation.CreateScript(source);

        var model = compilation.GetSemanticModel();
        var functionSyntax = (FunctionDeclarationSyntax)compilation.SyntaxTree.Root.Statements.Single();
        var function = model.GetDeclaredSymbol(functionSyntax)!;
        var graph = model.GetControlFlowGraph(function)!;

        await Assert.That(compilation.GetDiagnostics(model)).IsEmpty();
        await Assert.That(function.Type).IsEqualTo(TypeSymbol.Int);
        await Assert.That(graph.Blocks.Count(block => block.Kind == BasicBlockKind.Entry)).IsEqualTo(1);
        await Assert.That(graph.Blocks.Count(block => block.Kind == BasicBlockKind.Exit)).IsEqualTo(1);
        await Assert.That(graph.Blocks.Count(block => block.Kind == BasicBlockKind.Condition)).IsEqualTo(1);
        await Assert.That(graph.Edges.Count(edge => edge.Kind == ControlFlowBranchKind.WhenTrue)).IsEqualTo(1);
        await Assert.That(graph.Edges.Count(edge => edge.Kind == ControlFlowBranchKind.WhenFalse)).IsEqualTo(1);
        await Assert.That(graph.Edges.Count(edge =>
            graph.Blocks[edge.From].Operations.OfType<ReturnStatementSyntax>().Any() &&
            graph.Blocks[edge.To].Kind == BasicBlockKind.Exit)).IsEqualTo(2);
    }

    [Test]
    public async Task ForEach_InfersElementTypeAndMergesTheZeroIterationPath()
    {
        const string source = """
            foreach ($item in @(1, 2, 3)) {
                $inside = $item + 1
            }
            $outside = 40 + 2
            """;
        using var compilation = Compilation.CreateScript(source);

        var model = compilation.GetSemanticModel();
        var loop = (ForEachStatementSyntax)compilation.SyntaxTree.Root.Statements[0];
        var itemOccurrences = model.Occurrences
            .Where(occurrence => occurrence.Symbol.Name == "$item")
            .ToArray();

        await Assert.That(compilation.GetDiagnostics(model)).IsEmpty();
        await Assert.That(model.GetTypeInfo(loop.Collection).Type.ElementType).IsEqualTo(TypeSymbol.Int);
        await Assert.That(itemOccurrences).Count().IsEqualTo(2);
        await Assert.That(itemOccurrences.All(occurrence => occurrence.Type == TypeSymbol.Int)).IsTrue();
        await Assert.That(model.Variables["$item"]).IsEqualTo(TypeSymbol.Any);
        await Assert.That(model.Variables["$inside"]).IsEqualTo(TypeSymbol.Any);
        await Assert.That(model.Variables["$outside"]).IsEqualTo(TypeSymbol.Int);
    }

    [Test]
    public async Task While_MergesBodyWritesWithTheZeroIterationPath()
    {
        const string source = """
            $value = 1
            while ($value -gt 0) {
                $value = 'done'
                break
            }
            $value
            """;
        using var compilation = Compilation.CreateScript(source);

        var model = compilation.GetSemanticModel();
        var loop = (WhileStatementSyntax)compilation.SyntaxTree.Root.Statements[1];

        await Assert.That(compilation.GetDiagnostics(model)).IsEmpty();
        await Assert.That(model.GetTypeInfo(loop.Condition).Type).IsEqualTo(TypeSymbol.Bool);
        await Assert.That(model.Variables["$value"]).IsEqualTo(TypeSymbol.Any);
        await Assert.That(model.Occurrences.Last(occurrence =>
            occurrence.Symbol.Name == "$value").Type).IsEqualTo(TypeSymbol.Any);
    }

    [Test]
    public async Task MissingWhileCloseParenthesis_PreservesBodyAndFollowingStatement()
    {
        const string source = """
            while ($true {
                $inside = 1
                break
            }
            $outside = 40 + 2
            """;
        using var compilation = Compilation.CreateScript(source);

        var loop = (WhileStatementSyntax)compilation.SyntaxTree.Root.Statements[0];
        var model = compilation.GetSemanticModel();

        await Assert.That(loop.CloseParenthesis.Span.Length).IsEqualTo(0);
        await Assert.That(loop.Body.Statements).Count().IsEqualTo(2);
        await Assert.That(compilation.SyntaxTree.Root.Statements).Count().IsEqualTo(2);
        await Assert.That(model.Variables["$outside"]).IsEqualTo(TypeSymbol.Int);
    }

    [Test]
    public async Task LoopControl_ReportsOutsideLoopsWithoutStoppingBinding()
    {
        const string source = "break\ncontinue\n$output = 40 + 2";
        using var compilation = Compilation.CreateScript(source);

        var model = compilation.GetSemanticModel();
        var messages = compilation.GetDiagnostics(model).Select(diagnostic => diagnostic.Message).ToArray();

        await Assert.That(messages.Count(message =>
            message.Contains("only valid inside a loop", StringComparison.Ordinal))).IsEqualTo(2);
        await Assert.That(model.Variables["$output"]).IsEqualTo(TypeSymbol.Int);
    }

    [Test]
    public async Task LabelledLoopControl_HasFirstClassRecoverableSyntax()
    {
        const string source = "break outer\ncontinue outer";
        using var compilation = Compilation.CreateScript(source);

        var model = compilation.GetSemanticModel();

        await Assert.That(compilation.SyntaxTree.Root.Statements).Count().IsEqualTo(2);
        await Assert.That(compilation.SyntaxTree.Root.Statements[0]).IsTypeOf<BreakStatementSyntax>();
        await Assert.That(((BreakStatementSyntax)compilation.SyntaxTree.Root.Statements[0]).Label!.Text)
            .IsEqualTo("outer");
        await Assert.That(compilation.SyntaxTree.Root.Statements[1]).IsTypeOf<ContinueStatementSyntax>();
        await Assert.That(((ContinueStatementSyntax)compilation.SyntaxTree.Root.Statements[1]).Label!.Text)
            .IsEqualTo("outer");
        await Assert.That(compilation.GetDiagnostics(model)).Count().IsEqualTo(2);
    }

    [Test]
    public async Task FunctionControlFlowGraph_ModelsLoopBackBreakAndContinueEdges()
    {
        const string source = """
            function Invoke-Loop {
                foreach ($item in @(1, 2)) {
                    if ($item -gt 1) {
                        break
                    }
                    continue
                }
                return 42
            }
            """;
        using var compilation = Compilation.CreateScript(source);

        var model = compilation.GetSemanticModel();
        var functionSyntax = (FunctionDeclarationSyntax)compilation.SyntaxTree.Root.Statements.Single();
        var graph = model.GetControlFlowGraph(model.GetDeclaredSymbol(functionSyntax)!)!;
        var loopCondition = graph.Blocks.Single(block =>
            block.Kind == BasicBlockKind.Condition &&
            block.Operations.Contains(((ForEachStatementSyntax)functionSyntax.Body.Statements[0]).Collection));
        var breakBlock = graph.Blocks.Single(block =>
            block.Operations.OfType<BreakStatementSyntax>().Any());
        var continueBlock = graph.Blocks.Single(block =>
            block.Operations.OfType<ContinueStatementSyntax>().Any());

        await Assert.That(compilation.GetDiagnostics(model)).IsEmpty();
        await Assert.That(graph.Edges.Any(edge =>
            edge.From == continueBlock.Id && edge.To == loopCondition.Id)).IsTrue();
        await Assert.That(graph.Edges.Any(edge => edge.From == breakBlock.Id &&
            edge.To != loopCondition.Id && graph.Blocks[edge.To].Kind == BasicBlockKind.Block)).IsTrue();
        await Assert.That(graph.Edges.Any(edge =>
            edge.From == loopCondition.Id && edge.Kind == ControlFlowBranchKind.WhenFalse)).IsTrue();
    }

    private sealed class TestSemanticResolver : ISemanticResolver
    {
        public bool TryResolveType(string name, out TypeSymbol type)
        {
            type = name.Equals("System.Text.StringBuilder", StringComparison.OrdinalIgnoreCase)
                ? new TypeSymbol("StringBuilder", typeof(System.Text.StringBuilder))
                : null!;
            return type is not null;
        }

        public bool TryResolveVariable(string name, out SemanticSymbolDefinition definition)
        {
            definition = null!;
            return false;
        }

        public bool TryResolveCommand(
            string name,
            IReadOnlyList<string> arguments,
            out SemanticSymbolDefinition definition)
        {
            definition = null!;
            return false;
        }

        public bool TryResolveMember(
            TypeSymbol receiverType,
            string memberName,
            out SemanticSymbolDefinition definition)
        {
            definition = null!;
            return false;
        }
    }
}
