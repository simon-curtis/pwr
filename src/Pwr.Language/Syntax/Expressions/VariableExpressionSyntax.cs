using Pwr.Language.Text;

namespace Pwr.Language.Syntax.Expressions;

public sealed class VariableExpressionSyntax(SyntaxToken variable) : ExpressionSyntax
{
    public override SyntaxKind Kind => SyntaxKind.VariableExpression;

    public override TextSpan Span => Variable.Span;

    public SyntaxToken Variable { get; } = variable;
}
