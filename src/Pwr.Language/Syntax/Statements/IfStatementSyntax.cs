using Pwr.Language.Syntax.Expressions;
using Pwr.Language.Text;

namespace Pwr.Language.Syntax.Statements;

public sealed class IfClauseSyntax(
    SyntaxToken keyword,
    SyntaxToken openParenthesis,
    ExpressionSyntax condition,
    SyntaxToken closeParenthesis,
    BlockStatementSyntax body) : SyntaxNode
{
    public override SyntaxKind Kind => SyntaxKind.IfClause;

    public override TextSpan Span => TextSpan.FromBounds(Keyword.Span.Start, Body.Span.End);

    public SyntaxToken Keyword { get; } = keyword;

    public SyntaxToken OpenParenthesis { get; } = openParenthesis;

    public ExpressionSyntax Condition { get; } = condition;

    public SyntaxToken CloseParenthesis { get; } = closeParenthesis;

    public BlockStatementSyntax Body { get; } = body;
}

public sealed class ElseClauseSyntax(
    SyntaxToken elseKeyword,
    BlockStatementSyntax body) : SyntaxNode
{
    public override SyntaxKind Kind => SyntaxKind.ElseClause;

    public override TextSpan Span => TextSpan.FromBounds(ElseKeyword.Span.Start, Body.Span.End);

    public SyntaxToken ElseKeyword { get; } = elseKeyword;

    public BlockStatementSyntax Body { get; } = body;
}

public sealed class IfStatementSyntax(
    IReadOnlyList<IfClauseSyntax> clauses,
    ElseClauseSyntax? elseClause) : StatementSyntax
{
    public override SyntaxKind Kind => SyntaxKind.IfStatement;

    public override TextSpan Span => TextSpan.FromBounds(
        Clauses[0].Span.Start,
        ElseClause?.Span.End ?? Clauses[^1].Span.End);

    public IReadOnlyList<IfClauseSyntax> Clauses { get; } = clauses;

    public ElseClauseSyntax? ElseClause { get; } = elseClause;
}
