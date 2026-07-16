using Pwr.Language.Text;

namespace Pwr.Language.Syntax.Expressions;

public sealed class ParenthesizedExpressionSyntax(
    SyntaxToken openParenthesis,
    ExpressionSyntax expression,
    SyntaxToken closeParenthesis) : ExpressionSyntax
{
    public override SyntaxKind Kind => SyntaxKind.ParenthesizedExpression;

    public override TextSpan Span => TextSpan.FromBounds(OpenParenthesis.Span.Start, CloseParenthesis.Span.End);

    public SyntaxToken OpenParenthesis { get; } = openParenthesis;
    public ExpressionSyntax Expression { get; } = expression;
    public SyntaxToken CloseParenthesis { get; } = closeParenthesis;
}
