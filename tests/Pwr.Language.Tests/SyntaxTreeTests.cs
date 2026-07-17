using Pwr.Language.Syntax;
using Pwr.Language.Syntax.Expressions;
using Pwr.Language.Syntax.Statements;

namespace Pwr.Language.Tests;

public sealed class SyntaxTreeTests
{
    [Test]
    public async Task Parse_ExcessiveNesting_ReportsDiagnosticWithoutOverflowingStack()
    {
        var source = string.Concat(new string('(', 10_000), "1", new string(')', 10_000));

        using var tree = SyntaxTree.Parse(source);

        await Assert.That(tree.Diagnostics).Count().IsGreaterThan(0);
        await Assert.That(tree.Diagnostics.Any(diagnostic =>
            diagnostic.Message.Contains("depth", StringComparison.OrdinalIgnoreCase))).IsTrue();
    }

    [Test]
    public async Task Parse_Multiplication_BindsMoreTightlyThanAddition()
    {
        var tree = SyntaxTree.Parse("1 + 2 * 3");

        await Assert.That(tree.Diagnostics).Count().IsEqualTo(0);
        await Assert.That(tree.Root.Statements).Count().IsEqualTo(1);
        var statement = (ExpressionStatementSyntax)tree.Root.Statements.Single();
        var addition = (BinaryExpressionSyntax)statement.Expression;
        await Assert.That(addition.OperatorToken.Kind).IsEqualTo(SyntaxKind.PlusToken);
        var multiplication = (BinaryExpressionSyntax)addition.Right;
        await Assert.That(multiplication.OperatorToken.Kind).IsEqualTo(SyntaxKind.StarToken);
    }

    [Test]
    public async Task Parse_Comment_IsTrivia()
    {
        var tree = SyntaxTree.Parse("1 # ignored");

        await Assert.That(tree.Diagnostics).Count().IsEqualTo(0);
        await Assert.That(tree.Root.Statements).Count().IsEqualTo(1);
    }

    [Test]
    public async Task Parse_NestedCommandsAndMemberAccess_BuildsExpressionTree()
    {
        const string source = "$Installer = (Resolve-Path (Join-Path $ArmDir '..\\..\\..\\DatabaseInstaller\\Installer')).Path";

        using var tree = SyntaxTree.Parse(source);

        await Assert.That(tree.Diagnostics).Count().IsEqualTo(0);
        var assignment = (AssignmentStatementSyntax)tree.Root.Statements.Single();
        var member = (MemberAccessExpressionSyntax)assignment.Expression;
        await Assert.That(member.Member.Text).IsEqualTo("Path");
        var resolveParentheses = (ParenthesizedExpressionSyntax)member.Expression;
        var resolve = (CommandExpressionSyntax)resolveParentheses.Expression;
        await Assert.That(resolve.Command.Text).IsEqualTo("Resolve-Path");
        var joinParentheses = (ParenthesizedExpressionSyntax)resolve.Arguments.Single();
        var join = (CommandExpressionSyntax)joinParentheses.Expression;
        await Assert.That(join.Command.Text).IsEqualTo("Join-Path");
        await Assert.That(join.Arguments).Count().IsEqualTo(2);
    }

    [Test]
    public async Task Parse_RepresentativePowerShellScript_BuildsStructuralTree()
    {
        const string source = """
            [CmdletBinding()]
            param([string]$Server, [switch]$Force)

            function Invoke-Work {
                param([hashtable]$Step)
                if (-not (Test-Path -LiteralPath $Step.Path)) {
                    throw "File not found: $($Step.Path)"
                }

                foreach ($item in @($Step.Items | Where-Object { $_.Enabled })) {
                    $item.Run()
                }
            }

            $steps = @(
                @{ Name = 'first'; Items = @() }
                @{ Name = 'second'; Items = @() }
            )

            try { Invoke-Work -Step $steps[0] }
            finally { Write-Host 'done' }
            """;

        using var tree = SyntaxTree.Parse(source);

        await Assert.That(tree.Diagnostics).Count().IsEqualTo(0);
        await Assert.That(tree.TokenCount).IsGreaterThan(50);
        await Assert.That(tree.Root.Statements.OfType<FunctionDeclarationSyntax>().Count()).IsEqualTo(1);
        await Assert.That(tree.Root.Statements.OfType<CompoundStatementSyntax>().Count()).IsEqualTo(1);
        var function = tree.Root.Statements.OfType<FunctionDeclarationSyntax>().Single();
        await Assert.That(function.Body.Statements.OfType<IfStatementSyntax>().Count()).IsEqualTo(1);
        await Assert.That(tree.StructuralNodeCount).IsGreaterThan(9);
        await Assert.That(
            tree.Root.Statements
                .OfType<CompoundStatementSyntax>()
                .SelectMany(statement => statement.Groups)
            .Count()).IsGreaterThan(0);
    }

    [Test]
    public async Task Parse_TopLevelArrayPipeline_HasNoSeparatorDiagnostics()
    {
        const string source = "$failed = @($results | Where-Object Status -eq 'FAILED').Count";

        using var tree = SyntaxTree.Parse(source);

        await Assert.That(tree.Diagnostics).IsEmpty();
        var assignment = (AssignmentStatementSyntax)tree.Root.Statements.Single();
        var member = (MemberAccessExpressionSyntax)assignment.Expression;
        await Assert.That(member.Member.Text).IsEqualTo("Count");
        await Assert.That(member.Expression).IsTypeOf<ArrayExpressionSyntax>();
    }
}
