using Pwr.Language.Syntax.Expressions;
using Pwr.Language.Text;

namespace Pwr.Language.Syntax.Statements;

public sealed class ForStatementSyntax(
    SyntaxToken forKeyword, SyntaxToken openParenthesis,
    ExpressionSyntax? initializer, SyntaxToken firstSemicolon,
    ExpressionSyntax? condition, SyntaxToken secondSemicolon,
    ExpressionSyntax? iterator, SyntaxToken closeParenthesis,
    BlockStatementSyntax body) : StatementSyntax
{
    public override SyntaxKind Kind => SyntaxKind.ForStatement;
    public override TextSpan Span => TextSpan.FromBounds(ForKeyword.Span.Start, Body.Span.End);
    public SyntaxToken ForKeyword { get; } = forKeyword;
    public SyntaxToken OpenParenthesis { get; } = openParenthesis;
    public ExpressionSyntax? Initializer { get; } = initializer;
    public SyntaxToken FirstSemicolon { get; } = firstSemicolon;
    public ExpressionSyntax? Condition { get; } = condition;
    public SyntaxToken SecondSemicolon { get; } = secondSemicolon;
    public ExpressionSyntax? Iterator { get; } = iterator;
    public SyntaxToken CloseParenthesis { get; } = closeParenthesis;
    public BlockStatementSyntax Body { get; } = body;
}

public sealed class DoStatementSyntax(
    SyntaxToken doKeyword, BlockStatementSyntax body, SyntaxToken conditionKeyword,
    SyntaxToken openParenthesis, ExpressionSyntax condition, SyntaxToken closeParenthesis) : StatementSyntax
{
    public override SyntaxKind Kind => SyntaxKind.DoStatement;
    public override TextSpan Span => TextSpan.FromBounds(DoKeyword.Span.Start, CloseParenthesis.Span.End);
    public SyntaxToken DoKeyword { get; } = doKeyword;
    public BlockStatementSyntax Body { get; } = body;
    public SyntaxToken ConditionKeyword { get; } = conditionKeyword;
    public bool IsUntil => ConditionKeyword.Kind == SyntaxKind.UntilKeyword;
    public SyntaxToken OpenParenthesis { get; } = openParenthesis;
    public ExpressionSyntax Condition { get; } = condition;
    public SyntaxToken CloseParenthesis { get; } = closeParenthesis;
}
