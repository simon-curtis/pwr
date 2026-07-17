using Pwr.Language.Text;

namespace Pwr.Language.Syntax.Expressions;

public sealed class AssignmentExpressionSyntax(
    ExpressionSyntax target,
    SyntaxToken operatorToken,
    ExpressionSyntax expression) : ExpressionSyntax
{
    public override SyntaxKind Kind => SyntaxKind.AssignmentExpression;
    public override TextSpan Span => TextSpan.FromBounds(Target.Span.Start, Expression.Span.End);
    public ExpressionSyntax Target { get; } = target;
    public SyntaxToken OperatorToken { get; } = operatorToken;
    public ExpressionSyntax Expression { get; } = expression;
}

public sealed class PostfixUnaryExpressionSyntax(ExpressionSyntax operand, SyntaxToken operatorToken) : ExpressionSyntax
{
    public override SyntaxKind Kind => SyntaxKind.PostfixUnaryExpression;
    public override TextSpan Span => TextSpan.FromBounds(Operand.Span.Start, OperatorToken.Span.End);
    public ExpressionSyntax Operand { get; } = operand;
    public SyntaxToken OperatorToken { get; } = operatorToken;
}

public sealed class PipelineExpressionSyntax(
    IReadOnlyList<ExpressionSyntax> elements,
    IReadOnlyList<SyntaxToken> pipeTokens) : ExpressionSyntax
{
    public override SyntaxKind Kind => SyntaxKind.PipelineExpression;
    public override TextSpan Span => TextSpan.FromBounds(Elements[0].Span.Start, Elements[^1].Span.End);
    public IReadOnlyList<ExpressionSyntax> Elements { get; } = elements;
    public IReadOnlyList<SyntaxToken> PipeTokens { get; } = pipeTokens;
}
