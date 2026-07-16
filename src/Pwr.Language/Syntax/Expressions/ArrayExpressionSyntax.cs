using Pwr.Language.Text;

namespace Pwr.Language.Syntax.Expressions;

public sealed class ArrayExpressionSyntax(
    SyntaxToken openToken,
    IReadOnlyList<ExpressionSyntax> elements,
    SyntaxToken closeToken) : ExpressionSyntax
{
    public override SyntaxKind Kind => SyntaxKind.ArrayExpression;

    public override TextSpan Span => TextSpan.FromBounds(OpenToken.Span.Start, CloseToken.Span.End);

    public SyntaxToken OpenToken { get; } = openToken;

    public IReadOnlyList<ExpressionSyntax> Elements { get; } = elements;

    public SyntaxToken CloseToken { get; } = closeToken;
}
