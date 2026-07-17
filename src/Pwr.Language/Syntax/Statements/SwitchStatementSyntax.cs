using Pwr.Language.Syntax.Expressions;
using Pwr.Language.Text;

namespace Pwr.Language.Syntax.Statements;

public sealed class SwitchClauseSyntax(ExpressionSyntax? label, SyntaxToken? defaultKeyword, BlockStatementSyntax body) : SyntaxNode
{
    public override SyntaxKind Kind => SyntaxKind.SwitchClause;
    public override TextSpan Span => TextSpan.FromBounds(Label?.Span.Start ?? DefaultKeyword!.Span.Start, Body.Span.End);
    public ExpressionSyntax? Label { get; } = label;
    public SyntaxToken? DefaultKeyword { get; } = defaultKeyword;
    public BlockStatementSyntax Body { get; } = body;
}

public sealed class SwitchStatementSyntax(
    SyntaxToken switchKeyword, IReadOnlyList<SyntaxToken> parameters,
    SyntaxToken openParenthesis, ExpressionSyntax condition, SyntaxToken closeParenthesis,
    SyntaxToken openBrace, IReadOnlyList<SwitchClauseSyntax> clauses, SyntaxToken closeBrace) : StatementSyntax
{
    public override SyntaxKind Kind => SyntaxKind.SwitchStatement;
    public override TextSpan Span => TextSpan.FromBounds(SwitchKeyword.Span.Start, CloseBrace.Span.End);
    public SyntaxToken SwitchKeyword { get; } = switchKeyword;
    public IReadOnlyList<SyntaxToken> Parameters { get; } = parameters;
    public SyntaxToken OpenParenthesis { get; } = openParenthesis;
    public ExpressionSyntax Condition { get; } = condition;
    public SyntaxToken CloseParenthesis { get; } = closeParenthesis;
    public SyntaxToken OpenBrace { get; } = openBrace;
    public IReadOnlyList<SwitchClauseSyntax> Clauses { get; } = clauses;
    public SyntaxToken CloseBrace { get; } = closeBrace;
}
