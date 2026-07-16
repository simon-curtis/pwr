using Pwr.Language.Text;

namespace Pwr.Language.Syntax.Expressions;

public sealed class LiteralExpressionSyntax(SyntaxToken literalToken, object? value) : ExpressionSyntax
{
    public override SyntaxKind Kind => SyntaxKind.LiteralExpression;

    public override TextSpan Span => LiteralToken.Span;

    public SyntaxToken LiteralToken { get; } = literalToken;
    public object? Value { get; } = value;
}
