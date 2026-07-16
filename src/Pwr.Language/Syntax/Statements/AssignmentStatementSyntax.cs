using Pwr.Language.Syntax.Expressions;
using Pwr.Language.Text;

namespace Pwr.Language.Syntax.Statements;

public sealed class AssignmentStatementSyntax(
    SyntaxToken variable,
    SyntaxToken equals,
    ExpressionSyntax expression) : StatementSyntax
{
    public override SyntaxKind Kind => SyntaxKind.AssignmentStatement;

    public override TextSpan Span => TextSpan.FromBounds(Variable.Span.Start, Expression.Span.End);

    public SyntaxToken Variable { get; } = variable;
    public SyntaxToken EqualsToken { get; } = equals;
    public ExpressionSyntax Expression { get; } = expression;
}
