using Pwr.Language.Binding;
using Pwr.Language.Semantics;

namespace Pwr.Language.Tests;

public sealed class BoundTreeTests
{
    [Test]
    public async Task GetBoundProgram_ResolvesTypesAndUsesOneVariableSymbol()
    {
        using var compilation = Compilation.CreateScript("$value = 40 + 2\n$value");

        var program = compilation.GetBoundProgram();

        var assignment = (BoundAssignmentStatement)program.Statements[0];
        var read = (BoundVariableExpression)((BoundExpressionStatement)program.Statements[1]).Expression;
        await Assert.That(assignment.Expression.Type).IsEqualTo(TypeSymbol.Int);
        await Assert.That(read.Type).IsEqualTo(TypeSymbol.Int);
        await Assert.That(ReferenceEquals(assignment.Variable, read.Variable)).IsTrue();
    }

    [Test]
    public async Task GetBoundProgram_PreservesNestedControlFlowWithoutSyntaxNodes()
    {
        const string source = """
            $ready = $true
            if ($ready) {
                while ($ready) { break }
            } else {
                return 0
            }
            """;
        using var compilation = Compilation.CreateScript(source);

        var program = compilation.GetBoundProgram();

        var conditional = (BoundIfStatement)program.Statements[1];
        await Assert.That(conditional.Clauses).Count().IsEqualTo(1);
        await Assert.That(conditional.Clauses[0].Body.Statements.Single()).IsTypeOf<BoundWhileStatement>();
        await Assert.That(conditional.ElseBody!.Statements.Single()).IsTypeOf<BoundReturnStatement>();
    }

    [Test]
    public async Task GetBoundProgram_UsesExplicitErrorExpressionAndContinuesBinding()
    {
        using var compilation = Compilation.CreateScript("$failed =\n$answer = 42\n$answer");

        var program = compilation.GetBoundProgram();

        await Assert.That(((BoundAssignmentStatement)program.Statements[0]).Expression)
            .IsTypeOf<BoundErrorExpression>();
        await Assert.That(((BoundAssignmentStatement)program.Statements[1]).Expression.Type)
            .IsEqualTo(TypeSymbol.Int);
        await Assert.That(program.Statements[2]).IsTypeOf<BoundExpressionStatement>();
    }

    [Test]
    public async Task GetBoundProgram_BindsFunctionCallToDeclaration()
    {
        const string source = """
            Get-Value 42
            function Get-Value([int]$value) { return $value }
            """;
        using var compilation = Compilation.CreateScript(source);

        var program = compilation.GetBoundProgram();

        var call = (BoundCallExpression)((BoundExpressionStatement)program.Statements[0]).Expression;
        var function = (BoundFunctionDeclaration)program.Statements[1];
        await Assert.That(ReferenceEquals(call.Function, function.Function)).IsTrue();
        await Assert.That(function.Parameters.Single().Type).IsEqualTo(TypeSymbol.Int);
    }

    [Test]
    public async Task GetBoundProgram_BindsEveryStructuredStatement()
    {
        const string source = """
            [CmdletBinding()]
            param([int]$limit)
            :outer for ($i = 0; $i -lt $limit; $i++) { continue outer }
            do { break } until ($true)
            switch ($limit) { 1 { return 1 } default { return 0 } }
            try { throw 'failed' } catch [System.Exception] { exit 2 } finally { $done = $true }
            """;
        using var compilation = Compilation.CreateScript(source);

        var program = compilation.GetBoundProgram();

        await Assert.That(program.Diagnostics).IsEmpty();
        await Assert.That(program.Statements[0]).IsTypeOf<BoundAttributeStatement>();
        var parameters = (BoundParameterBlockStatement)program.Statements[1];
        await Assert.That(parameters.Parameters.Single().Type).IsEqualTo(TypeSymbol.Int);
        await Assert.That(parameters.ParameterMetadata.Single().TypeConstraint).IsEqualTo(TypeSymbol.Int);
        var labeled = (BoundLabeledStatement)program.Statements[2];
        await Assert.That(labeled.Statement).IsTypeOf<BoundForStatement>();
        var forStatement = (BoundForStatement)labeled.Statement;
        await Assert.That(forStatement.Initializer).IsTypeOf<BoundAssignmentExpression>();
        await Assert.That(forStatement.Iterator).IsTypeOf<BoundPostfixUnaryExpression>();
        await Assert.That(program.Statements[3]).IsTypeOf<BoundDoStatement>();
        await Assert.That(program.Statements[4]).IsTypeOf<BoundSwitchStatement>();
        var tryStatement = (BoundTryStatement)program.Statements[5];
        await Assert.That(tryStatement.Catches.Single().Types.Single().ClrType)
            .IsEqualTo(typeof(Exception));
        await Assert.That(tryStatement.FinallyBody).IsNotNull();
    }

    [Test]
    public async Task GetBoundProgram_BindsEveryRecoverableExpression()
    {
        const string source = """
            $values = @(1, 2)
            $table = @{ Value = 1 }
            $cast = [int]$values[0]
            $text = ' value '
            $text.Trim()
            $static = [System.Math]::Max(1, 2)
            $pipeline = $cast | $static
            & { $cast }
            """;
        using var compilation = Compilation.CreateScript(source);

        var program = compilation.GetBoundProgram();

        await Assert.That(program.Diagnostics).IsEmpty();
        var cast = (BoundCastExpression)((BoundAssignmentStatement)program.Statements[2]).Expression;
        await Assert.That(cast.Expression).IsTypeOf<BoundIndexExpression>();
        var memberInvocation = (BoundInvocationExpression)
            ((BoundExpressionStatement)program.Statements[4]).Expression;
        await Assert.That(memberInvocation.Target).IsTypeOf<BoundMemberAccessExpression>();
        var staticInvocation = (BoundInvocationExpression)
            ((BoundAssignmentStatement)program.Statements[5]).Expression;
        await Assert.That(staticInvocation.Target).IsTypeOf<BoundStaticMemberAccessExpression>();
        var pipelineAssignment = (BoundAssignmentStatement)program.Statements[6];
        await Assert.That(pipelineAssignment.Expression).IsTypeOf<BoundPipelineExpression>();
        var invocationOperator = (BoundInvocationOperatorExpression)
            ((BoundExpressionStatement)program.Statements[7]).Expression;
        await Assert.That(invocationOperator.Command).IsTypeOf<BoundScriptBlockExpression>();
    }

    [Test]
    public async Task GetBoundProgram_UsesBodyParamBlockForFunctionParameters()
    {
        const string source = """
            function Get-Double { param([int]$value) return $value * 2 }
            Get-Double 21
            """;
        using var compilation = Compilation.CreateScript(source);

        var program = compilation.GetBoundProgram();

        var function = (BoundFunctionDeclaration)program.Statements[0];
        await Assert.That(function.Parameters).Count().IsEqualTo(1);
        await Assert.That(function.Parameters[0].Type).IsEqualTo(TypeSymbol.Int);
        var parameterBlock = (BoundParameterBlockStatement)function.Body.Statements[0];
        await Assert.That(ReferenceEquals(function.Parameters[0], parameterBlock.Parameters[0])).IsTrue();
    }

    [Test]
    public async Task GetBoundProgram_MapsNamedAndSwitchArgumentsToParameters()
    {
        const string source = """
            function Get-Value([int]$Value, [switch]$Double) { return $Value }
            Get-Value -Double -Value 21
            """;
        using var compilation = Compilation.CreateScript(source);

        var program = compilation.GetBoundProgram();

        var call = (BoundCallExpression)((BoundExpressionStatement)program.Statements[1]).Expression;
        await Assert.That(call.ParameterArguments).Count().IsEqualTo(2);
        await Assert.That(call.ParameterArguments[0].Parameter.Name).IsEqualTo("$Double");
        await Assert.That((bool)((BoundLiteralExpression)call.ParameterArguments[0].Value).Value!).IsTrue();
        await Assert.That(call.ParameterArguments[1].Parameter.Name).IsEqualTo("$Value");
        await Assert.That(((BoundLiteralExpression)call.ParameterArguments[1].Value).Value).IsEqualTo(21L);
    }

    [Test]
    public async Task GetBoundProgram_UsesHostResolvedCommandSymbol()
    {
        using var compilation = Compilation.CreateScript("Get-Answer");

        var program = compilation.GetBoundProgram(new TestResolver());

        await Assert.That(program.Diagnostics).IsEmpty();
        var call = (BoundCallExpression)((BoundExpressionStatement)program.Statements.Single()).Expression;
        await Assert.That(call.Function).IsNotNull();
        await Assert.That(call.Function!.Kind).IsEqualTo(SemanticSymbolKind.Command);
        await Assert.That(call.Type).IsEqualTo(TypeSymbol.Int);
    }

    [Test]
    public async Task GetBoundProgram_BindsBareAndNamedCommandArgumentsAsValues()
    {
        using var compilation = Compilation.CreateScript("Get-Answer -Name value");

        var program = compilation.GetBoundProgram(new TestResolver());

        await Assert.That(program.Diagnostics).IsEmpty();
        var call = (BoundCallExpression)((BoundExpressionStatement)program.Statements.Single()).Expression;
        await Assert.That(call.Arguments).Count().IsEqualTo(2);
        await Assert.That(((BoundLiteralExpression)call.Arguments[0]).Value).IsEqualTo("-Name");
        await Assert.That(((BoundLiteralExpression)call.Arguments[1]).Value).IsEqualTo("value");
    }

    [Test]
    public async Task GetBoundProgram_AttributeNamedArgumentDoesNotBindAsCommand()
    {
        using var compilation = Compilation.CreateScript("[CmdletBinding(SupportsShouldProcess = $true)]");

        var program = compilation.GetBoundProgram();

        await Assert.That(program.Diagnostics).IsEmpty();
        var attribute = (BoundAttributeStatement)program.Statements.Single();
        var argument = (BoundAssignmentExpression)attribute.Arguments.Single();
        await Assert.That(((BoundLiteralExpression)argument.Target).Value)
            .IsEqualTo("SupportsShouldProcess");
    }

    [Test]
    public async Task GetBoundProgram_PreservesParameterAttributesAndConstraint()
    {
        const string source = """
            function Invoke-Work {
                param([Parameter(Mandatory = $true)][Alias('Label')][ValidateNotNullOrEmpty()][string]$Name)
                return $Name
            }
            """;
        using var compilation = Compilation.CreateScript(source);

        var program = compilation.GetBoundProgram();

        await Assert.That(program.Diagnostics).IsEmpty();
        var function = (BoundFunctionDeclaration)program.Statements.Single();
        var metadata = function.ParameterMetadata.Single();
        await Assert.That(metadata.TypeConstraint).IsEqualTo(TypeSymbol.String);
        await Assert.That(metadata.Attributes.Select(attribute => attribute.Name))
            .IsEquivalentTo(["Parameter", "Alias", "ValidateNotNullOrEmpty"]);
        await Assert.That(function.Parameters.Single().IsMandatory).IsTrue();
        await Assert.That(function.Parameters.Single().Aliases).IsEquivalentTo(["Label"]);
        var mandatory = (BoundAssignmentExpression)metadata.Attributes[0].Arguments.Single();
        await Assert.That(((BoundLiteralExpression)mandatory.Target).Value).IsEqualTo("Mandatory");
    }

    [Test]
    public async Task GetBoundProgram_PreservesParameterSetAndDefaultMetadata()
    {
        const string source = """
            function Select-Target {
                [CmdletBinding(DefaultParameterSetName = 'ByName')]
                param(
                    [Parameter(ParameterSetName = 'ByName', Mandatory = $true, ValueFromPipeline = $true)][string]$Name,
                    [Parameter(ParameterSetName = 'ById', ValueFromPipelineByPropertyName = $true)][int]$Id)
                return $Name
            }
            """;
        using var compilation = Compilation.CreateScript(source);

        var program = compilation.GetBoundProgram();

        await Assert.That(program.Diagnostics).IsEmpty();
        var function = (BoundFunctionDeclaration)program.Statements.Single();
        await Assert.That(function.Function.DefaultParameterSetName).IsEqualTo("ByName");
        await Assert.That(function.Parameters[0].IsMandatory).IsFalse();
        await Assert.That(function.Parameters[0].ParameterSets)
            .IsEquivalentTo([new ParameterSetMetadata(
                "ByName", IsMandatory: true, ValueFromPipeline: true)]);
        await Assert.That(function.Parameters[1].ParameterSets)
            .IsEquivalentTo([new ParameterSetMetadata(
                "ById", ValueFromPipelineByPropertyName: true)]);
    }

    [Test]
    public async Task GetBoundProgram_PreservesParameterDefaultValue()
    {
        using var compilation = Compilation.CreateScript("param([int]$Count = 42)");

        var program = compilation.GetBoundProgram();

        var parameterBlock = (BoundParameterBlockStatement)program.Statements.Single();
        var defaultValue = (BoundLiteralExpression)parameterBlock.ParameterMetadata.Single().DefaultValue!;
        await Assert.That(defaultValue.Value).IsEqualTo(42L);
        await Assert.That(defaultValue.Type).IsEqualTo(TypeSymbol.Int);
    }

    [Test]
    public async Task GetBoundProgram_PreservesUsingNamedBlockAndTrapMetadata()
    {
        const string source = """
            using namespace System.Text
            begin { $started = $true }
            trap [System.Exception] { continue }
            """;
        using var compilation = Compilation.CreateScript(source);

        var program = compilation.GetBoundProgram();

        await Assert.That(program.Diagnostics).IsEmpty();
        var directive = (BoundUsingStatement)program.Statements[0];
        await Assert.That(directive.DirectiveKind).IsEqualTo("namespace");
        await Assert.That(directive.Name).IsEqualTo("System.Text");
        await Assert.That(program.Statements[1]).IsTypeOf<BoundNamedBlockStatement>();
        var trap = (BoundTrapStatement)program.Statements[2];
        await Assert.That(trap.Type!.ClrType).IsEqualTo(typeof(Exception));
        await Assert.That(trap.Body.Statements.Single()).IsTypeOf<BoundContinueStatement>();
    }

    [Test]
    public async Task GetBoundProgram_PreservesEnumDeclaration()
    {
        using var compilation = Compilation.CreateScript("enum Status : int { Pending; Complete = 42 }");

        var program = compilation.GetBoundProgram();

        await Assert.That(program.Diagnostics).IsEmpty();
        var declaration = (BoundEnumDeclaration)program.Statements.Single();
        await Assert.That(declaration.Name).IsEqualTo("Status");
        await Assert.That(declaration.UnderlyingType).IsEqualTo("int");
        await Assert.That(declaration.Members).Count().IsEqualTo(2);
        await Assert.That(((BoundLiteralExpression)declaration.Members[1].Value!).Value).IsEqualTo(42L);
    }

    private sealed class TestResolver : ISemanticResolver
    {
        public bool TryResolveType(string name, out TypeSymbol type)
        {
            type = null!;
            return false;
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
            if (name.Equals("Get-Answer", StringComparison.OrdinalIgnoreCase))
            {
                definition = new(name, SemanticSymbolKind.Command, TypeSymbol.Int);
                return true;
            }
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
