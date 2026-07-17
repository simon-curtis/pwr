using Pwr.Language.Text;

namespace Pwr.Language.Syntax.Expressions;

public sealed class InvocationOperatorExpressionSyntax(
    SyntaxToken operatorToken, ExpressionSyntax command,
    IReadOnlyList<ExpressionSyntax> arguments) : ExpressionSyntax
{
    public override SyntaxKind Kind => SyntaxKind.InvocationOperatorExpression;
    public override TextSpan Span => TextSpan.FromBounds(OperatorToken.Span.Start,
        Arguments.Count == 0 ? Command.Span.End : Arguments[^1].Span.End);
    public SyntaxToken OperatorToken { get; } = operatorToken;
    public ExpressionSyntax Command { get; } = command;
    public IReadOnlyList<ExpressionSyntax> Arguments { get; } = arguments;
}
