using Pwr.Language.Syntax;
using Pwr.Language.Syntax.Expressions;
using Pwr.Language.Syntax.Statements;

namespace Pwr.Language.Tests;

public sealed class ParserCompletenessTests
{
    [Test]
    public async Task Parse_NativeDoubleDashArgumentRemainsOneCommandValue()
    {
        using var tree = SyntaxTree.Parse("dotnet --version");

        var statement = (ExpressionStatementSyntax)tree.Root.Statements.Single();
        var command = (CommandExpressionSyntax)statement.Expression;
        var argument = (NameExpressionSyntax)command.Arguments.Single();
        await Assert.That(tree.Diagnostics).IsEmpty();
        await Assert.That(argument.Identifier.Text).IsEqualTo("--version");
    }

    [Test]
    public async Task Parse_UsingNamedBlocksTrapAndFunctionVariants_AreFirstClass()
    {
        const string source = """
            using namespace System.Text
            using module './helpers.psm1'
            filter Select-Enabled { process { $_ } }
            workflow Invoke-Legacy { begin { $started = $true } end { $done = $true } }
            trap [System.Exception] { continue }
            """;

        using var tree = SyntaxTree.Parse(source);

        await Assert.That(tree.Diagnostics).IsEmpty();
        var directives = tree.Root.Statements.OfType<UsingStatementSyntax>().ToArray();
        await Assert.That(directives).Count().IsEqualTo(2);
        await Assert.That(directives[0].DirectiveKind!.Kind).IsEqualTo(SyntaxKind.NamespaceKeyword);
        await Assert.That(directives[0].Name.Text).IsEqualTo("System.Text");
        await Assert.That(directives[1].Name.Text).IsEqualTo("'./helpers.psm1'");
        var functions = tree.Root.Statements.OfType<FunctionDeclarationSyntax>().ToArray();
        await Assert.That(functions).Count().IsEqualTo(2);
        await Assert.That(functions[0].FunctionKeyword.Kind).IsEqualTo(SyntaxKind.FilterKeyword);
        await Assert.That(functions[0].Body.Statements.Single()).IsTypeOf<NamedBlockStatementSyntax>();
        await Assert.That(functions[1].FunctionKeyword.Kind).IsEqualTo(SyntaxKind.WorkflowKeyword);
        await Assert.That(tree.Root.Statements[^1]).IsTypeOf<TrapStatementSyntax>();
    }

    [Test]
    public async Task Parse_EnumDeclaration_PreservesBaseTypeMembersAndValues()
    {
        const string source = """
            enum Status : int {
                Pending
                Running = 4
                Complete
            }
            """;

        using var tree = SyntaxTree.Parse(source);

        await Assert.That(tree.Diagnostics).IsEmpty();
        var declaration = (EnumDeclarationSyntax)tree.Root.Statements.Single();
        await Assert.That(declaration.Name.Text).IsEqualTo("Status");
        await Assert.That(declaration.UnderlyingType!.Text).IsEqualTo("int");
        await Assert.That(declaration.Members).Count().IsEqualTo(3);
        var running = declaration.Members[1];
        await Assert.That(running.Name.Text).IsEqualTo("Running");
        await Assert.That(((LiteralExpressionSyntax)running.Value!).Value).IsEqualTo(4L);
    }

    [Test]
    public async Task ScriptBlockParamBlockAllowsFollowingStatementWithoutSeparator()
    {
        const string source =
            "$conn.add_InfoMessage([System.EventHandler] { param($s, $e) Write-Host $e })";

        using var tree = SyntaxTree.Parse(source);

        await Assert.That(tree.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task FormatOperatorAcceptsCommaSeparatedArguments()
    {
        const string source =
            "$plan.Add(@{ Label = (\"{0} [FY {1}]\" -f $name, $year) })";

        using var tree = SyntaxTree.Parse(source);

        await Assert.That(tree.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Parse_RemainingControlFlow_UsesFirstClassNodes()
    {
        const string source = """
            for ($i = 0; $i -lt 3; $i++) { continue }
            do { break } until ($true)
            switch -Regex ($value) { 'a' { return 1 } default { return 0 } }
            try { throw 'failed' } catch [System.Exception] { exit 2 } finally { $done = $true }
            """;

        using var tree = SyntaxTree.Parse(source);

        await Assert.That(tree.Diagnostics).IsEmpty();
        await Assert.That(tree.Root.Statements[0]).IsTypeOf<ForStatementSyntax>();
        var forStatement = (ForStatementSyntax)tree.Root.Statements[0];
        await Assert.That(forStatement.Initializer).IsTypeOf<AssignmentExpressionSyntax>();
        await Assert.That(forStatement.Iterator).IsTypeOf<PostfixUnaryExpressionSyntax>();
        await Assert.That(tree.Root.Statements[1]).IsTypeOf<DoStatementSyntax>();
        await Assert.That(((DoStatementSyntax)tree.Root.Statements[1]).IsUntil).IsTrue();
        await Assert.That(tree.Root.Statements[2]).IsTypeOf<SwitchStatementSyntax>();
        await Assert.That(((SwitchStatementSyntax)tree.Root.Statements[2]).Clauses).Count().IsEqualTo(2);
        await Assert.That(tree.Root.Statements[3]).IsTypeOf<TryStatementSyntax>();
        var tryStatement = (TryStatementSyntax)tree.Root.Statements[3];
        await Assert.That(tryStatement.Catches).Count().IsEqualTo(1);
        await Assert.That(tryStatement.FinallyClause).IsNotNull();
    }

    [Test]
    public async Task Parse_PipelineAndScriptBlock_PreservesEveryStage()
    {
        using var tree = SyntaxTree.Parse("Get-Item $path | Where-Object { $_.Exists } | Select-Object Name");

        await Assert.That(tree.Diagnostics).IsEmpty();
        var statement = (ExpressionStatementSyntax)tree.Root.Statements.Single();
        var pipeline = (PipelineExpressionSyntax)statement.Expression;
        await Assert.That(pipeline.Elements).Count().IsEqualTo(3);
        var where = (CommandExpressionSyntax)pipeline.Elements[1];
        await Assert.That(where.Arguments.Single()).IsTypeOf<ScriptBlockExpressionSyntax>();
    }

    [Test]
    public async Task Parse_MalformedControlFlow_RecoversAtFollowingStatement()
    {
        const string source = """
            try { throw }
            $answer = 42
            """;
        using var tree = SyntaxTree.Parse(source);

        await Assert.That(tree.Diagnostics).IsNotEmpty();
        await Assert.That(tree.Root.Statements).Count().IsEqualTo(2);
        await Assert.That(tree.Root.Statements[0]).IsTypeOf<TryStatementSyntax>();
        await Assert.That(tree.Root.Statements[1]).IsTypeOf<AssignmentStatementSyntax>();
    }

    [Test]
    public async Task Parse_LabelledLoop_ConnectsLabelToFirstClassLoop()
    {
        using var tree = SyntaxTree.Parse(":outer while ($true) { break outer }");

        await Assert.That(tree.Diagnostics).IsEmpty();
        var labelled = (LabeledStatementSyntax)tree.Root.Statements.Single();
        await Assert.That(labelled.Label.Text).IsEqualTo("outer");
        await Assert.That(labelled.Statement).IsTypeOf<WhileStatementSyntax>();
        var loop = (WhileStatementSyntax)labelled.Statement;
        await Assert.That(((BreakStatementSyntax)loop.Body.Statements.Single()).Label!.Text).IsEqualTo("outer");
    }

    [Test]
    public async Task Parse_TypeCastIndexAndInvocation_BuildsPostfixChain()
    {
        const string source = "$result = [System.Math]::Max([int]$values[0], $object.GetValue(1))";
        using var tree = SyntaxTree.Parse(source);

        await Assert.That(tree.Diagnostics).IsEmpty();
        var assignment = (AssignmentStatementSyntax)tree.Root.Statements.Single();
        var invocation = (InvocationExpressionSyntax)assignment.Expression;
        await Assert.That(invocation.Expression).IsTypeOf<StaticMemberAccessExpressionSyntax>();
        await Assert.That(invocation.Arguments).Count().IsEqualTo(2);
        var cast = (CastExpressionSyntax)invocation.Arguments[0];
        await Assert.That(cast.Type.Name.Text).IsEqualTo("int");
        await Assert.That(cast.Expression).IsTypeOf<IndexExpressionSyntax>();
        await Assert.That(invocation.Arguments[1]).IsTypeOf<InvocationExpressionSyntax>();
    }

    [Test]
    public async Task Parse_PrefixAndCompoundMutation_AreExplicitExpressions()
    {
        using var tree = SyntaxTree.Parse("for ($i += 1; $i -lt 3; ++$i) { break }");

        await Assert.That(tree.Diagnostics).IsEmpty();
        var statement = (ForStatementSyntax)tree.Root.Statements.Single();
        await Assert.That(statement.Initializer).IsTypeOf<AssignmentExpressionSyntax>();
        await Assert.That(((AssignmentExpressionSyntax)statement.Initializer!).OperatorToken.Kind)
            .IsEqualTo(SyntaxKind.PlusEqualsToken);
        await Assert.That(statement.Iterator).IsTypeOf<UnaryExpressionSyntax>();
        await Assert.That(((UnaryExpressionSyntax)statement.Iterator!).OperatorToken.Kind)
            .IsEqualTo(SyntaxKind.PlusPlusToken);
    }

    [Test]
    public async Task Parse_ScriptAndParameterAttributes_AreDistinctFromTypeConstraints()
    {
        const string source = """
            [CmdletBinding(SupportsShouldProcess = $true)]
            param([Parameter(Mandatory = $true)][ValidateNotNullOrEmpty()][string]$Name)
            """;
        using var tree = SyntaxTree.Parse(source);

        await Assert.That(tree.Diagnostics).IsEmpty();
        var scriptAttribute = (AttributeStatementSyntax)tree.Root.Statements[0];
        await Assert.That(scriptAttribute.Attribute.Name.Text).IsEqualTo("CmdletBinding");
        await Assert.That(scriptAttribute.Attribute.Arguments.Single()).IsTypeOf<AssignmentExpressionSyntax>();
        var parameter = ((ParamBlockSyntax)tree.Root.Statements[1]).Parameters.Single();
        await Assert.That(parameter.Attributes).Count().IsEqualTo(2);
        await Assert.That(parameter.TypeConstraint!.Name.Text).IsEqualTo("string");
    }

    [Test]
    public async Task Parse_CallAndDotSourceOperators_RetainCommandAndArguments()
    {
        using var tree = SyntaxTree.Parse("& $command -Name 'value'\n. .\\helpers.ps1");

        await Assert.That(tree.Diagnostics).IsEmpty();
        var call = (InvocationOperatorExpressionSyntax)
            ((ExpressionStatementSyntax)tree.Root.Statements[0]).Expression;
        await Assert.That(call.OperatorToken.Kind).IsEqualTo(SyntaxKind.AmpersandToken);
        await Assert.That(call.Arguments).Count().IsEqualTo(2);
        var dotSource = (InvocationOperatorExpressionSyntax)
            ((ExpressionStatementSyntax)tree.Root.Statements[1]).Expression;
        await Assert.That(dotSource.OperatorToken.Kind).IsEqualTo(SyntaxKind.DotToken);
    }

    [Test]
    [Arguments("for ($i = 0; $i -lt 2; $i++ { break }\n$answer = 42")]
    [Arguments("do { break } while ($true\n$answer = 42")]
    [Arguments("switch ($value { default { break } }\n$answer = 42")]
    [Arguments("try { throw 'failed' }\n$answer = 42")]
    public async Task Parse_MalformedCompoundStatement_PreservesFollowingAssignment(string source)
    {
        using var tree = SyntaxTree.Parse(source);

        await Assert.That(tree.Diagnostics).IsNotEmpty();
        await Assert.That(tree.Root.Statements[^1]).IsTypeOf<AssignmentStatementSyntax>();
        await Assert.That(((AssignmentStatementSyntax)tree.Root.Statements[^1]).Variable.Text)
            .IsEqualTo("$answer");
    }
}
