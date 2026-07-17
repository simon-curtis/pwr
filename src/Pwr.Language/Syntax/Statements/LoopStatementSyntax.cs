using Pwr.Language.Syntax.Expressions;
using Pwr.Language.Text;

namespace Pwr.Language.Syntax.Statements;

public sealed class WhileStatementSyntax(
    SyntaxToken whileKeyword,
    SyntaxToken openParenthesis,
    ExpressionSyntax condition,
    SyntaxToken closeParenthesis,
    BlockStatementSyntax body) : StatementSyntax
{
    public override SyntaxKind Kind => SyntaxKind.WhileStatement;

    public override TextSpan Span => TextSpan.FromBounds(WhileKeyword.Span.Start, Body.Span.End);

    public SyntaxToken WhileKeyword { get; } = whileKeyword;

    public SyntaxToken OpenParenthesis { get; } = openParenthesis;

    public ExpressionSyntax Condition { get; } = condition;

    public SyntaxToken CloseParenthesis { get; } = closeParenthesis;

    public BlockStatementSyntax Body { get; } = body;
}

public sealed class ForEachStatementSyntax(
    SyntaxToken forEachKeyword,
    SyntaxToken openParenthesis,
    SyntaxToken variable,
    SyntaxToken inKeyword,
    ExpressionSyntax collection,
    SyntaxToken closeParenthesis,
    BlockStatementSyntax body) : StatementSyntax
{
    public override SyntaxKind Kind => SyntaxKind.ForEachStatement;

    public override TextSpan Span => TextSpan.FromBounds(ForEachKeyword.Span.Start, Body.Span.End);

    public SyntaxToken ForEachKeyword { get; } = forEachKeyword;

    public SyntaxToken OpenParenthesis { get; } = openParenthesis;

    public SyntaxToken Variable { get; } = variable;

    public SyntaxToken InKeyword { get; } = inKeyword;

    public ExpressionSyntax Collection { get; } = collection;

    public SyntaxToken CloseParenthesis { get; } = closeParenthesis;

    public BlockStatementSyntax Body { get; } = body;
}

public sealed class BreakStatementSyntax(SyntaxToken breakKeyword) : StatementSyntax
{
    public override SyntaxKind Kind => SyntaxKind.BreakStatement;

    public override TextSpan Span => BreakKeyword.Span;

    public SyntaxToken BreakKeyword { get; } = breakKeyword;
}

public sealed class ContinueStatementSyntax(SyntaxToken continueKeyword) : StatementSyntax
{
    public override SyntaxKind Kind => SyntaxKind.ContinueStatement;

    public override TextSpan Span => ContinueKeyword.Span;

    public SyntaxToken ContinueKeyword { get; } = continueKeyword;
}
