using Pwr.Language.Text;

namespace Pwr.Language.Syntax.Expressions;

public sealed class MemberAccessExpressionSyntax(
    ExpressionSyntax expression,
    SyntaxToken dotToken,
    SyntaxToken member) : ExpressionSyntax
{
    public override SyntaxKind Kind => SyntaxKind.MemberAccessExpression;

    public override TextSpan Span => TextSpan.FromBounds(Expression.Span.Start, Member.Span.End);

    public ExpressionSyntax Expression { get; } = expression;

    public SyntaxToken DotToken { get; } = dotToken;

    public SyntaxToken Member { get; } = member;
}
