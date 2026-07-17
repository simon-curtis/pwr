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
}
