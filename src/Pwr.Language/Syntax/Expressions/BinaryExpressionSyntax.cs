using Pwr.Language.Text;

namespace Pwr.Language.Syntax.Expressions;

public sealed class BinaryExpressionSyntax(
    ExpressionSyntax left,
    SyntaxToken operatorToken,
    ExpressionSyntax right) : ExpressionSyntax
{
    public override SyntaxKind Kind => SyntaxKind.BinaryExpression;

    public override TextSpan Span => TextSpan.FromBounds(Left.Span.Start, Right.Span.End);

    public ExpressionSyntax Left { get; } = left;
    public SyntaxToken OperatorToken { get; } = operatorToken;
    public ExpressionSyntax Right { get; } = right;
}

public sealed class CommaExpressionSyntax(
    IReadOnlyList<ExpressionSyntax> elements,
    IReadOnlyList<SyntaxToken> commaTokens) : ExpressionSyntax
{
    public override SyntaxKind Kind => SyntaxKind.CommaExpression;

    public override TextSpan Span => TextSpan.FromBounds(Elements[0].Span.Start, Elements[^1].Span.End);

    public IReadOnlyList<ExpressionSyntax> Elements { get; } = elements;

    public IReadOnlyList<SyntaxToken> CommaTokens { get; } = commaTokens;
}
