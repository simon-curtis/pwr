using Pwr.Language.Text;

namespace Pwr.Language.Syntax.Expressions;

public sealed class TypeExpressionSyntax(
    SyntaxToken openBracket, SyntaxToken name, SyntaxToken closeBracket) : ExpressionSyntax
{
    public override SyntaxKind Kind => SyntaxKind.TypeExpression;
    public override TextSpan Span => TextSpan.FromBounds(OpenBracket.Span.Start, CloseBracket.Span.End);
    public SyntaxToken OpenBracket { get; } = openBracket;
    public SyntaxToken Name { get; } = name;
    public SyntaxToken CloseBracket { get; } = closeBracket;
}

public sealed class CastExpressionSyntax(TypeExpressionSyntax type, ExpressionSyntax expression) : ExpressionSyntax
{
    public override SyntaxKind Kind => SyntaxKind.CastExpression;
    public override TextSpan Span => TextSpan.FromBounds(Type.Span.Start, Expression.Span.End);
    public TypeExpressionSyntax Type { get; } = type;
    public ExpressionSyntax Expression { get; } = expression;
}

public sealed class IndexExpressionSyntax(
    ExpressionSyntax expression, SyntaxToken openBracket,
    ExpressionSyntax index, SyntaxToken closeBracket) : ExpressionSyntax
{
    public override SyntaxKind Kind => SyntaxKind.IndexExpression;
    public override TextSpan Span => TextSpan.FromBounds(Expression.Span.Start, CloseBracket.Span.End);
    public ExpressionSyntax Expression { get; } = expression;
    public SyntaxToken OpenBracket { get; } = openBracket;
    public ExpressionSyntax Index { get; } = index;
    public SyntaxToken CloseBracket { get; } = closeBracket;
}

public sealed class InvocationExpressionSyntax(
    ExpressionSyntax expression, SyntaxToken openParenthesis,
    IReadOnlyList<ExpressionSyntax> arguments, SyntaxToken closeParenthesis) : ExpressionSyntax
{
    public override SyntaxKind Kind => SyntaxKind.InvocationExpression;
    public override TextSpan Span => TextSpan.FromBounds(Expression.Span.Start, CloseParenthesis.Span.End);
    public ExpressionSyntax Expression { get; } = expression;
    public SyntaxToken OpenParenthesis { get; } = openParenthesis;
    public IReadOnlyList<ExpressionSyntax> Arguments { get; } = arguments;
    public SyntaxToken CloseParenthesis { get; } = closeParenthesis;
}

public sealed class StaticMemberAccessExpressionSyntax(
    ExpressionSyntax expression, SyntaxToken colonColonToken, SyntaxToken member) : ExpressionSyntax
{
    public override SyntaxKind Kind => SyntaxKind.StaticMemberAccessExpression;
    public override TextSpan Span => TextSpan.FromBounds(Expression.Span.Start, Member.Span.End);
    public ExpressionSyntax Expression { get; } = expression;
    public SyntaxToken ColonColonToken { get; } = colonColonToken;
    public SyntaxToken Member { get; } = member;
}
