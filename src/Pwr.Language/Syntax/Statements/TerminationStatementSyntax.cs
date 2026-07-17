using Pwr.Language.Syntax.Expressions;
using Pwr.Language.Text;

namespace Pwr.Language.Syntax.Statements;

public sealed class ThrowStatementSyntax(SyntaxToken throwKeyword, ExpressionSyntax? expression) : StatementSyntax
{
    public override SyntaxKind Kind => SyntaxKind.ThrowStatement;
    public override TextSpan Span => Expression is null ? ThrowKeyword.Span :
        TextSpan.FromBounds(ThrowKeyword.Span.Start, Expression.Span.End);
    public SyntaxToken ThrowKeyword { get; } = throwKeyword;
    public ExpressionSyntax? Expression { get; } = expression;
}

public sealed class ExitStatementSyntax(SyntaxToken exitKeyword, ExpressionSyntax? expression) : StatementSyntax
{
    public override SyntaxKind Kind => SyntaxKind.ExitStatement;
    public override TextSpan Span => Expression is null ? ExitKeyword.Span :
        TextSpan.FromBounds(ExitKeyword.Span.Start, Expression.Span.End);
    public SyntaxToken ExitKeyword { get; } = exitKeyword;
    public ExpressionSyntax? Expression { get; } = expression;
}
