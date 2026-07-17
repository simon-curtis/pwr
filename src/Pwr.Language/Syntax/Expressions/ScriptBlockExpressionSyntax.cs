using Pwr.Language.Syntax.Statements;
using Pwr.Language.Text;

namespace Pwr.Language.Syntax.Expressions;

public sealed class ScriptBlockExpressionSyntax(BlockStatementSyntax block) : ExpressionSyntax
{
    public override SyntaxKind Kind => SyntaxKind.ScriptBlockExpression;
    public override TextSpan Span => Block.Span;
    public BlockStatementSyntax Block { get; } = block;
}
