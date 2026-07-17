using Pwr.Language.Syntax.Expressions;
using Pwr.Language.Text;

namespace Pwr.Language.Syntax.Statements;

public sealed class ReturnStatementSyntax(
    SyntaxToken returnKeyword,
    ExpressionSyntax? expression) : StatementSyntax
{
    public override SyntaxKind Kind => SyntaxKind.ReturnStatement;

    public override TextSpan Span => Expression is null
        ? ReturnKeyword.Span
        : TextSpan.FromBounds(ReturnKeyword.Span.Start, Expression.Span.End);

    public SyntaxToken ReturnKeyword { get; } = returnKeyword;

    public ExpressionSyntax? Expression { get; } = expression;
}
