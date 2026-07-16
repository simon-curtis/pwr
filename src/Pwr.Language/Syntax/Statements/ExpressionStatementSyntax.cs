using Pwr.Language.Syntax.Expressions;
using Pwr.Language.Text;

namespace Pwr.Language.Syntax.Statements;

public sealed class ExpressionStatementSyntax(ExpressionSyntax expression) : StatementSyntax
{
    public override SyntaxKind Kind => SyntaxKind.ExpressionStatement;

    public override TextSpan Span => Expression.Span;

    public ExpressionSyntax Expression { get; } = expression;
}
